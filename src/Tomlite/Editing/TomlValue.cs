using System.Runtime.CompilerServices;
namespace Tomlite;

/// <summary>
/// A materialized TOML value used as input to edits (<c>Set</c>/<c>Upsert</c>/<c>Add</c>)
/// and to the canonical emitter. This is the write-side value model;
/// the read side (TomlNode) keeps raw source bytes.
/// </summary>
internal sealed class TomlValue
{
    public TomlKind Kind { get; }

    public string? StringValue { get; }
    public long IntegerValue { get; }
    public double FloatValue { get; }
    public bool BooleanValue { get; }
    public TomlOffsetDateTime OffsetDateTimeValue { get; }
    public TomlLocalDateTime LocalDateTimeValue { get; }
    public TomlLocalDate LocalDateValue { get; }
    public TomlLocalTime LocalTimeValue { get; }
    public IReadOnlyList<TomlValue>? ArrayItems { get; }
    public IReadOnlyDictionary<string, TomlValue>? InlineTableItems { get; }

    private TomlValue(
        TomlKind kind,
        string? stringValue = null,
        long integerValue = 0,
        double floatValue = 0,
        bool booleanValue = false,
        TomlOffsetDateTime offsetDateTime = default,
        TomlLocalDateTime localDateTime = default,
        TomlLocalDate localDate = default,
        TomlLocalTime localTime = default,
        IReadOnlyList<TomlValue>? arrayItems = null,
        IReadOnlyDictionary<string, TomlValue>? inlineTableItems = null)
    {
        Kind = kind;
        StringValue = stringValue;
        IntegerValue = integerValue;
        FloatValue = floatValue;
        BooleanValue = booleanValue;
        OffsetDateTimeValue = offsetDateTime;
        LocalDateTimeValue = localDateTime;
        LocalDateValue = localDate;
        LocalTimeValue = localTime;
        ArrayItems = arrayItems;
        InlineTableItems = inlineTableItems;
    }

    public static TomlValue From(string value) => new(TomlKind.String, stringValue: value);
    public static TomlValue From(long value) => new(TomlKind.Integer, integerValue: value);
    public static TomlValue From(int value) => new(TomlKind.Integer, integerValue: value);
    public static TomlValue From(double value) => new(TomlKind.Float, floatValue: value);
    public static TomlValue From(bool value) => new(TomlKind.Boolean, booleanValue: value);
    public static TomlValue From(TomlOffsetDateTime value) => new(TomlKind.OffsetDateTime, offsetDateTime: value);
    public static TomlValue From(TomlLocalDateTime value) => new(TomlKind.LocalDateTime, localDateTime: value);
    public static TomlValue From(TomlLocalDate value) => new(TomlKind.LocalDate, localDate: value);
    public static TomlValue From(TomlLocalTime value) => new(TomlKind.LocalTime, localTime: value);

    public static implicit operator TomlValue(TomlOffsetDateTime value) => From(value);
    public static implicit operator TomlValue(TomlLocalDateTime value) => From(value);
    public static implicit operator TomlValue(TomlLocalDate value) => From(value);
    public static implicit operator TomlValue(TomlLocalTime value) => From(value);

    /// <summary>Encodes a scalar array from BCL values (each element converted via implicit conversion).</summary>
    public static TomlValue FromArray<T>(ReadOnlySpan<T> items)
    {
        // TomlValue elements pass through directly (nested arrays / inline tables);
        // any other element type converts through the scalar path.
        if (typeof(T) == typeof(TomlValue))
        {
            var passthrough = new TomlValue[items.Length];
            for (int i = 0; i < items.Length; i++)
            {
                passthrough[i] = Unsafe.As<T, TomlValue>(ref Unsafe.AsRef(in items[i]));
            }
            return new TomlValue(TomlKind.Array, arrayItems: passthrough);
        }

        var converted = new TomlValue[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            converted[i] = FromScalar(items[i]);
        }
        return new TomlValue(TomlKind.Array, arrayItems: converted);
    }

    /// <summary>Converts one scalar to its TomlValue representation (used by array/element conversion paths).
    /// <c>float</c> widens exactly to <c>double</c> so every write entry point accepts it with
    /// double semantics; <c>decimal</c>/<c>Half</c> are deliberately rejected (precision semantics
    /// would silently change — convert to double explicitly instead).</summary>
    internal static TomlValue FromScalar<T>(T value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        return value switch
        {
            string s => From(s),
            long l => From(l),
            int i => From(i),
            double d => From(d),
            float f => From(f), // exact widening; keeps Set<T>/SetArray<T> consistent with the indexer
            bool b => From(b),
            TomlOffsetDateTime odt => From(odt),
            TomlLocalDateTime ldt => From(ldt),
            TomlLocalDate ld => From(ld),
            TomlLocalTime lt => From(lt),
            DateTimeOffset dto => From(TomliteDateTimeConversions.FromDateTimeOffset(dto)),
            DateTime dt => From(TomliteDateTimeConversions.FromDateTime(dt)),
            DateOnly dOnly => From(new TomlLocalDate(dOnly.Year, dOnly.Month, dOnly.Day)),
            TimeOnly tOnly => From(new TomlLocalTime(tOnly.Hour, tOnly.Minute, tOnly.Second,
                (int)((long)tOnly.Ticks % 10_000_000 * 100))),
            _ => throw new TomlUnsupportedEditException(
                $"Type '{typeof(T)}' cannot be encoded as a TOML value. Supported: string, int, long, double, bool, date/time types."),
        };
    }

    public static TomlValue FromArray(IReadOnlyList<TomlValue> items) => new(TomlKind.Array, arrayItems: items);

    public static TomlValue FromInlineTable(IReadOnlyDictionary<string, TomlValue> items)
        => new(TomlKind.InlineTable, inlineTableItems: items);

