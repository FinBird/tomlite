using System.Buffers;
using System.Globalization;
using System.Text;

namespace Tomlite;

/// <summary>
/// Encodes <see cref="TomlValue"/> instances into canonical TOML UTF-8 bytes:
/// string escaping, minimal key quoting, float formatting (inf/nan/-.0 suffix),
/// date-time rendering. Also used by the Canonical write mode.
/// <para>
/// Output conventions: basic (double-quoted) strings only,
/// control characters escaped with <c>\uXXXX</c>, Unicode passed through as UTF-8,
/// arrays/inline tables on one line, floats in shortest round-trip form.
/// </para>
/// </summary>
internal static class TomlValueEncoder
{
    private static readonly byte[] TrueLiteral = "true"u8.ToArray();
    private static readonly byte[] FalseLiteral = "false"u8.ToArray();

    // Per-thread pooled writer: a per-call `new ArrayBufferWriter<byte>(32)` cost at
    // least three allocations per encode (writer + initial buffer + result copy, plus a
    // growth copy for tokens over 32 bytes); the pool leaves the result copy as the
    // only steady-state allocation. [ThreadStatic] keeps concurrent calls safe (edit
    // sites hold the document lock, but read-side callers may encode from other
    // threads), and reentrancy cannot collide: WriteValue recurses only into itself
    // sharing this same writer, and nothing in its call chain calls back into
    // EncodeValue while the writer is in use.
    [ThreadStatic]
    private static ArrayBufferWriter<byte>? t_sharedWriter;

    // Retention cap: a writer whose buffer grew past this (one huge value token) is
    // dropped instead of staying pinned on the thread. 64 KiB keeps every retained
    // buffer below the ~85 KB large-object-heap threshold, so pooled writers never
    // reach the LOH.
    private const int MaxRetainedWriterCapacity = 64 * 1024;

    /// <summary>Encodes a value token (no key, no newline) as UTF-8 bytes.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null, or it is a string value with a null payload.</exception>
    /// <exception cref="TomlUnsupportedEditException">The value kind cannot be represented as a TOML value token, or a container payload is missing.</exception>
    public static byte[] EncodeValue(TomlValue value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var buffer = t_sharedWriter ??= new ArrayBufferWriter<byte>(32);
        try
        {
            buffer.Clear();
            WriteValue(buffer, value);
            return buffer.WrittenSpan.ToArray();
        }
        finally
        {
            // finally, not just the success path: a huge value that throws mid-encode
            // must not park an oversized buffer on the thread either.
            if (buffer.Capacity > MaxRetainedWriterCapacity)
            {
                t_sharedWriter = null;
            }
        }
    }

    /// <summary>Encodes a key expression, quoting segments only when required (bare-safe otherwise).</summary>
    /// <exception cref="ArgumentException"><paramref name="segments"/> is empty.</exception>
    /// <exception cref="ArgumentNullException">A segment is null.</exception>
    public static byte[] EncodeKey(ReadOnlySpan<string> segments)
        => Encoding.UTF8.GetBytes(EncodeKeyString(segments));

    /// <summary>String form of <see cref="EncodeKey"/>; the result is pure key syntax (no surrounding whitespace).</summary>
    internal static string EncodeKeyString(ReadOnlySpan<string> segments)
    {
        if (segments.Length == 0)
        {
            throw new ArgumentException("A TOML key must contain at least one segment.", nameof(segments));
        }

        var builder = new StringBuilder();
        for (int i = 0; i < segments.Length; i++)
        {
            if (i > 0) builder.Append('.');
            builder.Append(EncodeKeySegment(segments[i]));
        }
        return builder.ToString();
    }

    /// <summary>Encodes one key segment: bare when safe, otherwise a basic-quoted string.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="segment"/> is null.</exception>
    internal static string EncodeKeySegment(string segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        return IsBareKeySafe(segment) ? segment : "\"" + EscapeBasicString(segment) + "\"";
    }

