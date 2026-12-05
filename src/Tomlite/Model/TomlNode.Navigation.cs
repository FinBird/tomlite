using System.Diagnostics.CodeAnalysis;

namespace Tomlite;

/// <summary>
/// Navigation, read and write members of <see cref="TomlNode"/> (the unified cursor).
/// </summary>
public sealed partial class TomlNode
{
    // ------------------------------------------------------------------
    // Navigation indexers (get: safe navigation, missing -> Missing node)
    // ------------------------------------------------------------------

    /// <summary>
    /// Navigates to a child key of this table. A missing key yields a Missing node
    /// (no exception) that can still be written through (auto-vivification).
    /// </summary>
    /// <exception cref="InvalidOperationException">This node is a scalar or array (not indexable by key).</exception>
    public TomlNode this[string key]
    {
        get
        {
            ArgumentNullException.ThrowIfNull(key);
            return GetChild(key);
        }
        set
        {
            ArgumentNullException.ThrowIfNull(key);
            SetValueAtPath(_path.AppendKey(key), value);
        }
    }

    /// <summary>Span-based variant of the key indexer (no string overload ambiguity).</summary>
    public TomlNode this[ReadOnlySpan<char> key]
    {
        get => GetChild(key.ToString());
        set => SetValueAtPath(_path.AppendKey(key.ToString()), value);
    }

    /// <summary>
    /// Navigates to an element of this array or array-of-tables by zero-based index.
    /// Nested chains accumulate ("a[1][0]").
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The index is out of range (for existing containers).</exception>
    public TomlNode this[int index]
    {
        get
        {
            // Fast path: resolve the element directly (no O(children) Count per access);
            // Count is only computed on the failure path for the error message.
            var loc = ResolveElementLoc(index);
            if (loc.Found)
            {
                return ElementAt(index);
            }

            int count = Count;
            throw new ArgumentOutOfRangeException(nameof(index), index,
                $"Container at '{PathText}' has {count} element(s).");
        }
        set => SetElementAtIndex(index, value);
    }

    /// <summary>Index navigation with <see cref="Index"/> support (^1 = last element).</summary>
    public TomlNode this[Index index]
    {
        get => this[index.GetOffset(Count)];
        set => this[index.GetOffset(Count)] = value;
    }

    /// <summary>Parent navigation (one level up; the root's parent is itself).</summary>
    public TomlNode Parent
    {
        get
        {
            if (_path.Length == 0)
            {
                return this;
            }
            // Dropping the trailing step addresses the container/parent table:
            // "s[0].name" -> "s[0]" -> "s". Pure path operation (no resolution).
            return new TomlNode(_document, _path.Truncate(_path.Length - 1), _pendingElement);
        }
    }

    private TomlNode GetChild(string key)
    {
        if (IsPendingStaging)
        {
            // Pending (AppendTable) element: keep staging keys into the pending buffer.
            return new TomlNode(_document, _path.AppendKey(key), _pendingElement);
        }

        if (IsElement)
        {
            // Element cursors must resolve to a table before key navigation: arrays
            // are indexed with [int], and missing elements cannot be keyed.
            var loc = ResolveLoc();
            if (loc.Found && !loc.IsSubSpan)
            {
                var node = _document.GetNode(loc.NodeId);
                if (node.Kind is TomlKind.Table or TomlKind.InlineTable)
                {
                    return ChildCursor(key);
                }
                if (node.Kind == TomlKind.Array)
                {
                    throw new TomlUnsupportedEditException(
                        "Navigating inside array elements by key is not supported; address array elements by index.");
                }
            }
            throw new InvalidOperationException(
                $"Cannot index element {ElementIndexText} of '{PathText}' by key: it is not a table.");
        }

        // Safe navigation: keys past a scalar or a missing link resolve to Missing.
        // Strict reads (Get<T>) surface KeyNotFoundException; writes surface precise errors.
        return ChildCursor(key);
    }

    // ------------------------------------------------------------------
    // Write paths
    // ------------------------------------------------------------------

