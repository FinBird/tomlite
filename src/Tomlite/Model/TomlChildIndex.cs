using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tomlite;

/// <summary>
/// Flat power-of-2 open-addressing map from <c>(parentId, nameId)</c> to child node id.
/// Packs key and value together per bucket so linear probing hits a single cache line and
/// omits forced loop inlining so callers such as <see cref="TomlSemanticBuilder"/> promote
/// cleanly through TieredPGO.
/// </summary>
internal sealed class TomlChildIndex
{
    private const ulong FibonacciMultiplier = 0x9E3779B97F4A7C15UL;

    private struct Entry
    {
        public ulong Key; // 0 = empty; non-zero = packed ((uint)parentId << 32 | (uint)nameId) + 1
        public int Value;
    }

    private Entry[] _entries;
    private int _count;
    private int _mask;
    private int _shift;

    public TomlChildIndex(int initialCapacity = 0)
    {
        if (initialCapacity <= 0)
        {
            _entries = [];
            return;
        }

        int size = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(4, initialCapacity));
        _entries = new Entry[size];
        _mask = size - 1;
        _shift = 64 - BitOperations.TrailingZeroCount((uint)size);
    }

    public int Count => _count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Pack(int parentId, int nameId)
        => (((ulong)(uint)parentId << 32) | (uint)nameId) + 1UL;

    public bool TryGetValue(int parentId, int nameId, out int nodeId)
    {
        Entry[] entries = _entries;
        if (entries.Length == 0)
        {
            nodeId = 0;
            return false;
        }

        ulong storedKey = Pack(parentId, nameId);
        if (storedKey == 0)
        {
            nodeId = 0;
            return false;
        }

        int mask = _mask;
        int idx = (int)((storedKey * FibonacciMultiplier) >> _shift);
        ref Entry table = ref MemoryMarshal.GetArrayDataReference(entries);
        while (true)
        {
            ref Entry e = ref Unsafe.Add(ref table, idx);
            if (e.Key == storedKey)
            {
                nodeId = e.Value;
                return true;
            }
            if (e.Key == 0)
            {
                nodeId = 0;
                return false;
            }
            idx = (idx + 1) & mask;
        }
    }

    public bool TryGetValue(long packedKey, out int nodeId)
    {
        Entry[] entries = _entries;
        if (entries.Length == 0)
        {
            nodeId = 0;
            return false;
        }

        ulong storedKey = unchecked((ulong)packedKey + 1UL);
        if (storedKey == 0)
        {
            nodeId = 0;
            return false;
        }

        int mask = _mask;
        int idx = (int)((storedKey * FibonacciMultiplier) >> _shift);
        ref Entry table = ref MemoryMarshal.GetArrayDataReference(entries);
        while (true)
        {
            ref Entry e = ref Unsafe.Add(ref table, idx);
            if (e.Key == storedKey)
            {
                nodeId = e.Value;
                return true;
            }
            if (e.Key == 0)
            {
                nodeId = 0;
                return false;
            }
            idx = (idx + 1) & mask;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set(int parentId, int nameId, int nodeId)
        => SetPacked(Pack(parentId, nameId), nodeId);

    public int this[long packedKey]
    {
        set => SetPacked(unchecked((ulong)packedKey + 1UL), value);
    }

    /// <summary>
    /// Ensures at least <paramref name="capacity"/> bucket slots and returns the current bucket array length.
    /// </summary>
    public int EnsureCapacity(int capacity)
    {
        if (capacity <= _entries.Length)
        {
            return _entries.Length;
        }

        int target = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(4, capacity));
        ResizeTo(target);
        return _entries.Length;
    }

    private void SetPacked(ulong storedKey, int nodeId)
    {
        if ((_count + 1) * 4 > _entries.Length * 3)
        {
            Resize();
        }

        Entry[] entries = _entries;
        int mask = _mask;
        int idx = (int)((storedKey * FibonacciMultiplier) >> _shift);
        ref Entry table = ref MemoryMarshal.GetArrayDataReference(entries);
        while (true)
        {
            ref Entry e = ref Unsafe.Add(ref table, idx);
            if (e.Key == storedKey)
            {
                e.Value = nodeId;
                return;
            }
            if (e.Key == 0)
            {
                e.Key = storedKey;
                e.Value = nodeId;
                _count++;
                return;
            }
            idx = (idx + 1) & mask;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Resize()
        => ResizeTo(_entries.Length == 0 ? 4 : _entries.Length * 2);

    private void ResizeTo(int newSize)
    {
        Entry[] oldEntries = _entries;
        Entry[] newEntries = new Entry[newSize];
        int mask = newSize - 1;
        int shift = 64 - BitOperations.TrailingZeroCount((uint)newSize);
        ref Entry newTable = ref MemoryMarshal.GetArrayDataReference(newEntries);

        for (int i = 0; i < oldEntries.Length; i++)
        {
            Entry old = oldEntries[i];
            if (old.Key == 0) continue;

            int idx = (int)((old.Key * FibonacciMultiplier) >> shift);
            while (Unsafe.Add(ref newTable, idx).Key != 0)
            {
                idx = (idx + 1) & mask;
            }
            Unsafe.Add(ref newTable, idx) = old;
        }

        _entries = newEntries;
        _mask = mask;
        _shift = shift;
    }
}
