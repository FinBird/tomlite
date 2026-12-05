namespace Tomlite;

/// <summary>A stack-only table view over the parser's direct-child index; no navigation cursors are allocated.</summary>
public readonly ref struct TomlTableReader
{
    internal TomlDocument Document { get; }
    internal int NodeId { get; }
    internal int Depth { get; }

    internal TomlTableReader(TomlDocument document, int nodeId, int depth)
    {
        TomlValidation.CheckDepth(depth);
        var kind = document.GetNode(nodeId).Kind;
        if (kind is not (TomlKind.Table or TomlKind.InlineTable))
            throw ThrowHelper.TypeMismatch(document.GetValuePath(nodeId), TomlKind.Table, kind);
        Document = document;
        NodeId = nodeId;
        Depth = depth;
    }

    public bool Contains(string key) => TryFind(key, out _);

    internal bool TryFind(string key, out int nodeId)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Document.TryFindDirectChild(NodeId, key, out nodeId);
    }

    public T Value<T>(string key, T defaultValue = default!, TomlValueCodec<T>? codec = null)
        => TryFind(key, out int id) ? (codec ?? ScalarCodecCache<T>.Instance).ReadValue(Document, id, Depth + 1) : defaultValue;

    public T? Nullable<T>(string key, T? defaultValue = null, TomlValueCodec<T>? codec = null) where T : struct
        => TryFind(key, out int id) ? (codec ?? ScalarCodecCache<T>.Instance).ReadValue(Document, id, Depth + 1) : defaultValue;

    public bool Boolean(string key, bool defaultValue = default) => Value(key, defaultValue);
    public int Int32(string key, int defaultValue = default) => Value(key, defaultValue);
    public long Int64(string key, long defaultValue = default) => Value(key, defaultValue);
    public float Single(string key, float defaultValue = default) => Value(key, defaultValue);
    public double Double(string key, double defaultValue = default) => Value(key, defaultValue);
    public string String(string key, string defaultValue = "") => Value(key, defaultValue);
    public DateOnly DateOnly(string key, DateOnly defaultValue = default) => Value(key, defaultValue);
    public TimeOnly TimeOnly(string key, TimeOnly defaultValue = default) => Value(key, defaultValue);
    public DateTime DateTime(string key, DateTime defaultValue = default) => Value(key, defaultValue);
    public DateTimeOffset DateTimeOffset(string key, DateTimeOffset defaultValue = default) => Value(key, defaultValue);
    public bool? NullableBoolean(string key, bool? defaultValue = null) => Nullable(key, defaultValue);
    public int? NullableInt32(string key, int? defaultValue = null) => Nullable(key, defaultValue);
    public long? NullableInt64(string key, long? defaultValue = null) => Nullable(key, defaultValue);
    public float? NullableSingle(string key, float? defaultValue = null) => Nullable(key, defaultValue);
    public double? NullableDouble(string key, double? defaultValue = null) => Nullable(key, defaultValue);
    public string? NullableString(string key, string? defaultValue = null) => Value<string?>(key, defaultValue, ScalarString);

    private static TomlValueCodec<string?> ScalarString => NullableStringCache.Codec;
    private static class NullableStringCache
    {
        internal static readonly TomlValueCodec<string?> Codec = new OptionalReferenceCodec<string>(ScalarCodecCache<string>.Instance, NullWritePolicy.Skip);
    }

    public TEnum Enum<TEnum>(string key, TEnum defaultValue = default, TomlEnumCodec<TEnum>? codec = null)
        where TEnum : struct, Enum => Value(key, defaultValue, codec ?? TomlEnumCodec<TEnum>.Default);

    public TEnum? NullableEnum<TEnum>(string key, TEnum? defaultValue = null, TomlEnumCodec<TEnum>? codec = null)
        where TEnum : struct, Enum => Nullable(key, defaultValue, codec ?? TomlEnumCodec<TEnum>.Default);

    public T Table<T>(string key, T defaultValue = default!) where T : ITomlCodable<T>
        => Value(key, defaultValue, CodableCodec<T>.Instance);

    public T Table<T>(string key, TomlCodec<T> codec, T defaultValue = default!)
    {
        ArgumentNullException.ThrowIfNull(codec);
        return Value(key, defaultValue, codec);
    }

    public T? NullableTable<T>(string key, T? defaultValue = null) where T : struct, ITomlCodable<T>
        => Nullable(key, defaultValue, CodableCodec<T>.Instance);
    public T? NullableTable<T>(string key, TomlCodec<T> codec, T? defaultValue = null) where T : struct
        => Nullable(key, defaultValue, codec);

    public T[] Array<T>(string key, TomlValueCodec<T>? elementCodec = null)
        => TryFind(key, out int id) ? ArrayCodec<T>.ReadItems(Document, id, Depth + 1, elementCodec ?? ScalarCodecCache<T>.Instance) : [];

    public List<T> List<T>(string key, TomlValueCodec<T>? elementCodec = null)
        => TryFind(key, out int id) ? ListCodec<T>.ReadItems(Document, id, Depth + 1, elementCodec ?? ScalarCodecCache<T>.Instance) : [];

    public T[] TableArray<T>(string key) where T : ITomlCodable<T> => Array(key, CodableCodec<T>.Instance);
    public T[] TableArray<T>(string key, TomlCodec<T> codec) => Array(key, codec);
    public List<T> TableList<T>(string key) where T : ITomlCodable<T> => List(key, CodableCodec<T>.Instance);
    public List<T> TableList<T>(string key, TomlCodec<T> codec) => List(key, codec);

    internal static void RequireArray(TomlDocument document, int nodeId)
    {
        var kind = document.GetNode(nodeId).Kind;
        if (kind is not (TomlKind.Array or TomlKind.ArrayOfTables))
            throw ThrowHelper.TypeMismatch(document.GetValuePath(nodeId), TomlKind.Array, kind);
    }
}
