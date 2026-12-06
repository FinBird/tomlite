using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Tomlite;

/// <summary>
/// Interning table for key names. Escape-free keys parsed from an owned source buffer
/// reference slices of that buffer directly (zero <c>byte[]</c> allocation per key);
/// decoded/synthetic keys copy into a contiguous byte arena. Keys are compared with
/// ordinal byte equality — TOML keys are case-sensitive and never Unicode-normalized.
/// </summary>
internal sealed partial class TomlKeyTable
{
    private struct KeyEntry
    {
        public int Hash;
        public int Offset; // >= 0: offset into _source; < 0: bitwise complement of offset into _arena
        public int Length;
    }

    private readonly byte[]? _source;
    private KeyEntry[] _entries;
    private int _count;
    private int[] _slots; // 0 = empty; >0 = entry id + 1
    private byte[]? _arena;
    private int _arenaLength;

    // Lazily filled string forms of _entries (parallel array; null = not yet decoded).
    // The key table is built once per parse and replaced wholesale on edit, so the
    // cache never observes a mutation of an existing entry.
    private string?[]? _stringCache;

    public TomlKeyTable(int initialCapacity = 0)
        : this(null, initialCapacity)
    {
    }

    public TomlKeyTable(byte[]? source, int initialCapacity = 0)
    {
        _source = source;
        if (initialCapacity <= 0)
        {
            _entries = [];
            _slots = [];
            return;
        }

        int entryCap = Math.Max(4, initialCapacity);
        int slotCount = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(8, entryCap * 2));
        _entries = new KeyEntry[entryCap];
        _slots = new int[slotCount];
    }

    /// <summary>
    /// Interns an escape-free slice directly inside the document's immutable source buffer
    /// without allocating or copying a per-key byte array.
    /// </summary>
    public int InternSourceSlice(int sourceOffset, int length)
    {
        Debug.Assert(_source is not null);
        ReadOnlySpan<byte> key = _source.AsSpan(sourceOffset, length);
        int hash = HashBytes(key);

        int[] slots = _slots;
        if (slots.Length > 0)
        {
            int mask = slots.Length - 1;
            int idx = hash & mask;
            while (true)
            {
                int slotVal = slots[idx];
                if (slotVal == 0)
                {
                    break;
                }
                int id = slotVal - 1;
                ref readonly KeyEntry e = ref _entries[id];
                if (e.Hash == hash && e.Length == length && GetEntrySpan(in e).SequenceEqual(key))
                {
                    return id;
                }
                idx = (idx + 1) & mask;
            }
        }

        return AddEntry(hash, sourceOffset, length);
    }

    public int Intern(ReadOnlySpan<byte> key)
    {
        int hash = HashBytes(key);

        int[] slots = _slots;
        if (slots.Length > 0)
        {
            int mask = slots.Length - 1;
            int idx = hash & mask;
            while (true)
            {
                int slotVal = slots[idx];
                if (slotVal == 0)
                {
                    break;
                }
                int id = slotVal - 1;
                ref readonly KeyEntry e = ref _entries[id];
                if (e.Hash == hash && e.Length == key.Length && GetEntrySpan(in e).SequenceEqual(key))
                {
                    return id;
                }
                idx = (idx + 1) & mask;
            }
        }

        int arenaOffset = _arenaLength;
        if (!key.IsEmpty)
        {
            int needed = checked(arenaOffset + key.Length);
            if (_arena is null || needed > _arena.Length)
            {
                int newLen = _arena is null ? Math.Max(64, needed) : Math.Max(_arena.Length * 2, needed);
                Array.Resize(ref _arena, newLen);
            }
            key.CopyTo(_arena.AsSpan(arenaOffset));
            _arenaLength = needed;
        }

        return AddEntry(hash, ~arenaOffset, key.Length);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ReadOnlySpan<byte> GetEntrySpan(in KeyEntry e)
    {
        if (e.Length == 0) return ReadOnlySpan<byte>.Empty;
        return e.Offset >= 0
            ? _source.AsSpan(e.Offset, e.Length)
            : _arena.AsSpan(~e.Offset, e.Length);
    }

    private int AddEntry(int hash, int encodedOffset, int length)
    {
        if ((_count + 1) * 3 > _slots.Length * 2)
        {
            ResizeSlots();
        }
        if (_count == _entries.Length)
        {
            Array.Resize(ref _entries, _entries.Length == 0 ? 4 : _entries.Length * 2);
        }

        int id = _count++;
        _entries[id] = new KeyEntry
        {
            Hash = hash,
            Offset = encodedOffset,
            Length = length,
        };

        int mask = _slots.Length - 1;
        int idx = hash & mask;
        while (_slots[idx] != 0)
        {
            idx = (idx + 1) & mask;
        }
        _slots[idx] = id + 1;
        return id;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ResizeSlots()
    {
        int newSize = _slots.Length == 0 ? 8 : _slots.Length * 2;
        int[] newSlots = new int[newSize];
        int mask = newSize - 1;

        for (int id = 0; id < _count; id++)
        {
            int idx = _entries[id].Hash & mask;
            while (newSlots[idx] != 0)
            {
                idx = (idx + 1) & mask;
            }
            newSlots[idx] = id + 1;
        }

        _slots = newSlots;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<byte> GetSpan(int nameId) => GetEntrySpan(in _entries[nameId]);

    /// <summary>
    /// Decoded (cached) string form of an interned key. Enumerators use this instead of
    /// calling Encoding.UTF8.GetString per visited child: the first visit of a name
    /// decodes once, every later visit reuses the instance.
    /// </summary>
    public string GetName(int nameId)
    {
        var cache = Volatile.Read(ref _stringCache);
        if (cache is null || (uint)nameId >= (uint)cache.Length)
        {
            cache = EnsureStringCacheSlow(nameId);
        }
        var cached = Volatile.Read(ref cache[nameId]);
        if (cached is null)
        {
            cached = Encoding.UTF8.GetString(GetSpan(nameId));
            Volatile.Write(ref cache[nameId], cached); // benign race: equivalent instances
        }
        return cached;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private string?[] EnsureStringCacheSlow(int nameId)
    {
        while (true)
        {
            var current = Volatile.Read(ref _stringCache);
            if (current is not null && (uint)nameId < (uint)current.Length)
            {
                return current;
            }

            int targetLen = Math.Max(_count, nameId + 1);
            var next = new string?[targetLen];
            if (current is not null)
            {
                for (int i = 0; i < current.Length; i++)
                {
                    next[i] = Volatile.Read(ref current[i]);
                }
            }

            if (ReferenceEquals(Interlocked.CompareExchange(ref _stringCache, next, current), current))
            {
                return next;
            }
        }
    }

    /// <summary>
    /// Looks up an interned id by decoded UTF-8 key bytes (ordinal comparison); -1 when absent.
    /// Allocation-free: probes the flat open-addressing table directly against the span.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int TryGetId(ReadOnlySpan<byte> key)
    {
        if (_count == 0) return -1;

        int hash = HashBytes(key);
        int[] slots = _slots;
        int mask = slots.Length - 1;
        int idx = hash & mask;
        while (true)
        {
            int slotVal = slots[idx];
            if (slotVal == 0) return -1;

            int id = slotVal - 1;
            ref readonly KeyEntry e = ref _entries[id];
            if (e.Hash == hash && e.Length == key.Length && GetEntrySpan(in e).SequenceEqual(key))
            {
                return id;
            }
            idx = (idx + 1) & mask;
        }
    }

    public int Count => _count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int HashBytes(ReadOnlySpan<byte> data)
    {
        unchecked
        {
            ulong hash = 0x9E3779B97F4A7C15UL ^ ((ulong)(uint)data.Length * 0xBF58476D1CE4E5B9UL);
            ref byte ptr = ref MemoryMarshal.GetReference(data);
            int remaining = data.Length;

            while (remaining >= 8)
            {
                ulong v = Unsafe.ReadUnaligned<ulong>(ref ptr);
                hash = BitOperations.RotateLeft(hash ^ v, 27) * 0x9E3779B97F4A7C15UL;
                ptr = ref Unsafe.Add(ref ptr, 8);
                remaining -= 8;
            }
            if (remaining >= 4)
            {
                uint v4 = Unsafe.ReadUnaligned<uint>(ref ptr);
                hash = BitOperations.RotateLeft(hash ^ v4, 27) * 0x9E3779B97F4A7C15UL;
                ptr = ref Unsafe.Add(ref ptr, 4);
                remaining -= 4;
            }
            if (remaining >= 2)
            {
                ushort v2 = Unsafe.ReadUnaligned<ushort>(ref ptr);
                hash = BitOperations.RotateLeft(hash ^ v2, 13) * 0x9E3779B97F4A7C15UL;
                ptr = ref Unsafe.Add(ref ptr, 2);
                remaining -= 2;
            }
            if (remaining != 0)
            {
                hash = BitOperations.RotateLeft(hash ^ ptr, 11) * 0x9E3779B97F4A7C15UL;
            }

            hash ^= hash >> 33;
            hash *= 0xFF51AFD7ED558CCDUL;
            hash ^= hash >> 33;
            return (int)(hash ^ (hash >> 32));
        }
    }
}
