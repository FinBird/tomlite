using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tomlite;

/// <summary>A strongly typed value adapter. Obtain scalar adapters through the builder defaults.</summary>
public abstract class TomlValueCodec<T>
{
    private protected TomlValueCodec() { }
    internal virtual bool IsTable => false;
    internal abstract T ReadValue(TomlDocument document, int nodeId, int depth);
    internal abstract void ValidateValue(in T value, int depth);
    internal abstract void WriteValue(ref TomlTableWriter writer, string key, in T value);
    internal virtual byte[] Encode(in T value) => throw new TomlException("A table is not a scalar value.");
    internal virtual void WriteTable(ref TomlTableWriter writer, in T value) => throw new TomlException("A scalar is not a table.");
}

internal sealed class ScalarCodec<T> : TomlValueCodec<T>
{
    internal override T ReadValue(TomlDocument document, int nodeId, int depth)
        => TomlNodeReader.Get<T>(document, nodeId, LazyPathText.FromValue(document, nodeId));

    internal override void ValidateValue(in T value, int depth)
    {
        if (value is null) throw new TomlException("A non-null TOML scalar is required.");
    }

    internal override void WriteValue(ref TomlTableWriter writer, string key, in T value)
        => writer.SetEncoded(key, Encode(in value));

    internal override byte[] Encode(in T value) => TomlValueEncoder.EncodeValue(TomlScalarValue.From(in value));
}

// The whitelist is resolved once per closed generic type; no reflection, boxed values,
// dynamic generic construction, or per-operation delegates are involved.
internal static class ScalarCodecCache<T>
{
    internal static readonly TomlValueCodec<T> Instance = Create();

    private static TomlValueCodec<T> Create()
    {
        if (typeof(T) == typeof(bool) || typeof(T) == typeof(int) || typeof(T) == typeof(long)
            || typeof(T) == typeof(float) || typeof(T) == typeof(double) || typeof(T) == typeof(string)
            || typeof(T) == typeof(DateOnly) || typeof(T) == typeof(TimeOnly)
            || typeof(T) == typeof(DateTime) || typeof(T) == typeof(DateTimeOffset)
            || typeof(T) == typeof(TomlLocalDate) || typeof(T) == typeof(TomlLocalTime)
            || typeof(T) == typeof(TomlLocalDateTime) || typeof(T) == typeof(TomlOffsetDateTime))
            return new ScalarCodec<T>();
        throw new TomlException($"Declare an explicit enum or table codec for '{typeof(T)}', or use Array/List/Nullable.");
    }
}

