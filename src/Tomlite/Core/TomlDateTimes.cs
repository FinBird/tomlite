namespace Tomlite;

/// <summary>
/// A TOML date/time value. TOML dates are not all representable by <see cref="DateTimeOffset"/>
/// without loss (offset range, sub-tick precision), so this library keeps dedicated structs.
/// Lexical representation is preserved for unmodified values; these structs are for conversion.
/// </summary>
public readonly struct TomlLocalDate : IEquatable<TomlLocalDate>
{
    public int Year { get; }
    public int Month { get; }
    public int Day { get; }

    public TomlLocalDate(int year, int month, int day)
    {
        Year = year;
        Month = month;
        Day = day;
    }

    public bool Equals(TomlLocalDate other) => Year == other.Year && Month == other.Month && Day == other.Day;
    public override bool Equals(object? obj) => obj is TomlLocalDate d && Equals(d);
    public override int GetHashCode() => HashCode.Combine(Year, Month, Day);
    public override string ToString() => $"{Year:D4}-{Month:D2}-{Day:D2}";

    public static bool TryParse(ReadOnlySpan<char> text, out TomlLocalDate value) =>
        TryParseCore(text, out value, out int consumed) && consumed == text.Length;

    internal static bool TryParseCore(ReadOnlySpan<char> text, out TomlLocalDate value, out int consumed)
    {
        value = default;
        consumed = 0;
        // yyyy-mm-dd
        if (text.Length < 10) return false;
        if (!TryParseReadDigits(text[0..4], 4, out var y)) return false;
        if (text[4] != '-') return false;
        if (!TryParseReadDigits(text[5..7], 2, out var mo)) return false;
        if (text[7] != '-') return false;
        if (!TryParseReadDigits(text[8..10], 2, out var d)) return false;
        if (!IsValidDate(y, mo, d)) return false;
        value = new TomlLocalDate(y, mo, d);
        consumed = 10;
        return true;
    }

    internal static bool IsValidDate(int y, int m, int d)
    {
        if (m < 1 || m > 12 || d < 1) return false;
        int daysInMonth = m switch
        {
            1 or 3 or 5 or 7 or 8 or 10 or 12 => 31,
            4 or 6 or 9 or 11 => 30,
            2 => IsLeapYear(y) ? 29 : 28,
            _ => 0,
        };
        return d <= daysInMonth;
    }

    public static bool IsLeapYear(int y) => (y % 4 == 0 && y % 100 != 0) || y % 400 == 0;

    internal static bool TryParseReadDigits(ReadOnlySpan<char> s, int count, out int value)
    {
        value = 0;
        if (s.Length != count) return false;
        foreach (var c in s)
        {
            if (c < '0' || c > '9') return false;
            value = value * 10 + (c - '0');
        }
        return true;
    }

}

