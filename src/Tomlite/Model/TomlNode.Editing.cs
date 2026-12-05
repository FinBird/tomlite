namespace Tomlite;

/// <summary>
/// Edit operations, enumeration and implicit conversions of <see cref="TomlNode"/>.
/// </summary>
public sealed partial class TomlNode
{
    // ------------------------------------------------------------------
    // Table edits
    // ------------------------------------------------------------------

    /// <summary>True when this table contains the key (any kind).</summary>
    public bool ContainsKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_document is null) return false;

        int nodeId = ResolveNodeId();
        if (nodeId < 0) return false;

        var node = _document.GetNode(nodeId);
        if (node.Kind == TomlKind.ArrayOfTables)
        {
            nodeId = TomlPathWalker.LastArrayElement(_document, nodeId);
        }
        else if (node.Kind is not (TomlKind.Table or TomlKind.InlineTable))
        {
            return false;
        }

        return _document.TryFindDirectChild(nodeId, key, out _);
    }

    /// <summary>
    /// Removes the key. A standalone statement removes its whole line (the line's
    /// indentation, trailing comment and terminator go with it; standalone comments and
    /// blank lines above are preserved). A direct member of an inline-table value is the
    /// one exception: only its brace-interior interval (entry span plus separators) is
    /// deleted, and the rest of the line — including the emptied braces — stays
    /// byte-identical. Returns false when the key is missing. Table headers
    /// (<c>[section]</c> / <c>[[section]]</c>), array-of-tables containers and dotted-key
    /// intermediates are rejected with <see cref="TomlUnsupportedEditException"/>, as are
    /// dotted-key leaves inside an inline table — replace the whole inline-table value
    /// instead. On an array-of-tables element cursor the removal is anchored to that
    /// element.
    /// </summary>
    public bool Remove(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_document is null) return false;
        _document.ThrowIfDisposed();

        // Resolution + staging under the monitor (same rationale as SetArray).
        lock (_document.SyncRoot)
        {
            return RemoveLocked(key);
        }
    }

    private bool RemoveLocked(string key)
    {
        // Element cursors (arr[i] / [^1] inside an array of tables) must remove from
        // their own element: path-based resolution would address the container (whose
        // key lookup drills into the LAST element) and edit the wrong element.
        if (HasElementSteps)
        {
            var child = ResolveKeyChild(ResolveLoc(), key);
            if (!child.Found)
            {
                return false;
            }

            _document.Edit(tx => tx.RemoveNode(child.NodeId));
            return true;
        }

        _document.FlushPendingElement();

        var steps = AppendStep(PathSteps, key);
        int nodeId = TomlNode.ResolveNodeBySteps(_document, steps);
        if (nodeId < 0)
        {
            return false;
        }

        try
        {
            _document.Edit(tx => tx.Remove(steps));
            return true;
        }
        catch (TomlKeyNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Sets this node to a scalar array from BCL values — supports collection
    /// expressions: <c>doc["ports"].SetArray([8001, 8002]);</c>
    /// Creates the key path when missing (plain tables only).
    /// </summary>
    public void SetArray<T>(params ReadOnlySpan<T> values)
    {
        if (_document is null)
        {
            throw new InvalidOperationException(
                "This TomlNode is empty (default). Obtain a node via TomlDocument.Root or indexers.");
        }
        _document.ThrowIfDisposed();

        // Hold the monitor across resolution + staging (see SetValueAtPath's note).
        lock (_document.SyncRoot)
        {
            SetArrayLocked(values);
        }
    }

    private void SetArrayLocked<T>(ReadOnlySpan<T> values)
    {
        var value = TomlValue.FromArray(values);

        // Pending AppendTable key: stage the array into the element buffer.
        if (IsPendingStaging && _path.PendingMarkerIndex < _path.Length - 1)
        {
            if (!_pendingElement!.IsActive)
            {
                throw new InvalidOperationException(
                    _pendingElement!.WasCommitted
                        ? $"The AppendTable element at '{PathText}' was already committed; " +
                          "re-query the element (e.g. doc[\"container\"][^1]) before writing."
                        : $"The AppendTable element at '{PathText}' was discarded via " +
                          "DiscardPendingElement; re-run AppendTable() to stage a new element before writing.");
            }
            _pendingElement.StageValue(_path.ToKeyStepsAfter(_path.PendingMarkerIndex), value);
            return;
        }

        if (HasElementSteps && !IsElement)
        {
            SetValueAtPathLocked(_path, TomlNodeFactory.From(value));
            return;
        }

        if (HasElementSteps)
        {
            // Element cursors replace their resolved node's value span in place.
            var loc = ResolveLoc();
            if (!loc.Found)
            {
                throw new TomlUnsupportedEditException(
                    $"The array at '{PathText}' does not exist; create it through a table key first.");
            }
            if (loc.IsSubSpan)
            {
                _document.NodeUpsertSpan(loc.Start, loc.Length, TomlNodeFactory.From(value));
                return;
            }
            _document.NodeUpsertAnchored(loc.NodeId, TomlNodeFactory.From(value));
            return;
        }

        _document.NodeUpsert(PathSteps, TomlNodeFactory.From(value));
    }

    /// <summary>
    /// Sets this node to an inline table built from a caller-supplied object graph
    /// (TOML 1.1 self-contained syntax: <c>point = { x = 1, y = "a" }</c>).
    /// Supported value types: string, int, long, double, bool, the TOML date-time
    /// structs, DateOnly/TimeOnly/DateTime/DateTimeOffset, plus (recursively)
    /// <see cref="IReadOnlyList{T}"/> of <see cref="object"/> for arrays and
    /// <see cref="IReadOnlyDictionary{TKey, TValue}"/> with string keys for nested
    /// inline tables. Null is not representable in TOML and throws.
    /// <para>
    /// Semantics: an existing inline-table / scalar / array value is replaced wholesale
    /// (surrounding comments and whitespace are preserved; the braces content is
    /// re-encoded). An existing <c>[table]</c> / array-of-tables element is NOT replaced —
    /// its entries are upserted key by key instead (missing keys are appended). A missing
    /// key creates a new <c>key = { ... }</c> line through the normal upsert machinery.
    /// </para>
    /// </summary>
    public void SetInlineTable(IReadOnlyDictionary<string, object?> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (_document is null)
        {
            throw new InvalidOperationException(
                "This TomlNode is empty (default). Obtain a node via TomlDocument.Root or indexers.");
        }
        _document.ThrowIfDisposed();

        // Hold the monitor across resolution + staging (see SetArray's note).
        lock (_document.SyncRoot)
        {
            SetInlineTableLocked(items);
        }
    }

    private void SetInlineTableLocked(IReadOnlyDictionary<string, object?> items)
    {
        var value = TomlValue.FromObjectValue(items);

        // Pending AppendTable key: stage the inline table into the element buffer.
        if (IsPendingStaging && _path.PendingMarkerIndex < _path.Length - 1)
        {
            if (!_pendingElement!.IsActive)
            {
                throw new InvalidOperationException(
                    _pendingElement!.WasCommitted
                        ? $"The AppendTable element at '{PathText}' was already committed; " +
                          "re-query the element (e.g. doc[\"container\"][^1]) before writing."
                        : $"The AppendTable element at '{PathText}' was discarded via " +
                          "DiscardPendingElement; re-run AppendTable() to stage a new element before writing.");
            }
            _pendingElement.StageValue(_path.ToKeyStepsAfter(_path.PendingMarkerIndex), value);
            return;
        }

        if (HasElementSteps)
        {
            // Element / anchored cursors: replace the resolved node's value span, or —
            // for header-defined tables — upsert each entry key (missing keys append).
            var loc = ResolveLoc();
            if (!loc.Found)
            {
                if (!IsElement)
                {
                    SetValueAtPathLocked(_path, TomlNodeFactory.From(value));
                    return;
                }
                throw new TomlUnsupportedEditException($"The table at '{PathText}' does not exist.");
            }
            if (loc.IsSubSpan)
            {
                _document.NodeUpsertSpan(loc.Start, loc.Length, TomlNodeFactory.From(value));
                return;
            }

            var node = _document.GetNode(loc.NodeId);
            if (node.ValueLength <= 0 && node.Kind is TomlKind.Table or TomlKind.ArrayOfTables)
            {
                UpsertEntriesIntoTable(loc.NodeId, value.InlineTableItems!);
                return;
            }

            _document.NodeUpsertAnchored(loc.NodeId, TomlNodeFactory.From(value));
            return;
        }

        // A pending append can change which element a key path addresses.
        _document.FlushPendingElement();
        int existingId = ResolveNodeBySteps(_document, PathSteps);
        if (existingId > 0)
        {
            var existing = _document.GetNode(existingId);
            if (existing.ValueLength <= 0 && existing.Kind is TomlKind.Table or TomlKind.ArrayOfTables)
            {
                UpsertEntriesIntoTable(existingId, value.InlineTableItems!);
                return;
            }
        }

        _document.NodeUpsert(PathSteps, TomlNodeFactory.From(value));
    }

    private void UpsertEntriesIntoTable(int tableNodeId, IReadOnlyDictionary<string, TomlValue> items)
    {
        // The caller already materialized every entry; stage all changes against one baseline.
        _document.Edit(tx =>
        {
            int targetId = _document.GetNode(tableNodeId).Kind == TomlKind.ArrayOfTables
                ? TomlPathWalker.LastArrayElement(_document, tableNodeId)
                : tableNodeId;
            foreach (var (key, value) in items)
            {
                tx.UpsertNode(targetId, key, TomlValueEncoder.EncodeValue(value));
            }
        });
    }

    /// <summary>
    /// Appends a new table element to this array of tables ([[x]]) and returns its cursor.
    /// The container is created as an array of tables when missing. Keys written through
    /// the returned cursor are staged and flushed together with the header in one commit
    /// (an empty element is also valid).
    /// <para>
    /// The appended [[header]] follows dotted-key semantics and lands in the container's
    /// newest element. A cursor with index steps ahead of its final key step
    /// (<c>doc["outer"][0]["inner"]</c>) is therefore allowed only while that element IS
    /// the newest one; otherwise the append would silently land in (or be created inside)
    /// a different element, and a <see cref="TomlUnsupportedEditException"/> is thrown
    /// instead. A trailing index step (<c>doc["outer"][0]</c>) keeps its meaning of
    /// "append to the outer container itself".
    /// </para>
    /// </summary>
    public TomlNode AppendTable()
    {
        if (_document is null)
        {
            throw new InvalidOperationException(
                "This TomlNode is empty (default). Obtain a node via TomlDocument.Root or indexers.");
        }
        _document.ThrowIfDisposed();

        // Path checks + acquisition under the monitor (same rationale as SetArray:
        // resolution and staging must observe one consistent baseline).
        lock (_document.SyncRoot)
        {
            return AppendTableLocked();
        }
    }

    private TomlNode AppendTableLocked()
    {
        if (PathSteps.Length == 0)
        {
            throw new TomlUnsupportedEditException(
                "AppendTable requires a container path; the document root cannot become an array of tables.");
        }

        // Baseline the document first: a staged pending element can change which element
        // the key path below resolves to (and committing THIS cursor's pending element
        // pins its identity), so the checks and the acquisition must observe one
        // committed state. The flush inside Acquire then becomes a no-op.
        _document.FlushPendingElement();

        // The emitted [[header]] follows flat key semantics: intermediate arrays of
        // tables descend into their NEWEST element. Index steps ahead of the final key
        // step may address a different element, so verify the two semantics agree on
        // the parent of the final key before staging anything.
        int lastKeyIndex = _path.LastKeyIndex;
        if (_path.HasIndexBefore(lastKeyIndex))
        {
            ValidateIndexedAppendTarget(lastKeyIndex);
        }

        // Reject extending an existing plain table into an array of tables: the emitted
        // "[t]" + "[[t]]" pair is invalid TOML and would only fail at commit-time reparse.
        int existingId = TomlNode.ResolveNodeBySteps(_document, PathSteps);
        if (existingId >= 0)
        {
            var kind = _document.GetNode(existingId).Kind;
            if (kind is not (TomlKind.ArrayOfTables or TomlKind.Missing))
            {
                throw ThrowHelper.UnsupportedEdit(
                    kind == TomlKind.Table
                        ? $"'{PathText}' is an existing plain table; it cannot be extended into an array of tables."
                        : $"'{PathText}' is a {kind}; AppendTable requires a table or array-of-tables container.");
            }
        }
        else
        {
            // Missing path: reject inline-table ancestors eagerly (the commit-time check
            // in AppendArrayTableHeader would otherwise throw only at flush).
            var status = TomlPathWalker.ResolveTable(_document, PathSteps, out _, out _, out var actualKind);
            if (status == TomlResolveStatus.NotATable)
            {
                throw ThrowHelper.TypeMismatch(PathText, TomlKind.Table, actualKind);
            }
            if (status == TomlResolveStatus.Missing && TomlPathWalker.HasInlineAncestor(_document, ResolveLastKnownId()))
            {
                throw ThrowHelper.UnsupportedEdit("Cannot create an array of tables inside an inline table.");
            }
        }

        // The pending marker (index -1) hangs off the container's KEY path: staged keys
        // accumulate after it and the first resolution commits the newest [[element]].
        var pending = TomlPendingElement.Acquire(_document, PathSteps);
        return new TomlNode(_document, TomlNodePath.FromKeys(PathSteps).AppendIndex(-1), pending);
    }

    /// <summary>
    /// Rejects <see cref="AppendTable"/> on a cursor whose internal index steps address an
    /// element the emitted [[header]] cannot land in. The header append follows flat key
    /// semantics, so the operation is allowed only when the cursor's indexed parent and
    /// the flat parent of the final key step are the same node (or fail to resolve at the
    /// same node); anything else would silently move the element into (or create it inside)
    /// the container's newest element instead of the one the cursor addresses.
    /// </summary>
    private void ValidateIndexedAppendTarget(int lastKeyIndex)
    {
        int indexedParent = ResolveIndexedPathParent(_path.Truncate(lastKeyIndex), out bool indexedFound);

        // The flat parent: the key path minus its final segment, with arrays of tables
        // descending into their newest element (the holder a dotted key addresses).
        var flatPrefix = PathSteps[..^1];
        var flatStatus = TomlPathWalker.ResolveTable(_document, flatPrefix, out int flatParent, out _, out _);
        if (flatStatus == TomlResolveStatus.NotATable)
        {
            // The flat walk hits a non-table before the final key; the checks below own
            // rejecting that (TomlTypeMismatch), same as for non-indexed paths.
            return;
        }

        // Both semantics must agree on the node the final key step resolves (or gets
        // created) in: the same existing parent, or both missing at the same node.
        bool sameParent = indexedFound
            ? flatStatus == TomlResolveStatus.Found && indexedParent == flatParent
            : flatStatus == TomlResolveStatus.Missing && indexedParent == flatParent;
        if (sameParent)
        {
            return;
        }

        throw ThrowHelper.UnsupportedEdit(
            $"The cursor at '{PathText}' addresses a specific array element, but the appended " +
            "[[header]] follows TOML dotted-key semantics and can only land in the container's " +
            "newest element. Append through the newest element's key path, or anchor the " +
            "operation via doc.Edit.");
    }

    /// <summary>
    /// Resolves <paramref name="prefix"/> with the cursor's full indexed semantics: index
    /// steps take exact elements (the pending marker takes its committed element), key
    /// steps find direct children with an array-of-tables holder descending into its
    /// newest element. Returns the node the next key step would be looked up in (a final
    /// array-of-tables container also descends to its newest element); when resolution
    /// fails, <paramref name="found"/> is false and the deepest reached node is returned.
    /// </summary>
    private int ResolveIndexedPathParent(TomlNodePath prefix, out bool found)
    {
        int current = 0; // root
        found = true;
        for (int i = 0; i < prefix.Length; i++)
        {
            var step = prefix[i];
            if (step.IsIndex)
            {
                if (step.Index < 0 && _pendingElement is not null)
                {
                    // Pending AppendTable marker: its element is pinned at commit time,
                    // which the leading flush has just made visible.
                    int element = _pendingElement.ResolveCommittedElementNode(_document);
                    if (element < 0)
                    {
                        found = false;
                        return current;
                    }
                    current = element;
                    continue;
                }

                // Exact element: only arrays of tables host appendable table elements;
                // scalars, plain arrays and sub-span values have no keyed children.
                if (step.Index < 0 || _document.GetNode(current).Kind != TomlKind.ArrayOfTables)
                {
                    found = false;
                    return current;
                }
                int exact = _document.GetArrayElementNode(current, step.Index);
                if (exact < 0)
                {
                    found = false;
                    return current;
                }
                current = exact;
            }
            else
            {
                // Key step: same holder rule as cursor resolution — an array-of-tables
                // holder descends into its newest element first.
                int holder = current;
                if (_document.GetNode(holder).Kind == TomlKind.ArrayOfTables)
                {
                    holder = TomlPathWalker.LastArrayElement(_document, holder);
                }
                if (_document.GetNode(holder).Kind is not (TomlKind.Table or TomlKind.InlineTable)
                    || !_document.TryFindDirectChild(holder, step.Key!, out int child))
                {
                    found = false;
                    return holder;
                }
                current = child;
            }
        }

        // The parent the final key step descends from: an array-of-tables container
        // addresses its newest element (dotted-key semantics).
        if (_document.GetNode(current).Kind == TomlKind.ArrayOfTables)
        {
            current = TomlPathWalker.LastArrayElement(_document, current);
        }
        return current;
    }

    /// <summary>Deepest existing node id along PathSteps (0 = root) for ancestor checks.</summary>
    private int ResolveLastKnownId()
    {
        int current = 0;
        for (int i = 0; i < PathSteps.Length - 1; i++)
        {
            if (!_document.TryFindDirectChild(current, PathSteps[i], out int child))
            {
                return current;
            }
            current = child;
        }
        return current;
    }


    // ------------------------------------------------------------------
    // Enumeration (struct iterators; the iteration itself is allocation-free,
    // but each yielded table entry / element is a fresh cursor — see the
    // enumerator remarks for the real per-element cost)
    // ------------------------------------------------------------------

    /// <summary>Enumerates (key, node) pairs of this table; elements of arrays of tables.</summary>
    public TableEntryEnumerator GetEnumerator() => new(this);

    /// <summary>Enumerates (key, node) pairs of this table; elements of arrays of tables.</summary>
    public TableEntryEnumerator Entries => GetEnumerator();

    /// <summary>Enumerates the direct child key names of this table.</summary>
    public TableKeyEnumerator Keys => new(this);

    /// <summary>Enumerates the elements of this array or array of tables.</summary>
    public ArrayElementEnumerator Elements => new(this);

    /// <summary>Enumerates the direct child key names as raw UTF-8 spans (zero string allocations).</summary>
    public TableUtf8KeyEnumerator Utf8Keys => new(this);

    // ------------------------------------------------------------------
    // Implicit conversions: BCL -> TomlNode (write side)
    // ------------------------------------------------------------------

    public static implicit operator TomlNode(string value) => TomlNodeFactory.From(value);
    public static implicit operator TomlNode(int value) => TomlNodeFactory.From(value);
    public static implicit operator TomlNode(long value) => TomlNodeFactory.From(value);
    public static implicit operator TomlNode(double value) => TomlNodeFactory.From(value);
    public static implicit operator TomlNode(bool value) => TomlNodeFactory.From(value);
    public static implicit operator TomlNode(TomlLocalDate value) => TomlNodeFactory.From(value);
    public static implicit operator TomlNode(TomlLocalTime value) => TomlNodeFactory.From(value);
    public static implicit operator TomlNode(TomlLocalDateTime value) => TomlNodeFactory.From(value);
    public static implicit operator TomlNode(TomlOffsetDateTime value) => TomlNodeFactory.From(value);
    public static implicit operator TomlNode(DateOnly value) => TomlNodeFactory.From(value);
    public static implicit operator TomlNode(TimeOnly value) => TomlNodeFactory.From(value);
    public static implicit operator TomlNode(DateTime value) => TomlNodeFactory.From(value);
    public static implicit operator TomlNode(DateTimeOffset value) => TomlNodeFactory.From(value);

    // ------------------------------------------------------------------
    // Implicit conversions: TomlNode -> BCL (read side; strict, throws on missing/type)
    // ------------------------------------------------------------------

    public static implicit operator string(TomlNode node) => node.Get<string>();
    public static implicit operator int(TomlNode node) => node.Get<int>();
    public static implicit operator long(TomlNode node) => node.Get<long>();
    public static implicit operator double(TomlNode node) => node.Get<double>();
    public static implicit operator bool(TomlNode node) => node.Get<bool>();
    public static implicit operator TomlLocalDate(TomlNode node) => node.Get<TomlLocalDate>();
    public static implicit operator TomlLocalTime(TomlNode node) => node.Get<TomlLocalTime>();
    public static implicit operator TomlLocalDateTime(TomlNode node) => node.Get<TomlLocalDateTime>();
    public static implicit operator TomlOffsetDateTime(TomlNode node) => node.Get<TomlOffsetDateTime>();
    public static implicit operator DateOnly(TomlNode node) => node.Get<DateOnly>();
    public static implicit operator TimeOnly(TomlNode node) => node.Get<TimeOnly>();
    public static implicit operator DateTime(TomlNode node) => node.Get<DateTime>();
    public static implicit operator DateTimeOffset(TomlNode node) => node.Get<DateTimeOffset>();
}
