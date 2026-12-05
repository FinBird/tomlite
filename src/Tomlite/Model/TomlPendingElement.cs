namespace Tomlite;

/// <summary>
/// Staged writes for a not-yet-committed array-of-tables element created by
/// <see cref="TomlNode.AppendTable"/>. Keys assigned through the element cursor are
/// buffered here and flushed (header + key lines) in a single commit when the element
/// is read, or when any other document operation occurs. Staged keys are relative to
/// the container path, so nested writes (<c>e["tls"]["enabled"]</c>) keep their
/// dotted structure instead of being flattened to the leaf key.
/// </summary>
internal sealed class TomlPendingElement
{
    private readonly TomlDocument _document;
    private readonly string[] _containerPath;
    private readonly List<KeyValuePair<string[], TomlValue>> _entries = new();

    // Element index this pending element landed at after its flush committed (the new
    // [[element]] is appended last). Cursors carrying this element's marker resolve it
    // here, so an old element cursor keeps addressing ITS element even after further
    // appends shift which one is newest. -1 while uncommitted (or after a failed commit).
    private int _committedIndex = -1;

    // Pinned element indexes of the INTERMEDIATE arrays of tables along _containerPath,
    // recorded when the element commits (non-array steps, and the final container step,
    // pin -1: the final landing is _committedIndex itself). Element indexes of an array
    // of tables are stable across supported edits — appends only add to the tail and
    // header removal is not supported — the same invariant _committedIndex relies on;
    // recording the ancestor elements the commit descended through extends that
    // invariant up the path, so a later append to an ANCESTOR container cannot drift
    // this element's identity into the newer element the flat walk would descend to.
    // Published before _committedIndex with release writes (Volatile.Write): lock-free
    // readers acquire on _committedIndex >= 0 first, so the pins are visible with it.
    private int[]? _pinnedAncestorElementIndexes;

    private TomlPendingElement(TomlDocument document, string[] containerPath)
    {
        _document = document;
        _containerPath = containerPath;
    }

    public static TomlPendingElement Acquire(TomlDocument document, string[] containerPath)
    {
        // Acquire mutates document state (flush + publish), so it runs under the document
        // monitor — the same lock every flush and transaction takes.
        lock (document.SyncRoot)
        {
            document.ThrowIfEditing();
            // Flush any previous pending element first (one pending element at a time).
            document.FlushPendingElement();
            var pending = new TomlPendingElement(document, containerPath);
            document.PendingElement = pending;
            return pending;
        }
    }

    /// <summary>True while this element is the document's active pending element.</summary>
    public bool IsActive => ReferenceEquals(_document.PendingElement, this);

    /// <summary>
    /// True once this element's flush committed; the discard path never sets it. Read
    /// with the same acquire semantics as <see cref="ResolveCommittedElementNode"/>.
    /// </summary>
    internal bool WasCommitted => Volatile.Read(ref _committedIndex) >= 0;

    /// <summary>
    /// Stages a relative key path (segments beyond the container path this element appends
    /// to) with the write-side value carried by <paramref name="valueNode"/>. Re-staging the
    /// same relative key replaces the earlier entry (last write wins), mirroring
    /// <see cref="TomlEdit"/>'s staged-key semantics. Entry identity is
    /// segment-by-segment comparison, so a key that contains separator-like characters can
    /// never collide with a different dotted path.
    /// </summary>
    public void Stage(ReadOnlySpan<string> relativePath, TomlNode valueNode)
        => StageValue(relativePath, valueNode.TakeWriteValue());