    /// <summary>Upsert through the key indexer with table auto-creation.</summary>
    private void SetValueAtPath(TomlNodePath fullPath, TomlNode value)
    {
        _document.ThrowIfDisposed();

        // Writes must hold the document monitor across path RESOLUTION as well as staging:
        // a concurrent commit would shift node ids between the two phases and anchor the
        // write at a stale node. The inner Edit re-locks reentrantly.
        lock (_document.SyncRoot)
        {
            SetValueAtPathLocked(fullPath, value);
        }
    }

    private void SetValueAtPathLocked(TomlNodePath fullPath, TomlNode value)
    {
        if (IsPendingStaging)
        {
            // Pending (AppendTable) element: stage the key into the buffer.
            if (!_pendingElement!.IsActive)
            {
                throw new InvalidOperationException(
                    _pendingElement!.WasCommitted
                        ? $"The AppendTable element at '{PathText}' was already committed; " +
                          "re-query the element (e.g. doc[\"container\"][^1]) before writing."
                        : $"The AppendTable element at '{PathText}' was discarded via " +
                          "DiscardPendingElement; re-run AppendTable() to stage a new element before writing.");
            }
            _pendingElement.Stage(fullPath.ToKeyStepsAfter(_path.PendingMarkerIndex), value);
            return;
        }

        if (fullPath.HasIndexStep)
        {
            // Writing inside an array element ("s[0].port = v", inline-table members
            // included): the element table must exist; existing keys are replaced in
            // place, missing keys are inserted (anchored to the exact element node).
            var key = fullPath.Last.Key!;
            var parentLoc = ResolvePath(fullPath.Truncate(fullPath.Length - 1), extraIndex: null);
            if (!parentLoc.Found || parentLoc.IsSubSpan)
            {
                throw new InvalidOperationException(
                    $"The array-of-tables element at '{PathText}' no longer exists.");
            }
            var parentNode = _document.GetNode(parentLoc.NodeId);
            if (parentNode.Kind == TomlKind.ArrayOfTables)
            {
                parentLoc = Loc.Node(_document, TomlPathWalker.LastArrayElement(_document, parentLoc.NodeId));
                parentNode = _document.GetNode(parentLoc.NodeId);
            }
            if (parentNode.Kind is not (TomlKind.Table or TomlKind.InlineTable))
            {
                throw new InvalidOperationException(
                    $"Cannot write through element of '{PathText}': it is not a table.");
            }
            _document.NodeUpsertAnchoredAt(parentLoc.NodeId, key, value);
            return;
        }

        _document.NodeUpsert(fullPath.ToKeySteps(), value);
    }

    private void SetElementAtIndex(int index, TomlNode value)
    {
        _document.ThrowIfDisposed();

        lock (_document.SyncRoot)
        {
            SetElementAtIndexLocked(index, value);
        }
    }

    private void SetElementAtIndexLocked(int index, TomlNode value)
    {
        var loc = ResolveElementLoc(index);
        if (loc.Found && !loc.IsSubSpan)
        {
            var elementNode = _document.GetNode(loc.NodeId);
            if (elementNode.Kind is TomlKind.Table or TomlKind.InlineTable)
            {
                if (value is null || !value.IsTable || value.Count == 0)
                {
                    throw new TomlUnsupportedEditException(
                        $"Cannot assign to '{PathText}[{index}]': use a non-empty table or assign to one of its keys.");
                }

                _document.Edit(tx =>
                {
                    foreach (var (key, entry) in value.Entries)
                    {
                        ReadOnlySpan<byte> token = entry.RawUtf8;
                        if (token.IsEmpty)
                        {
                            throw new TomlUnsupportedEditException(
                                $"Cannot copy '{entry.PathText}': only direct key/value entries can be assigned.");
                        }
                        tx.UpsertNode(loc.NodeId, key, token.ToArray());
                    }
                });
                return;
            }

            // Scalar element with node backing: replace the value token.
            _document.NodeUpsertAnchored(loc.NodeId, value);
            return;
        }
        if (loc.Found && loc.IsSubSpan)
        {
            // Nested-array element: replace the absolute sub-span.
            _document.NodeUpsertSpan(loc.Start, loc.Length, value);
            return;
        }

        throw new ArgumentOutOfRangeException(nameof(index), index,
            $"Array at '{PathText}' has no element {index}.");
    }