/// <summary>A local time-of-day: hh:mm(:ss(.fraction)?)?. Fractional seconds keep up to nanosecond precision and are truncated (not rounded) when converting.</summary>
public readonly struct TomlLocalTime : IEquatable<TomlLocalTime>
{
    public int Hour { get; }
    public int Minute { get; }
    public int Second { get; }
    /// <summary>Nanosecond part (0..999_999_999).</summary>
    public int Nanosecond { get; }

    public TomlLocalTime(int hour, int minute, int second, int nanosecond = 0)
    {
        Hour = hour;
        Minute = minute;
        Second = second;
        Nanosecond = nanosecond;
    }

    public bool Equals(TomlLocalTime other) =>
        Hour == other.Hour && Minute == other.Minute && Second == other.Second && Nanosecond == other.Nanosecond;
    public override bool Equals(object? obj) => obj is TomlLocalTime t && Equals(t);
    public override int GetHashCode() => HashCode.Combine(Hour, Minute, Second, Nanosecond);
    public override string ToString()
    {
        var baseText = $"{Hour:D2}:{Minute:D2}:{Second:D2}";
        if (Nanosecond == 0) return baseText;
        var frac = Nanosecond.ToString("D9", System.Globalization.CultureInfo.InvariantCulture).TrimEnd('0');
        return $"{baseText}.{frac}";
    }

    public static bool TryParse(ReadOnlySpan<char> text, out TomlLocalTime value) =>
        TryParse(text, out value, TomlVersion.Latest);

    public static bool TryParse(ReadOnlySpan<char> text, out TomlLocalTime value, TomlVersion version) =>
        TryParseCore(text, out value, out int consumed, version) && consumed == text.Length;

    internal static bool TryParseCore(ReadOnlySpan<char> text, out TomlLocalTime value, out int consumed, TomlVersion version = TomlVersion.Latest)
    {
        value = default;
        consumed = 0;
        // hh:mm[:ss[.fraction]] — seconds may be omitted (TOML 1.1).
        if (text.Length < 5) return false;
        if (!DigitReader.TryReadDigits2(text[0..2], out var h)) return false;
        if (text[2] != ':') return false;
        if (!DigitReader.TryReadDigits2(text[3..5], out var m)) return false;
        int sec = 0, nano = 0;
        int pos = 5;
        if (pos < text.Length && text[pos] == ':')
        {
            pos++;
            if (pos + 2 > text.Length) return false;
            if (!DigitReader.TryReadDigits2(text[pos..(pos + 2)], out sec)) return false;
            pos += 2;
            if (pos < text.Length && text[pos] == '.')
            {
                pos++;
                int fracStart = pos;
                while (pos < text.Length && text[pos] >= '0' && text[pos] <= '9') pos++;
                int fracLen = pos - fracStart;
                if (fracLen == 0) return false;
                nano = ParseFraction(text.Slice(fracStart, fracLen));
            }
        }
        else if (version < TomlVersion.V1_1)
        {
            return false;
        }
        if (h > 23 || m > 59 || sec > 60) return false;
        value = new TomlLocalTime(h, m, sec, nano);
        consumed = pos;
        return true;
    }

    internal static int ParseFraction(ReadOnlySpan<char> digits)
    {
        // Truncate to nanoseconds (9 digits); TOML says truncate, not round.
        long nano = 0;
        int count = Math.Min(digits.Length, 9);
        for (int i = 0; i < count; i++)
        {
            nano = nano * 10 + (digits[i] - '0');
        }
        for (int i = count; i < 9; i++)
        {
            nano *= 10;
        }
        return (int)nano;
    }
}

/// <summary>A date-time without offset: yyyy-mm-ddThh:mm(:ss(.fraction)?)? — the T may be a space.</summary>
public readonly struct TomlLocalDateTime : IEquatable<TomlLocalDateTime>
{
    public TomlLocalDate Date { get; }
    public TomlLocalTime Time { get; }

    public TomlLocalDateTime(TomlLocalDate date, TomlLocalTime time)
    {
        Date = date;
        Time = time;
    }

    public bool Equals(TomlLocalDateTime other) => Date.Equals(other.Date) && Time.Equals(other.Time);
    public override bool Equals(object? obj) => obj is TomlLocalDateTime dt && Equals(dt);
    public override int GetHashCode() => HashCode.Combine(Date, Time);
    public override string ToString() => $"{Date}T{Time}";
}

/// <summary>An offset date-time. Offsets are limited to ±23:59 by the struct design; Z (UTC) is represented as 0.</summary>
public readonly struct TomlOffsetDateTime : IEquatable<TomlOffsetDateTime>
{
    public TomlLocalDate Date { get; }
    public TomlLocalTime Time { get; }
    /// <summary>Offset from UTC in minutes. int.MinValue means the offset was 'Z'.</summary>
    public int OffsetMinutes { get; }
    public bool IsUtc => OffsetMinutes == int.MinValue;

    public TomlOffsetDateTime(TomlLocalDate date, TomlLocalTime time, int offsetMinutes, bool isUtc = false)
    {
        Date = date;
        Time = time;
        OffsetMinutes = isUtc ? int.MinValue : offsetMinutes;
    }

    public bool Equals(TomlOffsetDateTime other) =>
        Date.Equals(other.Date) && Time.Equals(other.Time) && OffsetMinutes == other.OffsetMinutes;
    public override bool Equals(object? obj) => obj is TomlOffsetDateTime dt && Equals(dt);
    public override int GetHashCode() => HashCode.Combine(Date, Time, OffsetMinutes);
    public override string ToString()
    {
        if (IsUtc) return $"{Date}T{Time}Z";
        var sign = OffsetMinutes < 0 ? '-' : '+';
        var abs = Math.Abs(OffsetMinutes);
        return $"{Date}T{Time}{sign}{abs / 60:D2}:{abs % 60:D2}";
    }
}

internal static class DigitReader
{
    internal static bool TryReadDigits2(ReadOnlySpan<char> s, out int value)
        => TomlLocalDate.TryParseReadDigits(s, 2, out value);
}
