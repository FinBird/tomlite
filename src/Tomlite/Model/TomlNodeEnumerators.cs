namespace Tomlite;

/// <summary>A (key, node) pair with tuple deconstruction support.</summary>
public readonly struct TomlProperty
{
    public string Key { get; }
    public TomlNode Value { get; }

    internal TomlProperty(string key, TomlNode value)
    {
        Key = key;
        Value = value;
    }

    public void Deconstruct(out string key, out TomlNode value)
    {
        key = Key;
        value = Value;
    }
}

/// <summary>
/// Lazy NameId dedup for table enumeration: small child sets dedupe through a linear scan
/// over a growable id array (one small allocation per enumeration); once the array passes
/// <see cref="SetThreshold"/> entries it is upgraded to a HashSet (large tables pay the
/// hash cost, small tables never do). Nothing is allocated until the first child is seen.
/// </summary>
internal struct NameIdDedup
{
    internal const int SetThreshold = 32;

    private int[]? _ids;
    private int _count;
    private HashSet<int>? _set;

    public void Reset()
    {
        _ids = null;
        _count = 0;
        _set = null;
    }

    /// <summary>True when <paramref name="nameId"/> was not seen before (and records it).</summary>
    public bool Add(int nameId)
    {
        if (_set is not null)
        {
            return _set.Add(nameId);
        }

        var ids = _ids;
        if (ids is null)
        {
            _ids = ids = new int[8];
        }

        int count = _count;
        for (int i = 0; i < count; i++)
        {
            if (ids[i] == nameId)
            {
                return false;
            }
        }

        if (count == ids.Length)
        {
            if (count >= SetThreshold)
            {
                var set = new HashSet<int>(count * 2);
                for (int i = 0; i < count; i++)
                {
                    set.Add(ids[i]);
                }
                _set = set;
                return set.Add(nameId);
            }
            Array.Resize(ref _ids, ids.Length * 2);
            ids = _ids;
        }

        ids[count] = nameId;
        _count = count + 1;
        return true;
    }
}

/// <summary>
/// Enumerates the direct children of a table (source order). The owner node id and the
/// child-chain cursor are cached per document version — an edit commit renumbers every
/// node id, so a cached cursor is re-resolved (and the enumeration restarts) whenever
/// <see cref="TomlDocument.Version"/> changes. Keys decode through the interned key
/// table's string cache; dedup is lazy (see <see cref="NameIdDedup"/>).
/// </summary>
public struct TableEntryEnumerator
{
    private readonly TomlNode _owner;
    private int _nodeId;      // resolved owner id; -2 = not yet resolved
    private int _childId;
    private int _version;
    private NameIdDedup _seen;
    private bool _started;

    internal TableEntryEnumerator(TomlNode owner)
    {
        _owner = owner;
        _nodeId = -2;
        _childId = -1;
        _version = -1;
        _seen = default;
        _started = false;
    }

    public TomlProperty Current { get; private set; }

    public bool MoveNext()
    {
        var document = _owner.Document;
        if (document is null)
        {
            return false;
        }

        if (_nodeId == -2 || document.Version != _version)
        {
            _nodeId = _owner.IsElement ? _owner.ElementTableNodeId() : _owner.ResolveNodeId();
            _version = document.Version; // resolution can commit a pending element
            _childId = -1;
            _started = false;
            _seen.Reset();
        }

        if (_nodeId < 0)
        {
            return false;
        }

        if (!_started)
        {
            var node = document.GetNode(_nodeId);
            if (node.Kind is not (TomlKind.Table or TomlKind.InlineTable or TomlKind.ArrayOfTables))
            {
                return false;
            }
            _childId = node.FirstChildId;
            _started = true;
        }
        else if (_childId >= 0)
        {
            _childId = document.GetNode(_childId).NextSiblingId;
        }

        while (_childId >= 0)
        {
            var child = document.GetNode(_childId);
            if (child.NameId >= 0 && _seen.Add(child.NameId))
            {
                var key = document.Keys.GetName(child.NameId);
                // Same child construction as key navigation: the child cursor keeps the
                // owner's index steps, so values inside array elements stay anchored to
                // THEIR element (never re-resolving through the container's last one).
                Current = new TomlProperty(key, _owner.ChildCursor(key));
                return true;
            }
            _childId = child.NextSiblingId;
        }

        return false;
    }

    public readonly TableEntryEnumerator GetEnumerator() => this;
}

/// <summary>Enumerates direct child key names of a table (per-version caching, lazy dedup).</summary>
public struct TableKeyEnumerator
{
    private readonly TomlNode _owner;
    private int _nodeId;      // resolved owner id; -2 = not yet resolved
    private int _childId;
    private int _version;
    private NameIdDedup _seen;
    private bool _started;

    internal TableKeyEnumerator(TomlNode owner)
    {
        _owner = owner;
        _nodeId = -2;
        _childId = -1;
        _version = -1;
        _seen = default;
        _started = false;
    }

    public string Current { get; private set; } = "";

