using System.Text;

namespace Tomlite;

/// <summary>
/// One step of a <see cref="TomlNodePath"/>: either a table key or an element index.
/// A step with a null key addresses an array / array-of-tables element by zero-based
/// index; a step with a key addresses a child table entry. The two forms interleave
/// freely, which is what lets one cursor representation cover every location a TOML
/// document can express ("servers.pool[2].ports[0]").
/// </summary>
internal readonly struct TomlNodeStep : IEquatable<TomlNodeStep>
{
    /// <summary>Child key (null for an index step).</summary>
    public readonly string? Key;

    /// <summary>Element index (meaningless for key steps). -1 is the pending
    /// AppendTable marker: "the array's newest, not-yet-queried element".</summary>
    public readonly int Index;

    private TomlNodeStep(string? key, int index)
    {
        Key = key;
        Index = index;
    }

    public bool IsIndex => Key is null;

    public static TomlNodeStep FromKey(string key) => new(key, 0);

    public static TomlNodeStep FromIndex(int index) => new(null, index);

    public bool Equals(TomlNodeStep other)
        => Key is null
            ? other.Key is null && Index == other.Index
            : other.Key is not null && string.Equals(Key, other.Key, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is TomlNodeStep step && Equals(step);

    public override int GetHashCode() => Key is null ? Index.GetHashCode() : Key.GetHashCode();

    public static bool operator ==(TomlNodeStep left, TomlNodeStep right) => left.Equals(right);
    public static bool operator !=(TomlNodeStep left, TomlNodeStep right) => !left.Equals(right);
}

/// <summary>
/// Immutable sequence of key/index steps addressing a <see cref="TomlNode"/> cursor.
/// Cursors store paths (never node ids), so every access re-resolves against the
/// document's current baseline and handles never go stale across edits.
/// </summary>
/// <remarks>
/// Structural sharing: the steps live in a persistent cons chain (each step links to its
/// parent), so Append/Truncate are O(1) with one small node allocation instead of copying
/// the whole step array per level. Consumers that need random access (the resolver walks
/// the path front-to-back) materialize a dense array once per path instance and cache it.
/// The cons chain itself is never mutated, preserving the type's immutability contract;
/// equality stays value-based over the step sequence.
/// </remarks>
internal sealed class TomlNodePath
{
    /// <summary>One cons cell: a step plus the path prefix it extends.</summary>
    private sealed class Node
    {
        public readonly TomlNodeStep Step;
        public readonly Node? Parent;

        public Node(TomlNodeStep step, Node? parent)
        {
            Step = step;
            Parent = parent;
        }
    }

    public static readonly TomlNodePath Empty = new(head: null, length: 0);

    private readonly Node? _head;   // last step; null for the empty path
    private readonly int _length;
    private TomlNodeStep[]? _dense; // lazily materialized root->leaf view (cached)

    private TomlNodePath(Node? head, int length)
    {
        _head = head;
        _length = length;
    }

    public int Length => _length;

    public TomlNodeStep this[int index] => Dense()[index];

    /// <summary>The last step (path is never empty when Length > 0).</summary>
    public TomlNodeStep Last => _head!.Step;

    /// <summary>The cached root->leaf array, materialized on first random access.</summary>
    private TomlNodeStep[] Dense()
    {
        var dense = _dense;
        if (dense is null)
        {
            dense = new TomlNodeStep[_length];
            var node = _head;
            for (int i = _length - 1; i >= 0; i--)
            {
                dense[i] = node!.Step;
                node = node.Parent;
            }
            _dense = dense; // benign race: equivalent arrays, one wins
        }
        return dense;
    }

    /// <summary>Builds a path from pure key steps (the document flat-path shape).</summary>
    public static TomlNodePath FromKeys(string[]? keys)
    {
        if (keys is null || keys.Length == 0)
        {
            return Empty;
        }
        Node? head = null;
        for (int i = 0; i < keys.Length; i++)
        {
            head = new Node(TomlNodeStep.FromKey(keys[i]), head);
        }
        return new TomlNodePath(head, keys.Length);
    }

    public TomlNodePath AppendKey(string key) => new(new Node(TomlNodeStep.FromKey(key), _head), _length + 1);

    public TomlNodePath AppendIndex(int index) => new(new Node(TomlNodeStep.FromIndex(index), _head), _length + 1);

    /// <summary>Prefix of the first <paramref name="length"/> steps (shared when equal length).</summary>
    public TomlNodePath Truncate(int length)
    {
        if (length == _length)
        {
            return this;
        }
        if (length < 0 || length > _length)
        {
            throw new ArgumentOutOfRangeException(nameof(length));
        }
        var node = _head;
        for (int i = _length - length; i > 0; i--)
        {
            node = node!.Parent;
        }
        return new TomlNodePath(node, length);
    }

    /// <summary>
    /// Position of the pending AppendTable marker (an index step of -1), or -1 when
    /// this path addresses a committed location.
    /// </summary>
    public int PendingMarkerIndex
    {
        get
        {
            var steps = Dense();
            for (int i = 0; i < steps.Length; i++)
            {
                if (steps[i].IsIndex && steps[i].Index < 0)
                {
                    return i;
                }
            }
            return -1;
        }
    }

    /// <summary>True when any step is an index (the cursor lives inside an array level).</summary>
    public bool HasIndexStep
    {
        get
        {
            for (var node = _head; node is not null; node = node.Parent)
            {
                if (node.Step.IsIndex)
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>True when an index step occurs after the pending marker (post-flush navigation).</summary>
    public bool HasIndexAfter(int from)
    {
        var steps = Dense();
        for (int i = from + 1; i < steps.Length; i++)
        {
            if (steps[i].IsIndex)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Position of the last key step, or -1 when every step is an index.</summary>
    public int LastKeyIndex
    {
        get
        {
            var steps = Dense();
            for (int i = steps.Length - 1; i >= 0; i--)
            {
                if (!steps[i].IsIndex)
                {
                    return i;
                }
            }
            return -1;
        }
    }

    /// <summary>
    /// True when an index step occurs before <paramref name="before"/>. With
    /// <paramref name="before"/> at the last key step this detects internal index
    /// steps: an index ahead of the final key addresses one specific element instead
    /// of the newest one the flat key walk would descend into.
    /// </summary>
    public bool HasIndexBefore(int before)
    {
        var steps = Dense();
        int n = before < steps.Length ? before : steps.Length;
        for (int i = 0; i < n; i++)
        {
            if (steps[i].IsIndex)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>All key steps as a flat dotted-path array (skips index steps).</summary>
    public string[] ToKeySteps()
    {
        var steps = Dense();
        var keys = new string[steps.Length];
        int n = 0;
        foreach (var step in steps)
        {
            if (!step.IsIndex)
            {
                keys[n++] = step.Key!;
            }
        }
        Array.Resize(ref keys, n);
        return keys;
    }

    /// <summary>Key steps after the given position (pending staging relative path).</summary>
    public string[] ToKeyStepsAfter(int from)
    {
        var steps = Dense();
        var keys = new string[steps.Length];
        int n = 0;
        for (int i = from + 1; i < steps.Length; i++)
        {
            if (!steps[i].IsIndex)
            {
                keys[n++] = steps[i].Key!;
            }
        }
        Array.Resize(ref keys, n);
        return keys;
    }

    /// <summary>Dotted rendering used by <see cref="TomlNode.PathText"/> ("a[0].b[1]").</summary>
    public string ToPathText()
    {
        if (_length == 0)
        {
            return string.Empty;
        }
        var builder = new StringBuilder();
        bool atRoot = true;
        foreach (var step in Dense())
        {
            if (step.IsIndex)
            {
                builder.Append('[').Append(step.Index).Append(']');
            }
            else
            {
                if (!atRoot)
                {
                    builder.Append('.');
                }
                builder.Append(TomlPath.EncodeSegment(step.Key!));
            }
            atRoot = false;
        }
        return builder.ToString();
    }

    public bool StepsEqual(TomlNodePath other)
        => ReferenceEquals(this, other)
           || (_length == other._length && StepsEqualNodes(_head, other._head));

    /// <summary>Compares two cons chains step by value (alignment from the leaf is order-free).</summary>
    private static bool StepsEqualNodes(Node? left, Node? right)
    {
        while (left is not null && right is not null)
        {
            if (!left.Step.Equals(right.Step))
            {
                return false;
            }
            left = left.Parent;
            right = right.Parent;
        }
        return left is null && right is null;
    }

    public override bool Equals(object? obj) => obj is TomlNodePath path && StepsEqual(path);

    public override int GetHashCode()
    {
        // Leaf->root accumulation (no dense materialization needed); values differ from the
        // historical root->leaf order but stay stable within a process and consistent with
        // the unchanged value-based equality.
        var hash = new HashCode();
        for (var node = _head; node is not null; node = node.Parent)
        {
            if (node.Step.IsIndex)
            {
                hash.Add(true);
                hash.Add(node.Step.Index);
            }
            else
            {
                hash.Add(false);
                hash.Add(node.Step.Key!);
            }
        }
        return hash.ToHashCode();
    }
}
