using System.Runtime.CompilerServices;

namespace Tomlite;

/// <summary>
/// Compact scalar array element: only the value span, 8 bytes per element (A3). Key,
/// header, and line-trivia metadata are not needed; ParentId and NextSiblingId are not
/// stored per element either — they are derived at read time from
/// <see cref="PureScalarRun"/> ranges (parent, via binary search) and from the implicit
/// "next = handle+1 while the chain stays on consecutive scalar handles" rule plus the
/// sparse sibling-override table (next). Pure-scalar chains — the bulk case — therefore
/// cost no per-element link storage at all.
/// </summary>
internal struct ScalarArrayEntry
{
    internal const int HandleFlag = 1 << 30;
    public int ValueStart;
    public int ValueLength;
}

/// <summary>
/// Contiguous run of scalar-array element indexes owned by one parent array. Runs are
/// disjoint, sorted ascending by <see cref="FirstIndex"/> (appends are globally ordered),
/// and cover every scalar element exactly once, so (parent, next) derivation is a binary
/// search. A mixed array (scalars interleaved with structural element nodes) owns one run
/// per contiguous scalar stretch; a pure-scalar array owns exactly one.
/// </summary>
/// <remarks>
/// <para>Prerequisite contract: the "consecutive scalar handle = same run" derivation is
/// only sound because runs are computed from a single, internally consistent parse.
/// Editing upholds this by being a full re-parse — <c>TomlEdit → TomlPatchWriter.Apply →
/// TomlParser.TryParse → TomlDocument.CommitNewBaseline</c> — so the published baseline's
/// runs, sibling overrides, kind table and element buffer are always rebuilt together by
/// one builder pass. Any future in-place edit path that mutates one of these structures
/// without re-running the builder would invalidate the derivation and must be treated as
/// a contract violation.</para>
/// </remarks>
internal readonly struct PureScalarRun
{
    public PureScalarRun(int firstIndex, int count, int parentId)
    {
        FirstIndex = firstIndex;
        Count = count;
        ParentId = parentId;
    }

    public int FirstIndex { get; }
    public int Count { get; }
    public int ParentId { get; }
}

/// <summary>
/// Byte-per-element kind side table running parallel to a
/// <see cref="SegmentedBuffer{ScalarArrayEntry}"/> (adding a byte field to
/// <see cref="ScalarArrayEntry"/> would grow it from 16 to 20 bytes, so kinds live here
/// instead as one byte per element). The parser records each scalar's kind at append time;
/// index i always corresponds to scalar element i. Growth is append-only, exactly like the
/// entry buffer (which has no removal path), so the two stay in lockstep as long as the
/// builder appends to both together.
/// </summary>
internal sealed class ScalarKindTable
{
    internal const byte EscapeFreeFlag = 0x80;
    internal const byte KindMask = 0x7F;
    private const int ChunkShift = 12; // matches SegmentedBuffer<T> segment length (4096)
    private const int ChunkLength = 1 << ChunkShift;
    private const int ChunkMask = ChunkLength - 1;

    private readonly List<byte[]> _chunks = new();
    private int _count;

    public int Count => _count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add(byte kind)
    {
        int index = _count;
        int chunk = index >> ChunkShift;
        if (chunk == _chunks.Count)
        {
            _chunks.Add(new byte[ChunkLength]);
        }
        _chunks[chunk][index & ChunkMask] = kind;
        _count = checked(index + 1);
    }

    public byte Get(int index)
    {
        if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
        return _chunks[index >> ChunkShift][index & ChunkMask];
    }

    /// <summary>True when element <paramref name="index"/> has a recorded kind.</summary>
    public bool Has(int index) => (uint)index < (uint)_count;
}

/// <summary>Counts and bounded random access for an array's source-ordered child handles.</summary>
internal readonly struct TomlArrayIndex
{
    internal const int CheckpointStride = 64;
    public TomlArrayIndex(int count, int firstId, bool contiguous, int[]? checkpoints)
    {
        Count = count;
        FirstId = firstId;
        Contiguous = contiguous;
        Checkpoints = checkpoints;
    }

    public int Count { get; }
    public int FirstId { get; }
    public bool Contiguous { get; }
    public int[]? Checkpoints { get; }

    public int GetElement(TomlDocument document, int index)
    {
        if ((uint)index >= (uint)Count) return -1;
        if (Contiguous) return FirstId + index;
        int child = Checkpoints is null ? FirstId : Checkpoints[index / CheckpointStride];
        int remaining = Checkpoints is null ? index : index % CheckpointStride;
        while (remaining-- > 0) child = document.GetNode(child).NextSiblingId;
        return child;
    }
}
