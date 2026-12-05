namespace Tomlite;

public static class TomlCodec
{
    public static TomlClassCodecBuilder<T> ForClass<T>() where T : class, new() => new();
    public static TomlStructCodecBuilder<T> ForStruct<T>() where T : struct => new();

    /// <summary>Creates a codec for constructors, records, init/required members, or external types.</summary>
    public static TomlCodec<T> Create<T>(TomlRead<T> read, TomlValidate<T> validate, TomlWrite<T> write)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(validate);
        ArgumentNullException.ThrowIfNull(write);
        return new(read, validate, write);
    }
}

/// <summary>An immutable, reusable table schema. Cache it once, normally in a static property.</summary>
public sealed class TomlCodec<T> : TomlValueCodec<T>
{
    private readonly Func<T>? _factory;
    private readonly FieldBinding<T>[]? _fields;
    private readonly TomlRead<T>? _read;
    private readonly TomlValidate<T>? _validate;
    private readonly TomlWrite<T>? _write;

    internal TomlCodec(Func<T> factory, FieldBinding<T>[] fields) { _factory = factory; _fields = fields; }
    internal TomlCodec(TomlRead<T> read, TomlValidate<T> validate, TomlWrite<T> write)
    { _read = read; _validate = validate; _write = write; }

    public T Read(in TomlTableReader reader)
    {
        if (_read is not null) return _read(in reader);
        T value = _factory!();
        foreach (var field in _fields!) field.Read(in reader, ref value);
        return value;
    }

    public void Validate(in T value) => ValidateValue(in value, TomlValidation.Depth);

    public void Write(ref TomlTableWriter writer, in T value)
    {
        if (_write is not null) _write(ref writer, in value);
        else foreach (var field in _fields!) field.Write(ref writer, in value);
    }

    internal override bool IsTable => true;
    internal override void WriteTable(ref TomlTableWriter writer, in T value) => Write(ref writer, in value);
    internal override T ReadValue(TomlDocument document, int nodeId, int depth)
    {
        var reader = new TomlTableReader(document, nodeId, depth);
        return Read(in reader);
    }
    internal override void ValidateValue(in T value, int depth)
    {
        using var guard = TomlValidation.Enter(depth);
        if (value is null) throw new TomlException("A non-null TOML table is required.");
        if (_validate is not null) _validate(in value);
        else foreach (var field in _fields!) field.Validate(in value, depth);
    }
    internal override void WriteValue(ref TomlTableWriter writer, string key, in T value)
    {
        var child = writer.Table(key);
        Write(ref child, in value);
    }
}

internal abstract class FieldBinding<T>(string key)
{
    internal string Key { get; } = key;
    internal abstract void Read(in TomlTableReader reader, ref T target);
    internal abstract void Validate(in T value, int depth);
    internal abstract void Write(ref TomlTableWriter writer, in T value);
}

internal sealed class FieldBinding<T, TValue>(string key, TomlGetter<T, TValue> getter,
    TomlSetter<T, TValue> setter, TomlValueCodec<TValue> codec) : FieldBinding<T>(key)
{
    internal override void Read(in TomlTableReader reader, ref T target)
    {
        // Not calling the setter is important: constructors and property initializers own defaults.
        if (reader.TryFind(Key, out int id)) setter(ref target, codec.ReadValue(reader.Document, id, reader.Depth + 1));
    }
    internal override void Validate(in T value, int depth)
    {
        var item = getter(in value);
        codec.ValidateValue(in item, depth + 1);
    }
    internal override void Write(ref TomlTableWriter writer, in T value)
    {
        var item = getter(in value);
        codec.WriteValue(ref writer, Key, in item);
    }
}

public abstract class TomlCodecBuilder<T, TBuilder> where TBuilder : TomlCodecBuilder<T, TBuilder>
{
    private readonly List<FieldBinding<T>> _fields = [];
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private readonly Func<T> _factory;
    private protected TomlCodecBuilder(Func<T> factory) => _factory = factory;

    private protected TBuilder Add<TValue>(string key, TomlGetter<T, TValue> get,
        TomlSetter<T, TValue> set, TomlValueCodec<TValue> codec)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(codec);
        if (!_keys.Add(key)) throw new ArgumentException($"Duplicate TOML binding key '{key}'.", nameof(key));
        _fields.Add(new FieldBinding<T, TValue>(key, get, set, codec));
        return (TBuilder)this;
    }

    public TomlCodec<T> Build() => new(_factory, _fields.ToArray());
}
