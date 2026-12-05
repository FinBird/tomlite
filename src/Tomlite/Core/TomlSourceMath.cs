namespace Tomlite;

/// <summary>
/// Byte offsets and token boundaries in UTF-8 TOML source.
/// </summary>
internal static class TomlSourceMath
{
    /// <summary>Computes the 1-based line and column for a byte offset within the source.</summary>
    internal static (int Line, int Column) ComputeLineColumn(ReadOnlySpan<byte> source, int byteOffset)
    {
        if (byteOffset > source.Length)
        {
            byteOffset = source.Length;
        }

        int line = 1;
        int column = 1;

        // Skip a UTF-8 BOM at the start.
        int i = 0;
        if (source.Length >= 3 && source[0] == 0xEF && source[1] == 0xBB && source[2] == 0xBF)
        {
            i = 3;
        }

        while (i < byteOffset)
        {
            byte b = source[i];

            if (b == (byte)'\r')
            {
                // CRLF is one terminator; a lone CR also terminates a line.
                if (i + 1 < source.Length && source[i + 1] == (byte)'\n')
                {
                    i += 2;
                }
                else
                {
                    i++;
                }
                line++;
                column = 1;
                continue;
            }

            if (b == (byte)'\n')
            {
                i++;
                line++;
                column = 1;
                continue;
            }

            // Count one column per UTF-8 code point start.
            if ((b & 0xC0) != 0x80)
            {
                column++;
            }
            i++;
        }

        return (line, column);
    }

    /// <summary>Skips a UTF-8 BOM prefix if present, returning the first content offset.</summary>
    public static int SkipBom(ReadOnlySpan<byte> source) => source.StartsWith("\uFEFF"u8) ? 3 : 0;

    /// <summary>Returns the exclusive end of a string starting at a quote in validated source.</summary>
    public static int SkipStringLiteral(ReadOnlySpan<byte> source, int start)
    {
        byte quote = source[start];
        bool multiline = source.Length - start >= 3 && source[start + 1] == quote && source[start + 2] == quote;
        int i = start + (multiline ? 3 : 1);
        while (i < source.Length)
        {
            byte b = source[i++];
            if (b == (byte)'\\' && quote == (byte)'"')
            {
                i++; // only basic strings recognize escapes
            }
            else if (b == quote)
            {
                if (!multiline)
                {
                    return i;
                }

                int runStart = i - 1;
                while (i < source.Length && source[i] == quote) i++;
                if (i - runStart >= 3)
                {
                    return i;
                }
            }
        }

        return source.Length;
    }
}