    /// <summary>
    /// Builds a write-side value from a caller-supplied object graph (the
    /// <see cref="Tomlite.TomlNode.SetInlineTable"/> input). Dispatch is a static type
    /// switch — no reflection, no dynamic code — mirroring the read side's
    /// <c>TomlParsableCache</c> style. Supported types: string, int, long, double, bool,
    /// the TOML date-time structs, DateOnly/TimeOnly/DateTime/DateTimeOffset,
    /// <see cref="IReadOnlyList{T}"/> of <see cref="object"/> (array) and
    /// <see cref="IReadOnlyDictionary{TKey, TValue}"/> with string keys (inline table),
    /// both recursively.
    /// </summary>
    /// <exception cref="TomlUnsupportedEditException">A value type is not representable in TOML (null included).</exception>
    internal static TomlValue FromObjectValue(object? value)
    {
        switch (value)
        {
            case null:
                throw new TomlUnsupportedEditException(
                    "TOML has no null value; remove the key instead of writing null.");
            case string s:
                return From(s);
            case int i:
                return From(i);
            case long l:
                return From(l);
            case double d:
                return From(d);
            case float f:
                return From(f); // exact widening to double
            case bool b:
                return From(b);
            case byte or sbyte or short or ushort or uint:
                // Small integral types widen exactly to Int64 — same semantics as
                // TomlValue.FromScalar's integer handling.
                return From(Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture));
            case ulong ul:
                if (ul > long.MaxValue)
                {
                    throw new TomlUnsupportedEditException(
                        "A ulong value exceeds the TOML Int64 range; store it as a string token instead.");
                }
                return From((long)ul);
            case TomlOffsetDateTime odt:
                return From(odt);
            case TomlLocalDateTime ldt:
                return From(ldt);
            case TomlLocalDate ld:
                return From(ld);
            case TomlLocalTime lt:
                return From(lt);
            case DateTimeOffset dto:
                return From(TomliteDateTimeConversions.FromDateTimeOffset(dto));
            case DateTime dt:
                return From(TomliteDateTimeConversions.FromDateTime(dt));
            case DateOnly dOnly:
                return From(new TomlLocalDate(dOnly.Year, dOnly.Month, dOnly.Day));
            case TimeOnly tOnly:
                return From(new TomlLocalTime(tOnly.Hour, tOnly.Minute, tOnly.Second,
                    (int)((long)tOnly.Ticks % 10_000_000 * 100)));
            case IReadOnlyDictionary<string, object?> dict:
                {
                    var items = new Dictionary<string, TomlValue>(dict.Count);
                    foreach (var (key, item) in dict)
                    {
                        items[key] = FromObjectValue(item);
                    }
                    return FromInlineTable(items);
                }
            case IReadOnlyList<object?> list:
                {
                    var items = new TomlValue[list.Count];
                    for (int i = 0; i < list.Count; i++)
                    {
                        items[i] = FromObjectValue(list[i]);
                    }
                    return new TomlValue(TomlKind.Array, arrayItems: items);
                }
            default:
                throw new TomlUnsupportedEditException(
                    $"Type '{value.GetType()}' cannot be encoded as a TOML value. Supported: string, int, long, " +
                    "double, bool, date/time types, IReadOnlyList<object?>, IReadOnlyDictionary<string, object?>.");
        }
    }

    public static implicit operator TomlValue(string value) => From(value);
    public static implicit operator TomlValue(long value) => From(value);
    public static implicit operator TomlValue(int value) => From(value);
    public static implicit operator TomlValue(double value) => From(value);
    public static implicit operator TomlValue(bool value) => From(value);
}

/// <summary>
/// Conversions between TOML date/time structs and BCL date/time types.
/// Precision notes: <see cref="TomlLocalTime"/> keeps nanoseconds, BCL keeps ticks (100ns);
/// converting truncates (never rounds) to whole ticks.
/// </summary>
internal static class TomliteDateTimeConversions
{
    public static DateOnly ToDateOnly(this TomlLocalDate value) => new(value.Year, value.Month, value.Day);

    public static TimeOnly ToTimeOnly(this TomlLocalTime value) => new(TimeOfDayTicks(value));

    public static DateTime ToDateTime(this TomlLocalDateTime value)
    {
        var d = value.Date;
        return new DateTime(d.Year, d.Month, d.Day).AddTicks(TimeOfDayTicks(value.Time));
    }

    private static long TimeOfDayTicks(TomlLocalTime value)
    {
        if (value.Second == 60)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "BCL date and time types cannot represent a TOML leap second.");
        }
        return ((long)value.Hour * 3600 + value.Minute * 60 + value.Second) * TimeSpan.TicksPerSecond
            + value.Nanosecond / 100;
    }

    public static DateTimeOffset ToDateTimeOffset(this TomlOffsetDateTime value)
    {
        var local = new TomlLocalDateTime(value.Date, value.Time).ToDateTime();
        var offset = value.IsUtc ? TimeSpan.Zero : TimeSpan.FromMinutes(value.OffsetMinutes);
        return new DateTimeOffset(local, offset);
    }

    public static TomlLocalDateTime FromDateTime(DateTime value) => new(
        new TomlLocalDate(value.Year, value.Month, value.Day),
        new TomlLocalTime(value.Hour, value.Minute, value.Second, (int)(value.Ticks % TimeSpan.TicksPerSecond * 100)));

    public static TomlOffsetDateTime FromDateTimeOffset(DateTimeOffset value) => new(
        new TomlLocalDate(value.Year, value.Month, value.Day),
        new TomlLocalTime(value.Hour, value.Minute, value.Second, (int)(value.Ticks % TimeSpan.TicksPerSecond * 100)),
        (int)value.Offset.TotalMinutes);
}