internal static class TomlScalarValue
{
    internal static TomlValue From<T>(in T value)
    {
        if (typeof(T) == typeof(string)) return TomlValue.From(As<T, string>(in value));
        if (typeof(T) == typeof(bool)) return TomlValue.From(As<T, bool>(in value));
        if (typeof(T) == typeof(int)) return TomlValue.From(As<T, int>(in value));
        if (typeof(T) == typeof(long)) return TomlValue.From(As<T, long>(in value));
        if (typeof(T) == typeof(float)) return TomlValue.From((double)As<T, float>(in value));
        if (typeof(T) == typeof(double)) return TomlValue.From(As<T, double>(in value));
        if (typeof(T) == typeof(TomlLocalDate)) return TomlValue.From(As<T, TomlLocalDate>(in value));
        if (typeof(T) == typeof(TomlLocalTime)) return TomlValue.From(As<T, TomlLocalTime>(in value));
        if (typeof(T) == typeof(TomlLocalDateTime)) return TomlValue.From(As<T, TomlLocalDateTime>(in value));
        if (typeof(T) == typeof(TomlOffsetDateTime)) return TomlValue.From(As<T, TomlOffsetDateTime>(in value));
        if (typeof(T) == typeof(DateOnly))
        {
            var d = As<T, DateOnly>(in value);
            return TomlValue.From(new TomlLocalDate(d.Year, d.Month, d.Day));
        }
        if (typeof(T) == typeof(TimeOnly))
        {
            var t = As<T, TimeOnly>(in value);
            return TomlValue.From(new TomlLocalTime(t.Hour, t.Minute, t.Second, (int)(t.Ticks % TimeSpan.TicksPerSecond * 100)));
        }
        if (typeof(T) == typeof(DateTime)) return TomlValue.From(TomliteDateTimeConversions.FromDateTime(As<T, DateTime>(in value)));
        if (typeof(T) == typeof(DateTimeOffset)) return TomlValue.From(TomliteDateTimeConversions.FromDateTimeOffset(As<T, DateTimeOffset>(in value)));
        throw new TomlException($"'{typeof(T)}' is not a supported TOML scalar.");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TTo As<TFrom, TTo>(in TFrom value) => Unsafe.As<TFrom, TTo>(ref Unsafe.AsRef(in value));
}

internal sealed class NullableCodec<T>(TomlValueCodec<T> inner, NullWritePolicy policy) : TomlValueCodec<T?> where T : struct
{
    internal override T? ReadValue(TomlDocument document, int nodeId, int depth) => inner.ReadValue(document, nodeId, depth);
    internal override void ValidateValue(in T? value, int depth)
    {
        if (value.HasValue) { var item = value.Value; inner.ValidateValue(in item, depth); }
    }
    internal override void WriteValue(ref TomlTableWriter writer, string key, in T? value)
    {
        if (value.HasValue) { var item = value.Value; inner.WriteValue(ref writer, key, in item); }
        else if (policy == NullWritePolicy.Remove) writer.Remove(key);
    }
}

internal sealed class OptionalReferenceCodec<T>(TomlValueCodec<T> inner, NullWritePolicy policy) : TomlValueCodec<T?> where T : class
{
    internal override T? ReadValue(TomlDocument document, int nodeId, int depth) => inner.ReadValue(document, nodeId, depth);
    internal override void ValidateValue(in T? value, int depth)
    {
        if (value is not null) inner.ValidateValue(in value, depth);
    }
    internal override void WriteValue(ref TomlTableWriter writer, string key, in T? value)
    {
        if (value is not null) inner.WriteValue(ref writer, key, in value);
        else if (policy == NullWritePolicy.Remove) writer.Remove(key);
    }
}

internal sealed class ArrayCodec<T>(TomlValueCodec<T> element) : TomlValueCodec<T[]>
{
    internal override T[] ReadValue(TomlDocument document, int nodeId, int depth) => ReadItems(document, nodeId, depth, element);
    internal static T[] ReadItems(TomlDocument document, int nodeId, int depth, TomlValueCodec<T> element)
    {
        TomlTableReader.RequireArray(document, nodeId);
        int count = document.GetArrayElementCount(nodeId);
        var items = new T[count];
        for (int i = 0; i < count; i++) items[i] = element.ReadValue(document, document.GetArrayElementNode(nodeId, i), depth);
        return items;
    }
    internal override void ValidateValue(in T[] value, int depth)
    {
        if (value is null) throw new TomlException("A non-null TOML array is required.");
        foreach (ref readonly var item in value.AsSpan()) element.ValidateValue(in item, depth);
    }
    internal override void WriteValue(ref TomlTableWriter writer, string key, in T[] value)
        => writer.SetArrayCore(key, value.AsSpan(), element);
}

internal sealed class ListCodec<T>(TomlValueCodec<T> element) : TomlValueCodec<List<T>>
{
    internal override List<T> ReadValue(TomlDocument document, int nodeId, int depth) => ReadItems(document, nodeId, depth, element);
    internal static List<T> ReadItems(TomlDocument document, int nodeId, int depth, TomlValueCodec<T> element)
    {
        TomlTableReader.RequireArray(document, nodeId);
        int count = document.GetArrayElementCount(nodeId);
        var items = new List<T>(count);
        for (int i = 0; i < count; i++) items.Add(element.ReadValue(document, document.GetArrayElementNode(nodeId, i), depth));
        return items;
    }
    internal override void ValidateValue(in List<T> value, int depth)
    {
        if (value is null) throw new TomlException("A non-null TOML list is required.");
        foreach (ref readonly var item in CollectionsMarshal.AsSpan(value)) element.ValidateValue(in item, depth);
    }
    internal override void WriteValue(ref TomlTableWriter writer, string key, in List<T> value)
        => writer.SetArrayCore(key, CollectionsMarshal.AsSpan(value), element);
}

internal sealed class CodableCodec<T> : TomlValueCodec<T> where T : ITomlCodable<T>
{
    internal static readonly CodableCodec<T> Instance = new();
    internal override bool IsTable => true;
    internal override void WriteTable(ref TomlTableWriter writer, in T value) => T.Write(ref writer, in value);
    internal override T ReadValue(TomlDocument document, int nodeId, int depth)
    {
        var reader = new TomlTableReader(document, nodeId, depth);
        return T.Read(in reader);
    }
    internal override void ValidateValue(in T value, int depth) => TomlValidation.ValidateCodable(in value, depth);
    internal override void WriteValue(ref TomlTableWriter writer, string key, in T value)
    {
        var child = writer.Table(key);
        T.Write(ref child, in value);
    }
}
