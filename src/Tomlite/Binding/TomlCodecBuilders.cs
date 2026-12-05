namespace Tomlite;

/// <summary>Mutable class bindings use ordinary Func/Action accessors, with no ref-lambda ambiguity.</summary>
public sealed class TomlClassCodecBuilder<T> : TomlCodecBuilder<T, TomlClassCodecBuilder<T>> where T : class, new()
{
    internal TomlClassCodecBuilder() : base(static () => new T()) { }

    public TomlClassCodecBuilder<T> Field<TValue>(string key, Func<T, TValue> get, Action<T, TValue> set, TomlValueCodec<TValue>? codec = null)
    {
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        return Add(key, (in T value) => get(value), (ref T value, TValue item) => set(value, item), codec ?? ScalarCodecCache<TValue>.Instance);
    }

    public TomlClassCodecBuilder<T> Nullable<TValue>(string key, Func<T, TValue?> get, Action<T, TValue?> set,
        TomlValueCodec<TValue>? codec = null, NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where TValue : struct
        => Field(key, get, set, new NullableCodec<TValue>(codec ?? ScalarCodecCache<TValue>.Instance, nullWritePolicy));

    public TomlClassCodecBuilder<T> Optional<TValue>(string key, Func<T, TValue?> get, Action<T, TValue?> set,
        TomlValueCodec<TValue>? codec = null, NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where TValue : class
        => Field(key, get, set, new OptionalReferenceCodec<TValue>(codec ?? ScalarCodecCache<TValue>.Instance, nullWritePolicy));

    public TomlClassCodecBuilder<T> Enum<TEnum>(string key, Func<T, TEnum> get, Action<T, TEnum> set,
        TomlEnumCodec<TEnum>? codec = null) where TEnum : struct, Enum
        => Field(key, get, set, codec ?? TomlEnumCodec<TEnum>.Default);

    public TomlClassCodecBuilder<T> NullableEnum<TEnum>(string key, Func<T, TEnum?> get, Action<T, TEnum?> set,
        TomlEnumCodec<TEnum>? codec = null, NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where TEnum : struct, Enum
        => Nullable(key, get, set, codec ?? TomlEnumCodec<TEnum>.Default, nullWritePolicy);

    public TomlClassCodecBuilder<T> Array<TItem>(string key, Func<T, TItem[]> get, Action<T, TItem[]> set, TomlValueCodec<TItem>? elementCodec = null)
        => Field(key, get, set, new ArrayCodec<TItem>(elementCodec ?? ScalarCodecCache<TItem>.Instance));

    public TomlClassCodecBuilder<T> List<TItem>(string key, Func<T, List<TItem>> get, Action<T, List<TItem>> set, TomlValueCodec<TItem>? elementCodec = null)
        => Field(key, get, set, new ListCodec<TItem>(elementCodec ?? ScalarCodecCache<TItem>.Instance));

    public TomlClassCodecBuilder<T> Table<TChild>(string key, Func<T, TChild> get, Action<T, TChild> set) where TChild : ITomlCodable<TChild>
        => Field(key, get, set, CodableCodec<TChild>.Instance);
    public TomlClassCodecBuilder<T> Table<TChild>(string key, Func<T, TChild> get, Action<T, TChild> set, TomlCodec<TChild> codec)
        => Field(key, get, set, codec);

    public TomlClassCodecBuilder<T> OptionalTable<TChild>(string key, Func<T, TChild?> get, Action<T, TChild?> set,
        NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where TChild : class, ITomlCodable<TChild>
        => Optional(key, get, set, CodableCodec<TChild>.Instance, nullWritePolicy);
    public TomlClassCodecBuilder<T> OptionalTable<TChild>(string key, Func<T, TChild?> get, Action<T, TChild?> set,
        TomlCodec<TChild> codec, NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where TChild : class
        => Optional(key, get, set, codec, nullWritePolicy);

    public TomlClassCodecBuilder<T> NullableTable<TChild>(string key, Func<T, TChild?> get, Action<T, TChild?> set,
        NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where TChild : struct, ITomlCodable<TChild>
        => Nullable(key, get, set, CodableCodec<TChild>.Instance, nullWritePolicy);
    public TomlClassCodecBuilder<T> NullableTable<TChild>(string key, Func<T, TChild?> get, Action<T, TChild?> set,
        TomlCodec<TChild> codec, NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where TChild : struct
        => Nullable(key, get, set, codec, nullWritePolicy);

    public TomlClassCodecBuilder<T> TableArray<TItem>(string key, Func<T, TItem[]> get, Action<T, TItem[]> set) where TItem : ITomlCodable<TItem>
        => Array(key, get, set, CodableCodec<TItem>.Instance);
    public TomlClassCodecBuilder<T> TableArray<TItem>(string key, Func<T, TItem[]> get, Action<T, TItem[]> set, TomlCodec<TItem> codec)
        => Array(key, get, set, codec);
    public TomlClassCodecBuilder<T> TableList<TItem>(string key, Func<T, List<TItem>> get, Action<T, List<TItem>> set) where TItem : ITomlCodable<TItem>
        => List(key, get, set, CodableCodec<TItem>.Instance);
    public TomlClassCodecBuilder<T> TableList<TItem>(string key, Func<T, List<TItem>> get, Action<T, List<TItem>> set, TomlCodec<TItem> codec)
        => List(key, get, set, codec);
}

/// <summary>Struct bindings always pass the model by in/ref, including setters on nested nullable structs.</summary>
public sealed class TomlStructCodecBuilder<T> : TomlCodecBuilder<T, TomlStructCodecBuilder<T>> where T : struct
{
    internal TomlStructCodecBuilder() : base(static () => new T()) { }

    public TomlStructCodecBuilder<T> Field<TValue>(string key, TomlGetter<T, TValue> get, TomlSetter<T, TValue> set, TomlValueCodec<TValue>? codec = null)
        => Add(key, get, set, codec ?? ScalarCodecCache<TValue>.Instance);

    public TomlStructCodecBuilder<T> Nullable<TValue>(string key, TomlGetter<T, TValue?> get, TomlSetter<T, TValue?> set,
        TomlValueCodec<TValue>? codec = null, NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where TValue : struct
        => Field(key, get, set, new NullableCodec<TValue>(codec ?? ScalarCodecCache<TValue>.Instance, nullWritePolicy));

    public TomlStructCodecBuilder<T> Optional<TValue>(string key, TomlGetter<T, TValue?> get, TomlSetter<T, TValue?> set,
        TomlValueCodec<TValue>? codec = null, NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where TValue : class
        => Field(key, get, set, new OptionalReferenceCodec<TValue>(codec ?? ScalarCodecCache<TValue>.Instance, nullWritePolicy));

    public TomlStructCodecBuilder<T> Enum<TEnum>(string key, TomlGetter<T, TEnum> get, TomlSetter<T, TEnum> set,
        TomlEnumCodec<TEnum>? codec = null) where TEnum : struct, Enum
        => Field(key, get, set, codec ?? TomlEnumCodec<TEnum>.Default);
    public TomlStructCodecBuilder<T> NullableEnum<TEnum>(string key, TomlGetter<T, TEnum?> get, TomlSetter<T, TEnum?> set,
        TomlEnumCodec<TEnum>? codec = null, NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where TEnum : struct, Enum
        => Nullable(key, get, set, codec ?? TomlEnumCodec<TEnum>.Default, nullWritePolicy);

    public TomlStructCodecBuilder<T> Array<TItem>(string key, TomlGetter<T, TItem[]> get, TomlSetter<T, TItem[]> set, TomlValueCodec<TItem>? elementCodec = null)
        => Field(key, get, set, new ArrayCodec<TItem>(elementCodec ?? ScalarCodecCache<TItem>.Instance));
    public TomlStructCodecBuilder<T> List<TItem>(string key, TomlGetter<T, List<TItem>> get, TomlSetter<T, List<TItem>> set, TomlValueCodec<TItem>? elementCodec = null)
        => Field(key, get, set, new ListCodec<TItem>(elementCodec ?? ScalarCodecCache<TItem>.Instance));

    public TomlStructCodecBuilder<T> Table<TChild>(string key, TomlGetter<T, TChild> get, TomlSetter<T, TChild> set) where TChild : ITomlCodable<TChild>
        => Field(key, get, set, CodableCodec<TChild>.Instance);
    public TomlStructCodecBuilder<T> Table<TChild>(string key, TomlGetter<T, TChild> get, TomlSetter<T, TChild> set, TomlCodec<TChild> codec)
        => Field(key, get, set, codec);

    public TomlStructCodecBuilder<T> OptionalTable<TChild>(string key, TomlGetter<T, TChild?> get, TomlSetter<T, TChild?> set,
        NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where TChild : class, ITomlCodable<TChild>
        => Optional(key, get, set, CodableCodec<TChild>.Instance, nullWritePolicy);
    public TomlStructCodecBuilder<T> OptionalTable<TChild>(string key, TomlGetter<T, TChild?> get, TomlSetter<T, TChild?> set,
        TomlCodec<TChild> codec, NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where TChild : class
        => Optional(key, get, set, codec, nullWritePolicy);

    public TomlStructCodecBuilder<T> NullableTable<TChild>(string key, TomlGetter<T, TChild?> get, TomlSetter<T, TChild?> set,
        NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where TChild : struct, ITomlCodable<TChild>
        => Nullable(key, get, set, CodableCodec<TChild>.Instance, nullWritePolicy);
    public TomlStructCodecBuilder<T> NullableTable<TChild>(string key, TomlGetter<T, TChild?> get, TomlSetter<T, TChild?> set,
        TomlCodec<TChild> codec, NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where TChild : struct
        => Nullable(key, get, set, codec, nullWritePolicy);

    public TomlStructCodecBuilder<T> TableArray<TItem>(string key, TomlGetter<T, TItem[]> get, TomlSetter<T, TItem[]> set) where TItem : ITomlCodable<TItem>
        => Array(key, get, set, CodableCodec<TItem>.Instance);
    public TomlStructCodecBuilder<T> TableArray<TItem>(string key, TomlGetter<T, TItem[]> get, TomlSetter<T, TItem[]> set, TomlCodec<TItem> codec)
        => Array(key, get, set, codec);
    public TomlStructCodecBuilder<T> TableList<TItem>(string key, TomlGetter<T, List<TItem>> get, TomlSetter<T, List<TItem>> set) where TItem : ITomlCodable<TItem>
        => List(key, get, set, CodableCodec<TItem>.Instance);
    public TomlStructCodecBuilder<T> TableList<TItem>(string key, TomlGetter<T, List<TItem>> get, TomlSetter<T, List<TItem>> set, TomlCodec<TItem> codec)
        => List(key, get, set, codec);
}