    /// <summary>Stages a value that is already materialized (e.g. SetArray on a pending key).</summary>
    public void StageValue(ReadOnlySpan<string> relativePath, TomlValue value)
    {
        var key = relativePath.ToArray();
        var entry = new KeyValuePair<string[], TomlValue>(key, value);
        lock (_document.SyncRoot)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                if (EntriesEqual(_entries[i].Key, key))
                {
                    _entries[i] = entry;
                    return;
                }
            }
            _entries.Add(entry);
        }
    }

    /// <summary>Commits the [[header]] + staged key lines in one atomic edit. Callers hold
    /// the document monitor (FlushPendingElement / Acquire); the method re-locks defensively
    /// for direct callers (the monitor is reentrant).</summary>
    public void Flush()
    {
        lock (_document.SyncRoot)
        {
            // Edit would otherwise flush this element again. Restore staging if the
            // transaction rejects the candidate so the caller can correct and retry it.
            _document.PendingElement = null;
            try
            {
                _document.CommitArrayTableElement(_containerPath, _entries.ToArray());
            }
            catch
            {
                _document.PendingElement = this;
                throw;
            }

            _entries.Clear();

            // Past the commit point the pending state must never be restored — a
            // re-flush would append the same element twice (duplicate data, real
            // corruption). Pinning is path-resolution bookkeeping that in practice
            // cannot fail; if it ever does, swallow the exception and leave
            // _committedIndex at -1 so cursors carrying this element's marker resolve
            // to Missing (the -1 fallback in ResolveCommittedElementNode) — a
            // deliberate safe degradation, never corruption.
            try
            {
                PinCommittedElement();
            }
            catch
            {
            }
        }
    }

    /// <summary>
    /// Node id of the array-of-tables element this pending element committed, resolved
    /// against the document's current baseline; -1 when this element never committed
    /// successfully. The container path is re-walked through the ancestor elements
    /// pinned at commit time (intermediate arrays of tables descend into the pinned
    /// element, never "whatever element is newest now"), so appends to an ancestor
    /// container cannot drift the identity; a missing or out-of-range pin degrades to
    /// -1, never throws. This is the marker resolution for cursors carrying this
    /// element: post-commit identity is the pinned element, never the newest one.
    /// </summary>
    internal int ResolveCommittedElementNode(TomlDocument document)
    {
        // Acquire on the committed index first: a non-negative value guarantees the
        // ancestor pins release-written before it are visible to this reader.
        int committedIndex = Volatile.Read(ref _committedIndex);
        if (committedIndex < 0 || !ReferenceEquals(document, _document))
        {
            return -1;
        }

        var pins = Volatile.Read(ref _pinnedAncestorElementIndexes);
        int current = 0; // root
        for (int i = 0; i < _containerPath.Length; i++)
        {
            if (!document.TryFindDirectChild(current, _containerPath[i], out int child))
            {
                return -1;
            }

            if (i == _containerPath.Length - 1)
            {
                current = child; // the append target container
                break;
            }

            var node = document.GetNode(child);
            if (node.Kind == TomlKind.ArrayOfTables)
            {
                // Ancestor pin: descend into the element recorded at commit time. A -1
                // (nothing pinned at this step) or an out-of-range index degrades to
                // not found instead of falling back to the newest element.
                int pinned = pins is not null && i < pins.Length ? pins[i] : -1;
                if (pinned < 0)
                {
                    return -1;
                }
                current = document.GetArrayElementNode(child, pinned);
                if (current < 0)
                {
                    return -1;
                }
            }
            else if (node.Kind is TomlKind.Table or TomlKind.InlineTable)
            {
                current = child;
            }
            else
            {
                return -1; // scalar mid-path: the container cannot exist
            }
        }

        if (document.GetNode(current).Kind != TomlKind.ArrayOfTables)
        {
            return -1;
        }
        return document.GetArrayElementNode(current, committedIndex);
    }

    /// <summary>
    /// Records where the committed element landed: appended last within its container,
    /// so its index is the post-commit element count - 1, and each intermediate array
    /// of tables along the container path pins the element the commit descended into
    /// the same way. The walk mirrors the commit's flat resolution (newest element per
    /// intermediate array), so the pins reproduce that landing exactly while the
    /// containers keep growing afterwards.
    /// </summary>
    private void PinCommittedElement()
    {
        var pins = new int[_containerPath.Length];
        Array.Fill(pins, -1);

        int current = 0; // root
        for (int i = 0; i < _containerPath.Length; i++)
        {
            if (!_document.TryFindDirectChild(current, _containerPath[i], out int child))
            {
                return; // the commit did not establish this path (defensive)
            }

            if (i == _containerPath.Length - 1)
            {
                current = child; // the append target container
                break;
            }

            var node = _document.GetNode(child);
            if (node.Kind == TomlKind.ArrayOfTables)
            {
                int last = _document.GetArrayElementCount(child) - 1;
                if (last < 0)
                {
                    return;
                }
                pins[i] = last;
                current = _document.GetArrayElementNode(child, last);
                if (current < 0)
                {
                    return;
                }
            }
            else if (node.Kind is TomlKind.Table or TomlKind.InlineTable)
            {
                current = child;
            }
            else
            {
                return; // scalar mid-path: the commit cannot have landed here
            }
        }

        // Release-write order: the ancestor pins must be fully in place before the
        // committed index publishes the marker (readers acquire on the index first).
        Volatile.Write(ref _pinnedAncestorElementIndexes, pins);
        Volatile.Write(ref _committedIndex, _document.GetArrayElementCount(current) - 1);
    }

    private static bool EntriesEqual(string[] left, string[] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }
        for (int i = 0; i < left.Length; i++)
        {
            if (!string.Equals(left[i], right[i], StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }
}
