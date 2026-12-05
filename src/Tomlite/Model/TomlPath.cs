using System.Globalization;
using System.Text;

namespace Tomlite;

/// <summary>
/// Segment rendering for path text and exception messages. Parsed key expressions are decoded
/// by the parser's key handling; this type only exposes the shared quoting rule.
/// </summary>
internal static class TomlPath
{
    /// <summary>
    /// Renders one path segment through <see cref="TomlValueEncoder.EncodeKeySegment"/>, so path
    /// text quotes and escapes segments exactly like emitted keys.
    /// <para>
    /// Unpaired surrogates are the one exception: the encoder rejects them (they cannot be
    /// encoded as UTF-8), but path text is a diagnostic string, not emitted bytes, and a query
    /// segment may legitimately contain one. Rendering it must not replace the caller's expected
    /// <see cref="TomlKeyNotFoundException"/>/<see cref="TomlTypeMismatchException"/> with an
    /// encoder <see cref="ArgumentException"/>, so those code units are escaped numerically.
    /// </para>
    /// </summary>
    internal static string EncodeSegment(string s)
    {
        ArgumentNullException.ThrowIfNull(s);
        return HasUnpairedSurrogate(s) ? "\"" + EscapeBasicLenient(s) + "\"" : TomlValueEncoder.EncodeKeySegment(s);
    }

    private static bool HasUnpairedSurrogate(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1])) return true;
                i++; // valid surrogate pair: the encoder passes it through untouched
            }
            else if (char.IsLowSurrogate(c))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Basic-string escaping that tolerates lone surrogates: every well-formed run goes through
    /// <see cref="TomlValueEncoder.EscapeBasicString"/>, each unpaired code unit is emitted as
    /// its numeric escape.
    /// </summary>
    private static string EscapeBasicLenient(string s)
    {
        var builder = new StringBuilder(s.Length + 8);
        int runStart = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            bool loneHigh = char.IsHighSurrogate(c) && (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1]));
            bool loneLow = char.IsLowSurrogate(c) && (i == 0 || !char.IsHighSurrogate(s[i - 1]));
            if (!loneHigh && !loneLow) continue;

            if (i > runStart) builder.Append(TomlValueEncoder.EscapeBasicString(s[runStart..i]));
            builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            runStart = i + 1;
        }
        if (runStart < s.Length) builder.Append(TomlValueEncoder.EscapeBasicString(s[runStart..]));
        return builder.ToString();
    }
}