    public bool MoveNext()
    {
        var document = _owner.Document;
        if (document is null) return false;

        if (_nodeId == -2 || document.Version != _version)
        {
            _nodeId = _owner.IsElement ? _owner.ElementTableNodeId() : _owner.ResolveNodeId();
            _version = document.Version; // resolution can commit a pending element
            _childId = -1;
            _started = false;
            _seen.Reset();
        }

        if (_nodeId < 0) return false;

        if (!_started)
        {
            var node = document.GetNode(_nodeId);
            if (node.Kind is not (TomlKind.Table or TomlKind.InlineTable or TomlKind.ArrayOfTables))
            {
                return false;
            }
            _childId = node.FirstChildId;
            _started = true;
        }
        else if (_childId >= 0)
        {
            _childId = document.GetNode(_childId).NextSiblingId;
        }

        while (_childId >= 0)
        {
            var child = document.GetNode(_childId);
            if (child.NameId >= 0 && _seen.Add(child.NameId))
            {
                Current = document.Keys.GetName(child.NameId);
                return true;
            }
            _childId = child.NextSiblingId;
        }

        return false;
    }

    public readonly TableKeyEnumerator GetEnumerator() => this;
}

/// <summary>Enumerates direct child key names as raw UTF-8 spans (zero string allocations).</summary>
public ref struct TableUtf8KeyEnumerator
{
    private readonly TomlNode _owner;
    private int _nodeId;      // resolved owner id; -2 = not yet resolved
    private int _childId;
    private int _version;
    private NameIdDedup _seen;
    private bool _started;

    internal TableUtf8KeyEnumerator(TomlNode owner)
    {
        _owner = owner;
        _nodeId = -2;
        _childId = -1;
        _version = -1;
        _seen = default;
        _started = false;
    }

    public ReadOnlySpan<byte> Current { get; private set; }

    public bool MoveNext()
    {
        var document = _owner.Document;
        if (document is null) return false;

        if (_nodeId == -2 || document.Version != _version)
        {
            _nodeId = _owner.IsElement ? _owner.ElementTableNodeId() : _owner.ResolveNodeId();
            _version = document.Version; // resolution can commit a pending element
            _childId = -1;
            _started = false;
            _seen.Reset();
        }

        if (_nodeId < 0) return false;

        if (!_started)
        {
            var node = document.GetNode(_nodeId);
            if (node.Kind is not (TomlKind.Table or TomlKind.InlineTable or TomlKind.ArrayOfTables))
            {
                return false;
            }
            _childId = node.FirstChildId;
            _started = true;
        }
        else if (_childId >= 0)
        {
            _childId = document.GetNode(_childId).NextSiblingId;
        }

        while (_childId >= 0)
        {
            var child = document.GetNode(_childId);
            if (child.NameId >= 0 && _seen.Add(child.NameId))
            {
                Current = document.Keys.GetSpan(child.NameId);
                return true;
            }
            _childId = child.NextSiblingId;
        }

        return false;
    }

    public readonly TableUtf8KeyEnumerator GetEnumerator() => this;
}

/// <summary>
/// Enumerates elements of an array or array of tables. MoveNext advances a cached
/// sibling-chain cursor (O(1) per element over the parse-time firstId/sibling layout the
/// <see cref="TomlArrayIndex"/> checkpoints are built on), re-captured whenever the
/// document version changes. Each yielded element is still a fresh lazy path cursor (a
/// <see cref="TomlNode"/> allocation per element is part of the public contract — cursors
/// must stay independent, so they cannot share one instance), and reading it resolves its
/// path against the current baseline.
/// </summary>
public struct ArrayElementEnumerator
{
    private readonly TomlNode _owner;
    private int _index;
    private int _count;          // -1 until the first MoveNext
    private int _version;
    private int _ownerId;        // resolved owner node id; -1 for sub-span owners
    private int _childId;        // sibling cursor: node id of element _cursorIndex (-1 exhausted)
    private int _cursorIndex;    // chain position _childId points at (0 after a re-location)

    internal ArrayElementEnumerator(TomlNode owner)
    {
        _owner = owner;
        _index = 0;
        _count = -1;
        _version = -1;
        _ownerId = -1;
        _childId = -1;
        _cursorIndex = 0;
    }

    public TomlNode Current { get; private set; } = null!;

    public bool MoveNext()
    {
        var document = _owner.Document;
        if (document is null)
        {
            return false;
        }

        // Re-locate per document version: a count or child cursor cached from an older
        // baseline is stale the moment an edit commits (same rule as any node id handle).
        if (_count < 0 || document.Version != _version)
        {
            _count = _owner.Count;
            _ownerId = _owner.ResolveNodeId();
            _version = document.Version; // resolution can commit a pending element
            _childId = _ownerId >= 0 ? document.GetNode(_ownerId).FirstChildId : -1;
            _cursorIndex = 0;
        }

        if (_index >= _count)
        {
            return false;
        }

        if (_ownerId >= 0)
        {
            // Catch the sibling cursor up to the element being yielded: on a fresh or
            // re-located cursor this resumes at the same index in the new baseline (the
            // walk reuses the same chain the array index's checkpoints point into); on
            // an unedited continuation _cursorIndex already equals _index, so this is a
            // no-op and the advance below is the single O(1) step per MoveNext.
            while (_cursorIndex < _index && _childId >= 0)
            {
                _childId = document.GetNode(_childId).NextSiblingId;
                _cursorIndex++;
            }

            if (_childId < 0)
            {
                return false; // sibling chain shorter than the cached count (defensive)
            }

            _childId = document.GetNode(_childId).NextSiblingId;
            _cursorIndex++;
        }

        Current = _owner.ElementAt(_index);
        _index++;
        return true;
    }

    public readonly ArrayElementEnumerator GetEnumerator() => this;
}
