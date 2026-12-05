using System.Runtime.CompilerServices;

namespace Tomlite;

/// <summary>An append-only buffer whose completed segments transfer to the document without copying.</summary>
internal sealed class SegmentedBuffer<T>
{
    private const int SegmentShift = 12;
    private const int SegmentLength = 1 << SegmentShift;
    private const int SegmentMask = SegmentLength - 1;
    private T[] _first;
    private List<T[]>? _segments;

    public SegmentedBuffer(int capacity = 1)
    {
        _first = capacity == 0 ? Array.Empty<T>() : new T[Math.Clamp(capacity, 1, SegmentLength)];
    }

    public int Count { get; private set; }

    public ref T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
            if (index < SegmentLength) return ref _first[index];
            return ref _segments![(index >> SegmentShift) - 1][index & SegmentMask];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add(T value)
    {
        int index = Count;
        if (index < SegmentLength)
        {
            if (index == _first.Length)
            {
                Array.Resize(ref _first, Math.Min(SegmentLength, Math.Max(1, checked(_first.Length * 2))));
            }
            _first[index] = value;
        }
        else
        {
            int segment = (index >> SegmentShift) - 1;
            _segments ??= new List<T[]>();
            if (segment == _segments.Count) _segments.Add(new T[SegmentLength]);
            _segments[segment][index & SegmentMask] = value;
        }
        Count = checked(index + 1);
    }
}
