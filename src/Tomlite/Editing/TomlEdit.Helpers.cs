namespace Tomlite;

// Small helpers plus the PatchKey/StagedInsert records.

partial class TomlEdit
{
    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static void ValidateNonEmpty(string[] path)
    {
        if (path.Length == 0 || path.Any(string.IsNullOrEmpty))
        {
            throw new TomlException("Path segments must be non-empty.");
        }
    }

    private static string[] CopyPath(ReadOnlySpan<string> path) => path.ToArray();

    private static string BuildPath(string[] path) => string.Join(".", path);

    private static string BuildPath(string[] path, int count) => string.Join(".", path, 0, count);
}

/// <summary>
/// Collision-free identity of a patch target inside one <see cref="TomlEdit"/> transaction.
/// <para>
/// Three disjoint kinds keep real and synthetic targets apart without separator joining:
/// <list type="bullet">
/// <item><see cref="Kind.Node"/>: a baseline node id (path- and anchored writes to the same node coalesce);</item>
/// <item><see cref="Kind.Span"/>: a raw absolute source span (nested-array element writes);</item>
/// <item><see cref="Kind.Path"/>: a logical key path, compared segment-by-segment (staged new keys,
/// pending sections). Segment comparison means a key containing <c>\u0001</c> or any other
/// character can never be confused with a different multi-segment path.</item>
/// </list>
/// </para>
/// </summary>
internal readonly struct PatchKey : IEquatable<PatchKey>
{
    internal enum Kind : byte
    {
        Node = 0,
        Span = 1,
        Path = 2,
    }

    private readonly Kind _kind;
    private readonly int _a;
    private readonly int _b;
    private readonly string[]? _segments;

    // Logical segment count for Kind.Path: stored keys use the full array length, prefix
    // probes (ForPathPrefix) a shorter count over a shared scratch buffer.
    private readonly int _segmentCount;

    private PatchKey(Kind kind, int a, int b, string[]? segments, int segmentCount)
    {
        _kind = kind;
        _a = a;
        _b = b;
        _segments = segments;
        _segmentCount = segmentCount;
    }

    public static PatchKey ForNode(int nodeId) => new(Kind.Node, nodeId, 0, null, 0);

    public static PatchKey ForSpan(int start, int length) => new(Kind.Span, start, length, null, 0);

    /// <summary>Identity of a logical key path (the array is not copied: callers pass owned arrays).</summary>
    public static PatchKey ForPath(string[] segments) => new(Kind.Path, 0, 0, segments, segments.Length);

    /// <summary>
    /// Lookup-only key for the first <paramref name="segmentCount"/> segments of
    /// <paramref name="backing"/>: lets prefix probes (longest pending-section ancestor)
    /// reuse one scratch array instead of allocating a slice per probed length. The backing
    /// array is only read for the duration of the lookup; a probe key must never be stored.
    /// </summary>
    public static PatchKey ForPathPrefix(string[] backing, int segmentCount)
        => new(Kind.Path, 0, 0, backing, segmentCount);

    /// <summary>True for Kind.Node keys; the patch target is then the node <see cref="NodeId"/>.</summary>
    internal readonly bool IsNode => _kind == Kind.Node;

    /// <summary>The baseline node id of a Kind.Node key (valid only when <see cref="IsNode"/>).</summary>
    internal readonly int NodeId => _a;

    public bool Equals(PatchKey other)
    {
        if (_kind != other._kind || _a != other._a || _b != other._b)
        {
            return false;
        }
        if (_kind != Kind.Path)
        {
            return true;
        }

        var left = _segments;
        var right = other._segments;
        if (left is null || right is null)
        {
            return left is null && right is null;
        }
        if (_segmentCount != other._segmentCount)
        {
            return false;
        }
        for (int i = 0; i < _segmentCount; i++)
        {
            if (!string.Equals(left[i], right[i], StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is PatchKey key && Equals(key);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add((byte)_kind);
        hash.Add(_a);
        hash.Add(_b);
        if (_kind == Kind.Path && _segments is not null)
        {
            for (int i = 0; i < _segmentCount; i++)
            {
                hash.Add(_segments[i], StringComparer.Ordinal);
            }
        }
        return hash.ToHashCode();
    }
}

/// <summary>
/// A key line staged into an insertion buffer by this transaction, with the buffer handle
/// needed to rewrite (repeated Upsert) or cancel (Add/Remove) it before commit.
/// </summary>
internal struct StagedInsert
{
    public readonly TomlInsertBuffer Buffer;
    public readonly int LineIndex;
    public readonly string[] KeySegments;
    public bool Active;

    public StagedInsert(TomlInsertBuffer buffer, int lineIndex, string[] keySegments)
    {
        Buffer = buffer;
        LineIndex = lineIndex;
        KeySegments = keySegments;
        Active = true;
    }
}