    /// <summary>Appends one step to a path steps array (allocates a new array; shared prefix otherwise).</summary>
    private static string[] AppendStep(string[]? steps, string key)
    {
        var result = new string[(steps?.Length ?? 0) + 1];
        if (steps is not null)
        {
            steps.CopyTo(result, 0);
        }
        result[^1] = key;
        return result;
    }

    // ------------------------------------------------------------------
    // Scalar reads: Get<T> / Get(default) / TryGet<T>
    // ------------------------------------------------------------------

    /// <summary>
    /// Reads this node as <typeparamref name="T"/>. Missing -> <see cref="TomlKeyNotFoundException"/>;
    /// wrong type -> <see cref="TomlTypeMismatchException"/>. Beyond the native TOML types,
    /// parsable BCL targets (IPAddress, Guid, Version, Int128, ...) parse from the raw token.
    /// </summary>
    public T Get<T>()
    {
        if (_document is null)
        {
            throw new InvalidOperationException(
                "This TomlNode is empty (null). Obtain a node via TomlDocument.Root or indexers.");
        }

        var loc = ResolveLoc();
        if (!loc.Found)
        {
            throw ThrowHelper.KeyNotFound(PathText);
        }

        if (loc.IsSubSpan)
        {
            return TomlNodeReader.GetFromSpan<T>(loc.Span(_document), LazyPathText.FromNode(this));
        }

        return TomlNodeReader.Get<T>(_document, loc.NodeId, LazyPathText.FromNode(this));
    }

    /// <summary>
    /// Reads with a default for the missing case: missing -> <paramref name="defaultValue"/>;
    /// present but wrong type still throws (a wrong config must not be swallowed).
    /// </summary>
    public T Get<T>(T defaultValue)
    {
        if (!Exists)
        {
            return defaultValue!;
        }
        return Get<T>();
    }

    /// <summary>
    /// Safe read: missing, wrong type or unparsable -> false (standard .NET Try*
    /// convention). Exceptions that still surface: <see cref="ObjectDisposedException"/>
    /// on a disposed document (via resolution).
    /// </summary>
    public bool TryGet<T>([MaybeNullWhen(false)] out T value)
    {
        value = default;
        if (_document is null)
        {
            return false;
        }

        var loc = ResolveLoc();
        if (!loc.Found)
        {
            return false;
        }

        if (loc.IsSubSpan)
        {
            return TomlNodeReader.TryGetFromSpan(loc.Span(_document), out value);
        }

        return TomlNodeReader.TryGet(_document, loc.NodeId, out value);
    }

    /// <summary>Reads with a default from a direct child key (missing -> default; wrong type throws).</summary>
    public T GetOrDefault<T>(T defaultValue, string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return this[key].Get(defaultValue);
    }

    /// <summary>
    /// The source text of any date-time kind as written (faithful, lossless).
    /// Throws <see cref="TomlTypeMismatchException"/> for non-date-time kinds.
    /// </summary>
    public string GetDateTimeRaw()
    {
        var kind = Kind;
        if (kind is not (TomlKind.OffsetDateTime or TomlKind.LocalDateTime or TomlKind.LocalDate or TomlKind.LocalTime))
        {
            throw ThrowHelper.TypeMismatch(PathText, TomlKind.LocalDateTime, kind);
        }
        return System.Text.Encoding.UTF8.GetString(RawUtf8);
    }

    /// <summary>Internal: node id when this cursor is an array-of-tables element (node-backed).</summary>
    internal int ElementTableNodeId() => ResolveLoc().TableNodeId;

    // ------------------------------------------------------------------
    // Path helpers
    // ------------------------------------------------------------------

    /// <summary>Dotted path text ("a[0].b[2].c").</summary>
    public string PathText
    {
        get
        {
            if (_document is null) return "<empty>";
            return _path.ToPathText();
        }
    }

    private string ElementIndexText => $"[{(IsElement ? _path.Last.Index : -1)}]";
}
