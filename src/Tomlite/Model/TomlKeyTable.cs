using System.Text;

namespace Tomlite;

/// <summary>
/// Interning table for key names. Keys are stored as decoded UTF-8 byte sequences
/// (the actual key value, quotes removed), compared with ordinal byte equality —
/// TOML keys are case-sensitive and never Unicode-normalized.
/// </summary>
internal sealed partial class TomlKeyTable
{
    private readonly List<byte[]> _keys = new();
    private readonly Dictionary<byte[], int> _lookup = new(ByteArrayOrdinalComparer.Instance);
    private readonly Dictionary<byte[], int>.AlternateLookup<ReadOnlySpan<byte>> _altLookup;

    // Lazily filled string forms of _keys (parallel array; null = not yet decoded).
    // The key table is built once per parse and replaced wholesale on edit, so the
    // cache never observes a mutation of an existing entry.
    private string?[]? _stringCache;

    public TomlKeyTable()
    {
        _altLookup = _lookup.GetAlternateLookup<ReadOnlySpan<byte>>();
    }

    public int Intern(ReadOnlySpan<byte> key)
    {
        if (_altLookup.TryGetValue(key, out var existing))
        {
            return existing;
        }
        var copy = key.ToArray();
        int id = _keys.Count;
        _keys.Add(copy);
        _lookup[copy] = id;
        return id;
    }

    public ReadOnlySpan<byte> GetSpan(int nameId)
    {
        var bytes = _keys[nameId];
        return bytes.AsSpan();
    }

    /// <summary>
    /// Decoded (cached) string form of an interned key. Enumerators use this instead of
    /// calling Encoding.UTF8.GetString per visited child: the first visit of a name
    /// decodes once, every later visit reuses the instance.
    /// </summary>
    public string GetName(int nameId)
    {
        var cache = _stringCache;
        if (cache is null || (uint)nameId >= (uint)cache.Length)
        {
            lock (_keys)
            {
                cache = _stringCache;
                if (cache is null || (uint)nameId >= (uint)cache.Length)
                {
                    int targetLen = Math.Max(_keys.Count, nameId + 1);
                    var newCache = new string?[targetLen];
                    if (cache is not null) Array.Copy(cache, newCache, cache.Length);
                    _stringCache = cache = newCache;
                }
            }
        }
        var cached = Volatile.Read(ref cache[nameId]);
        if (cached is null)
        {
            cached = Encoding.UTF8.GetString(_keys[nameId]);
            Volatile.Write(ref cache[nameId], cached); // benign race: equivalent instances
        }
        return cached;
    }

    /// <summary>
    /// Looks up an interned id by decoded UTF-8 key bytes (ordinal comparison); -1 when absent.
    /// Allocation-free: mirrors the intern path via the dictionary's span alternate lookup.
    /// </summary>
    public int TryGetId(ReadOnlySpan<byte> key)
        => _altLookup.TryGetValue(key, out int id) ? id : -1;

    public int Count => _keys.Count;
}

internal sealed class ByteArrayOrdinalComparer : IEqualityComparer<byte[]>, IAlternateEqualityComparer<ReadOnlySpan<byte>, byte[]>
{
    public static readonly ByteArrayOrdinalComparer Instance = new();

    public bool Equals(byte[]? x, byte[]? y)
    {
        if (ReferenceEquals(x, y)) return true;
        if (x is null || y is null) return false;
        return x.AsSpan().SequenceEqual(y.AsSpan());
    }

    public int GetHashCode(byte[] obj)
    {
        return GetHashCode(obj.AsSpan());
    }

    public bool Equals(ReadOnlySpan<byte> alternate, byte[] other)
    {
        return alternate.SequenceEqual(other);
    }

    public int GetHashCode(ReadOnlySpan<byte> alternate)
    {
        // FNV-1a over bytes — deterministic, allocation-free, AOT-safe.
        unchecked
        {
            uint hash = 2166136261;
            foreach (var b in alternate)
            {
                hash ^= b;
                hash *= 16777619;
            }
            return (int)hash;
        }
    }

    public byte[] Create(ReadOnlySpan<byte> alternate) => alternate.ToArray();
}
