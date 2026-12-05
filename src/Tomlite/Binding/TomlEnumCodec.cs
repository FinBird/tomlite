using System.Collections.Frozen;

namespace Tomlite;

public static class TomlEnumCodec
{
    /// <summary>Creates a metadata-free map. Aliased values write using their first declared name.</summary>
    public static TomlEnumCodec<TEnum> Create<TEnum>(params ReadOnlySpan<(TEnum Value, string Name)> names)
        where TEnum : struct, Enum => new(names);
}

/// <summary>Cached ordinal enum names with an ordinal-ignore-case read fallback; never parses numbers.</summary>
public sealed class TomlEnumCodec<TEnum> : TomlValueCodec<TEnum> where TEnum : struct, Enum
{
    private readonly FrozenDictionary<string, TEnum> _exact;
    private readonly FrozenDictionary<string, TEnum> _ignoreCase;
    private readonly FrozenDictionary<TEnum, string> _names;

    public static TomlEnumCodec<TEnum> Default => DefaultCache.Instance;
    private static class DefaultCache
    {
        internal static readonly TomlEnumCodec<TEnum> Instance = new();
    }

    /// <summary>Uses the runtime's AOT-compatible generic enum-name APIs once, never reflection APIs.</summary>
    public TomlEnumCodec() : this(DefaultNames()) { }

    public TomlEnumCodec(params ReadOnlySpan<(TEnum Value, string Name)> names)
    {
        var exact = new Dictionary<string, TEnum>(StringComparer.Ordinal);
        var fallback = new Dictionary<string, TEnum>(StringComparer.OrdinalIgnoreCase);
        var write = new Dictionary<TEnum, string>();
        foreach (var (value, name) in names)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            if (IsNumber(name)) throw new ArgumentException("Numeric enum names are not allowed.", nameof(names));
            exact.Add(name, value);
            fallback.TryAdd(name, value);
            write.TryAdd(value, name);
        }
        _exact = exact.ToFrozenDictionary(StringComparer.Ordinal);
        _ignoreCase = fallback.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        _names = write.ToFrozenDictionary();
    }

    public TEnum Parse(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!IsNumber(name) && (_exact.TryGetValue(name, out var value) || _ignoreCase.TryGetValue(name, out value)))
            return value;
        throw new TomlException($"Unknown TOML enum name '{name}' for '{typeof(TEnum)}'.");
    }

    public string Format(TEnum value)
        => _names.TryGetValue(value, out var name) ? name
            : throw new TomlException($"An unmapped enum value cannot be written for '{typeof(TEnum)}'.");

    private static bool IsNumber(string text)
    {
        var span = text.AsSpan().Trim();
        if (!span.IsEmpty && span[0] is '+' or '-') span = span[1..];
        return !span.IsEmpty && span.IndexOfAnyExceptInRange('0', '9') < 0;
    }

    private static (TEnum Value, string Name)[] DefaultNames()
    {
        var values = Enum.GetValues<TEnum>();
        var names = Enum.GetNames<TEnum>();
        var map = new (TEnum, string)[values.Length];
        for (int i = 0; i < map.Length; i++) map[i] = (values[i], names[i]);
        return map;
    }

    internal override TEnum ReadValue(TomlDocument document, int nodeId, int depth)
        => Parse(TomlNodeReader.Get<string>(document, nodeId, LazyPathText.FromValue(document, nodeId)));
    internal override void ValidateValue(in TEnum value, int depth) => _ = Format(value);
    internal override void WriteValue(ref TomlTableWriter writer, string key, in TEnum value)
        => writer.SetEncoded(key, Encode(in value));
    internal override byte[] Encode(in TEnum value) => TomlValueEncoder.EncodeValue(TomlValue.From(Format(value)));
}
