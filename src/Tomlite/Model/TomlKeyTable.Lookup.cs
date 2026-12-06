using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;

namespace Tomlite;

internal sealed partial class TomlKeyTable
{
    private const int LookupBuildThreshold = 16;
    private const int SmallKeyTable = 32;
    private const int CacheSlots = 128;
    private const int CacheWays = 4;
    private const int MaxCachedMissChars = 64;
    private const int StackKeyBytes = 256;
    private const int MaxStackKeyBytes = 1024;

    private sealed class CachedName(string text, int id)
    {
        public readonly string Text = text;
        public readonly int Id = id;
    }

    private sealed class NameCache
    {
        public readonly CachedName?[] Entries = new CachedName?[CacheSlots];
        public int UncachedLookups;
    }

    // String lookups operate only on published key tables. The cache therefore belongs
    // to one baseline and is discarded with it on edit or disposal.
    private Dictionary<string, int>? _nameLookup;
    private NameCache? _nameCache;
    private int _coldQueryCount;

    /// <summary>Looks up a decoded name with ordinal equality; -1 when absent or invalid.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int TryGetId(string key)
    {
        var map = Volatile.Read(ref _nameLookup);
        if (map is not null) return map.TryGetValue(key, out int id) ? id : -1;

        var cache = Volatile.Read(ref _nameCache);
        return cache is not null ? FindCached(cache, key) : FindCold(key);
    }

    private int FindCold(string key)
    {
        if (_count == 0) return -1;

        int id = MatchUtf8(key);
        if (id >= 0 && Volatile.Read(ref _coldQueryCount) < LookupBuildThreshold
            && Interlocked.Increment(ref _coldQueryCount) == LookupBuildThreshold)
        {
            if (_count <= SmallKeyTable)
            {
                BuildNameLookup();
            }
            else
            {
                var cache = new NameCache();
                cache.Entries[CacheStart(key)] = new CachedName(key, id);
                Volatile.Write(ref _nameCache, cache);
            }
        }
        return id;
    }

    private int FindCached(NameCache cache, string key)
    {
        var entries = cache.Entries;
        int start = CacheStart(key);
        for (int i = start; i < start + CacheWays; i++)
        {
            var entry = Volatile.Read(ref entries[i]);
            if (entry is null)
            {
                int id = MatchUtf8(key);
                // Cache short misses too, but don't retain an arbitrarily long caller string.
                if (id >= 0 || key.Length <= MaxCachedMissChars)
                {
                    Interlocked.CompareExchange(ref entries[i], new CachedName(key, id), null);
                    return id;
                }

                CountUncachedLookup(cache);
                return id;
            }
            if (entry.Text == key) return entry.Id;
        }

        int fallback = MatchUtf8(key);
        CountUncachedLookup(cache);
        return fallback;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CacheStart(string key)
    {
        // Use a cheap bucket hint for very long names. An ordinal comparison, not the
        // hash, determines a hit; collisions use the remaining ways or UTF-8 lookup.
        int hash = key.Length <= MaxCachedMissChars ? key.GetHashCode() : HashCode.Combine(key.Length, key[0], key[^1]);
        return hash & (CacheSlots - CacheWays);
    }

    private void CountUncachedLookup(NameCache cache)
    {
        // Promote only after enough cold-path work to justify decoding every key.
        int threshold = Math.Max(CacheSlots, _count);
        if (Volatile.Read(ref cache.UncachedLookups) < threshold
            && Interlocked.Increment(ref cache.UncachedLookups) == threshold)
        {
            BuildNameLookup();
            Volatile.Write(ref _nameCache, null);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void BuildNameLookup()
    {
        var map = new Dictionary<string, int>(_count, StringComparer.Ordinal);
        for (int id = 0; id < _count; id++) map[Encoding.UTF8.GetString(GetSpan(id))] = id;
        Volatile.Write(ref _nameLookup, map);
    }

    private int MatchUtf8(string key)
    {
        // One UTF-16 code unit needs at most three UTF-8 bytes. Short names need no sizing pass.
        if (key.Length > StackKeyBytes / 3) return MatchLongUtf8(key);
        Span<byte> utf8 = stackalloc byte[StackKeyBytes];
        return MatchUtf8(key, utf8);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int MatchLongUtf8(string key)
    {
        int length = Encoding.UTF8.GetByteCount(key);
        byte[]? rented = null;
        Span<byte> utf8 = length <= MaxStackKeyBytes ? stackalloc byte[length] : (rented = ArrayPool<byte>.Shared.Rent(length));
        try
        {
            return MatchUtf8(key, utf8);
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private int MatchUtf8(string key, Span<byte> utf8)
    {
        // A lone surrogate must not replacement-encode to an existing U+FFFD key.
        return Utf8.FromUtf16(key, utf8, out _, out int written, replaceInvalidSequences: false) == OperationStatus.Done
            ? TryGetId(utf8[..written]) : -1;
    }
}
