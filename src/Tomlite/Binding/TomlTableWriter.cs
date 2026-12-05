using System.Buffers;
using System.Runtime.InteropServices;

namespace Tomlite;

/// <summary>A stack-only writer sharing its parent's single atomic edit transaction.</summary>
public ref struct TomlTableWriter
{
    internal TomlWriteTable Scope { get; }
    internal int Depth { get; }
    internal TomlTableWriter(TomlWriteTable scope, int depth)
    {
        TomlValidation.CheckDepth(depth);
        Scope = scope;
        Depth = depth;
    }

    public TomlTableWriter Table(string key) => new(Scope.Table(key), CheckedChildDepth());

    private int CheckedChildDepth()
    {
        TomlValidation.CheckDepth(Depth + 1);
        return Depth + 1;
    }

    internal void SetEncoded(string key, byte[] encoded)
    {
        ArgumentNullException.ThrowIfNull(key);
        Scope.Set(new(key, TomlWriteKind.Scalar, encoded));
    }

    /// <summary>Removes a value or entire table subtree. Surrounding and trailing comments are retained.</summary>
    public void Remove(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        Scope.Set(new(key, TomlWriteKind.Remove));
    }

    public void Value<T>(string key, in T value, TomlValueCodec<T>? codec = null)
        => (codec ?? ScalarCodecCache<T>.Instance).WriteValue(ref this, key, in value);

    public void Nullable<T>(string key, T? value, TomlValueCodec<T>? codec = null, NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where T : struct
    {
        if (value.HasValue) { var item = value.Value; Value(key, in item, codec); }
        else if (nullWritePolicy == NullWritePolicy.Remove) Remove(key);
    }

    public void Optional<T>(string key, T? value, TomlValueCodec<T>? codec = null, NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where T : class
    {
        if (value is not null) Value(key, in value, codec);
        else if (nullWritePolicy == NullWritePolicy.Remove) Remove(key);
    }

    public void Enum<TEnum>(string key, TEnum value, TomlEnumCodec<TEnum>? codec = null) where TEnum : struct, Enum
        => Value(key, in value, codec ?? TomlEnumCodec<TEnum>.Default);

    public void Table<T>(string key, in T value) where T : ITomlCodable<T>
        => CodableCodec<T>.Instance.WriteValue(ref this, key, in value);
    public void Table<T>(string key, in T value, TomlCodec<T> codec)
    {
        ArgumentNullException.ThrowIfNull(codec);
        codec.WriteValue(ref this, key, in value);
    }

    public void Array<T>(string key, scoped ReadOnlySpan<T> values, TomlValueCodec<T>? elementCodec = null)
        => SetArrayCore(key, values, elementCodec ?? ScalarCodecCache<T>.Instance);
    public void List<T>(string key, List<T> values, TomlValueCodec<T>? elementCodec = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        SetArrayCore(key, CollectionsMarshal.AsSpan(values), elementCodec ?? ScalarCodecCache<T>.Instance);
    }
    public void TableArray<T>(string key, scoped ReadOnlySpan<T> values) where T : ITomlCodable<T>
        => SetArrayCore(key, values, CodableCodec<T>.Instance);
    public void TableArray<T>(string key, scoped ReadOnlySpan<T> values, TomlCodec<T> codec)
        => SetArrayCore(key, values, codec);
    public void TableList<T>(string key, List<T> values) where T : ITomlCodable<T>
    {
        ArgumentNullException.ThrowIfNull(values);
        SetArrayCore(key, CollectionsMarshal.AsSpan(values), CodableCodec<T>.Instance);
    }
    public void TableList<T>(string key, List<T> values, TomlCodec<T> codec)
    {
        ArgumentNullException.ThrowIfNull(values);
        SetArrayCore(key, CollectionsMarshal.AsSpan(values), codec);
    }

    internal void SetArrayCore<T>(string key, scoped ReadOnlySpan<T> values, TomlValueCodec<T> element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (element.IsTable)
        {
            int depth = CheckedChildDepth();
            var tables = Scope.ReplaceTableArray(key, values.Length);
            for (int i = 0; i < values.Length; i++)
            {
                var writer = new TomlTableWriter(tables[i], depth);
                element.WriteTable(ref writer, in values[i]);
            }
            return;
        }
        var buffer = new ArrayBufferWriter<byte>();
        buffer.Write("["u8);
        for (int i = 0; i < values.Length; i++)
        {
            if (i > 0) buffer.Write(", "u8);
            buffer.Write(element.Encode(in values[i]));
        }
        buffer.Write("]"u8);
        SetEncoded(key, buffer.WrittenSpan.ToArray());
    }
}