    /// <summary>Escapes a string for a basic string literal (RFC-aware: control chars, quote, backslash; passes through Unicode).</summary>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> contains an unpaired surrogate, i.e. is not encodable as UTF-8.</exception>
    public static string EscapeBasicString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        bool needsEscape = false;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                {
                    throw new ArgumentException(
                        "The string contains an unpaired high surrogate and cannot be encoded as UTF-8.", nameof(value));
                }
                i++; // valid surrogate pair: Unicode passes through untouched
                continue;
            }
            if (char.IsLowSurrogate(c))
            {
                throw new ArgumentException(
                    "The string contains an unpaired low surrogate and cannot be encoded as UTF-8.", nameof(value));
            }
            if (NeedsEscape(c)) needsEscape = true;
        }

        if (!needsEscape) return value;

        var builder = new StringBuilder(value.Length + 8);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            switch (c)
            {
                case '\b': builder.Append("\\b"); break;
                case '\t': builder.Append("\\t"); break;
                case '\n': builder.Append("\\n"); break;
                case '\f': builder.Append("\\f"); break;
                case '\r': builder.Append("\\r"); break;
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                default:
                    if (char.IsHighSurrogate(c))
                    {
                        builder.Append(c).Append(value[++i]);
                    }
                    else if (NeedsEscape(c))
                    {
                        // Uniform \uXXXX (TOML 1.1 also permits \xHH, but 1.0-compatible output is preferred).
                        builder.Append("\\u");
                        builder.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }
                    break;
            }
        }
        return builder.ToString();
    }

    /// <summary>Formats a double per TOML: 'inf', '-inf', 'nan', integral values get ".0" suffix, shortest round-trip otherwise.</summary>
    public static string FormatFloat(double value)
    {
        if (double.IsNaN(value)) return "nan";
        if (double.IsPositiveInfinity(value)) return "inf";
        if (double.IsNegativeInfinity(value)) return "-inf";

        if (value == 0d)
        {
            return double.IsNegative(value) ? "-0.0" : "0.0";
        }

        // "R" is the shortest round-trippable representation on .NET Core 3.0+.
        string text = value.ToString("R", CultureInfo.InvariantCulture);
        if (text.IndexOf('E') >= 0)
        {
            text = text.Replace('E', 'e');
        }
        if (text.IndexOf('.') < 0 && text.IndexOf('e') < 0)
        {
            text += ".0";
        }
        return text;
    }

    /// <summary>Returns true when the key segment can be written as a bare key.</summary>
    public static bool IsBareKeySafe(string segment)
    {
        if (string.IsNullOrEmpty(segment)) return false;
        foreach (char c in segment)
        {
            if (!((c >= 'A' && c <= 'Z') ||
                  (c >= 'a' && c <= 'z') ||
                  (c >= '0' && c <= '9') ||
                  c == '_' || c == '-'))
            {
                return false;
            }
        }
        return true;
    }

    // ------------------------------------------------------------------
    // Internals
    // ------------------------------------------------------------------

    private static bool NeedsEscape(char c)
        => c < 0x20 || c == 0x7F || c == '"' || c == '\\';

    // Recursion ceiling when encoding in-memory values; deliberately equals the DEFAULT
    // parse depth (TomlParseOptions.MaxDepth), not the parser's 512 hard clamp — see
    // TomlDepthLimits remarks. Kept as a local const so the exception message below
    // stays simple.
    private const int MaxEncodeDepth = TomlDepthLimits.MaxEncodeDepth;

    private static void WriteValue(IBufferWriter<byte> writer, TomlValue value, int depth = 0)
    {
        if (depth > MaxEncodeDepth)
        {
            throw new TomlUnsupportedEditException(
                $"A value exceeds the maximum container nesting depth ({MaxEncodeDepth}) and cannot be encoded.");
        }

        switch (value.Kind)
        {
            case TomlKind.String:
                {
                    var text = value.StringValue
                        ?? throw new ArgumentNullException(nameof(value), "A TOML string value must have a non-null StringValue.");
                    WriteBasicString(writer, text);
                    break;
                }

            case TomlKind.Integer:
                WriteText(writer, value.IntegerValue.ToString(CultureInfo.InvariantCulture));
                break;

            case TomlKind.Float:
                WriteText(writer, FormatFloat(value.FloatValue));
                break;

            case TomlKind.Boolean:
                WriteRaw(writer, value.BooleanValue ? TrueLiteral : FalseLiteral);
                break;

            case TomlKind.OffsetDateTime:
                ValidateDate(value.OffsetDateTimeValue.Date, nameof(value));
                ValidateTime(value.OffsetDateTimeValue.Time, nameof(value));
                ValidateOffset(value.OffsetDateTimeValue, nameof(value));
                WriteText(writer, value.OffsetDateTimeValue.ToString());
                break;

            case TomlKind.LocalDateTime:
                ValidateDate(value.LocalDateTimeValue.Date, nameof(value));
                ValidateTime(value.LocalDateTimeValue.Time, nameof(value));
                WriteText(writer, value.LocalDateTimeValue.ToString());
                break;

            case TomlKind.LocalDate:
                ValidateDate(value.LocalDateValue, nameof(value));
                WriteText(writer, value.LocalDateValue.ToString());
                break;

            case TomlKind.LocalTime:
                ValidateTime(value.LocalTimeValue, nameof(value));
                WriteText(writer, value.LocalTimeValue.ToString());
                break;

            case TomlKind.Array:
                WriteArray(writer, value, depth);
                break;

            case TomlKind.InlineTable:
                WriteInlineTable(writer, value, depth);
                break;

            default:
                throw new TomlUnsupportedEditException(
                    $"A value of kind '{value.Kind}' cannot be encoded as a TOML value token.");
        }
    }

    private static void ValidateDate(TomlLocalDate date, string paramName)
    {
        if (date.Year < 0 || date.Year > 9999
            || !TomlLocalDate.IsValidDate(date.Year, date.Month, date.Day))
        {
            throw new TomlUnsupportedEditException(
                $"A TOML date value is out of range: {date.Year:D4}-{date.Month:D2}-{date.Day:D2}.");
        }
    }

    private static void ValidateTime(TomlLocalTime time, string paramName)
    {
        if (time.Hour is < 0 or > 23 || time.Minute is < 0 or > 59 || time.Second is < 0 or > 60 || time.Nanosecond is < 0 or > 999_999_999)
        {
            throw new TomlUnsupportedEditException(
                $"A TOML time value is out of range: {time.Hour:D2}:{time.Minute:D2}:{time.Second:D2}.{time.Nanosecond:D9}.");
        }
    }

    private static void ValidateOffset(TomlOffsetDateTime value, string paramName)
    {
        if (!value.IsUtc)
        {
            int abs = Math.Abs(value.OffsetMinutes);
            if (abs > 23 * 60 + 59)
            {
                throw new TomlUnsupportedEditException(
                    $"A TOML time offset is out of range: {value.OffsetMinutes} minutes.");
            }
        }
    }

    private static void WriteArray(IBufferWriter<byte> writer, TomlValue value, int depth)
    {
        var items = value.ArrayItems
            ?? throw new TomlUnsupportedEditException("An array value must have a non-null ArrayItems collection.");

        WriteByte(writer, (byte)'[');
        for (int i = 0; i < items.Count; i++)
        {
            if (i > 0) WriteText(writer, ", ");
            var item = items[i]
                ?? throw new TomlUnsupportedEditException("An array value must not contain null elements.");
            WriteValue(writer, item, depth + 1);
        }
        WriteByte(writer, (byte)']');
    }

    private static void WriteInlineTable(IBufferWriter<byte> writer, TomlValue value, int depth)
    {
        var items = value.InlineTableItems
            ?? throw new TomlUnsupportedEditException("An inline table value must have a non-null InlineTableItems collection.");

        WriteByte(writer, (byte)'{');
        if (items.Count == 0)
        {
            WriteByte(writer, (byte)'}');
            return;
        }

        WriteByte(writer, (byte)' ');
        bool first = true;
        foreach (var pair in items)
        {
            if (!first) WriteText(writer, ", ");
            first = false;

            var item = pair.Value
                ?? throw new TomlUnsupportedEditException("An inline table value must not contain null entries.");
            WriteText(writer, EncodeKeySegment(pair.Key));
            WriteText(writer, " = ");
            WriteValue(writer, item, depth + 1);
        }
        WriteText(writer, " }");
    }

    private static void WriteBasicString(IBufferWriter<byte> writer, string value)
    {
        WriteByte(writer, (byte)'"');
        WriteText(writer, EscapeBasicString(value));
        WriteByte(writer, (byte)'"');
    }

    private static void WriteByte(IBufferWriter<byte> writer, byte value)
    {
        var span = writer.GetSpan(1);
        span[0] = value;
        writer.Advance(1);
    }

    private static void WriteRaw(IBufferWriter<byte> writer, ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return;
        var span = writer.GetSpan(bytes.Length);
        bytes.CopyTo(span);
        writer.Advance(bytes.Length);
    }

    private static void WriteText(IBufferWriter<byte> writer, string text)
    {
        if (text.Length == 0) return;
        int byteCount = Encoding.UTF8.GetByteCount(text);
        var span = writer.GetSpan(byteCount);
        int written = Encoding.UTF8.GetBytes(text.AsSpan(), span);
        writer.Advance(written);
    }
}
