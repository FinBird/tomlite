using System.Buffers;
using System.Text;

namespace Tomlite;

/// <summary>
/// Basic-string escape decoding shared by the lexer (parse) and the canonical emitter
/// (1.0 downgrade). Lives in Core so Writing does not depend on Parsing.
/// </summary>
internal static class TomlStringEscapes
{
    /// <summary>
    /// Decodes TOML basic-string escapes into UTF-8 bytes. Handles
    /// <c>\b \t \n \f \r \e \" \\ \xHH \uXXXX \UXXXXXXXX</c> and multi-line line
    /// continuations (backslash followed by optional horizontal whitespace and newlines).
    /// Literal strings must not be passed here.
    /// </summary>
    internal static byte[] DecodeBasicStringEscapes(ReadOnlySpan<byte> content, TomlVersion version = TomlVersion.Latest)
    {
        if (content.IndexOf((byte)'\\') < 0)
            return content.ToArray();

        var writer = new ArrayBufferWriter<byte>(content.Length);
        int i = 0;
        while (i < content.Length)
        {
            byte b = content[i];
            if (b != (byte)'\\')
            {
                int start = i;
                while (i < content.Length && content[i] != (byte)'\\') i++;
                writer.Write(content[start..i]);
                continue;
            }

            int backslash = i;
            i++;
            if (i >= content.Length)
                throw ThrowHelper.Syntax(TomlErrorCode.UnexpectedEof, backslash, 1, content, "Unterminated escape sequence.");

            byte esc = content[i];
            i++;
            switch (esc)
            {
                case (byte)'b': WriteByte(ref writer, 0x08); break;
                case (byte)'t': WriteByte(ref writer, 0x09); break;
                case (byte)'n': WriteByte(ref writer, 0x0A); break;
                case (byte)'f': WriteByte(ref writer, 0x0C); break;
                case (byte)'r': WriteByte(ref writer, 0x0D); break;
                case (byte)'e':
                    if (version < TomlVersion.V1_1)
                        throw ThrowHelper.Syntax(TomlErrorCode.InvalidEscape, backslash, 2, content, "Escape sequence '\\e' is only permitted in TOML 1.1 or later.");
                    WriteByte(ref writer, 0x1B);
                    break;
                case (byte)'"': WriteByte(ref writer, (byte)'"'); break;
                case (byte)'\\': WriteByte(ref writer, (byte)'\\'); break;

                case (byte)'x':
                    if (version < TomlVersion.V1_1)
                        throw ThrowHelper.Syntax(TomlErrorCode.InvalidEscape, backslash, 2, content, "Escape sequence '\\x' is only permitted in TOML 1.1 or later.");
                    WriteRune(ref writer, ReadHex(content, ref i, 2, backslash), backslash, content);
                    break;
                case (byte)'u':
                    WriteRune(ref writer, ReadHex(content, ref i, 4, backslash), backslash, content);
                    break;
                case (byte)'U':
                    WriteRune(ref writer, ReadHex(content, ref i, 8, backslash), backslash, content);
                    break;

                case (byte)' ':
                case (byte)'\t':
                case (byte)'\n':
                case (byte)'\r':
                    // Line continuation: backslash + optional horizontal space + at least one newline.
                    i--;
                    while (i < content.Length && (content[i] == (byte)' ' || content[i] == (byte)'\t')) i++;
                    if (i >= content.Length || (content[i] != (byte)'\n' && content[i] != (byte)'\r'))
                        throw ThrowHelper.Syntax(TomlErrorCode.InvalidEscape, backslash, 1, content, "A backslash followed by whitespace must end the line.");
                    while (i < content.Length)
                    {
                        byte w = content[i];
                        if (w == (byte)' ' || w == (byte)'\t' || w == (byte)'\n') { i++; continue; }
                        if (w == (byte)'\r' && i + 1 < content.Length && content[i + 1] == (byte)'\n') { i += 2; continue; }
                        break;
                    }
                    break;

                default:
                    throw ThrowHelper.Syntax(TomlErrorCode.InvalidEscape, backslash, 2, content, "Invalid escape sequence.");
            }
        }
        return writer.WrittenSpan.ToArray();
    }

    private static int ReadHex(ReadOnlySpan<byte> content, ref int index, int count, int escapeStart)
    {
        int value = 0;
        for (int k = 0; k < count; k++)
        {
            if (index >= content.Length)
                throw ThrowHelper.Syntax(TomlErrorCode.UnexpectedEof, escapeStart, 1, content, "Unterminated escape sequence.");
            int digit = HexValue(content[index]);
            if (digit < 0)
                throw ThrowHelper.Syntax(TomlErrorCode.InvalidEscape, escapeStart, index - escapeStart + 1, content, "Escape sequence contains a non-hexadecimal digit.");
            value = (value << 4) | digit;
            index++;
        }
        return value;
    }

    private static void WriteByte(ref ArrayBufferWriter<byte> writer, byte value)
    {
        Span<byte> one = stackalloc byte[1];
        one[0] = value;
        writer.Write(one);
    }

    private static void WriteRune(ref ArrayBufferWriter<byte> writer, int value, int escapeStart, ReadOnlySpan<byte> content)
    {
        // (uint)value folds negative results of \U overflow (e.g. \UFFFFFFFF accumulates
        // into a negative int) into the huge range, so the guard still rejects them
        // instead of letting new Rune() throw ArgumentOutOfRangeException.
        if ((uint)value > 0x10FFFF || (value is >= 0xD800 and <= 0xDFFF))
            throw ThrowHelper.Syntax(TomlErrorCode.InvalidEscape, escapeStart, 2, content, "Escape sequence is not a valid Unicode scalar value.");
        Span<byte> scratch = stackalloc byte[4];
        int written = new Rune(value).EncodeToUtf8(scratch);
        writer.Write(scratch[..written]);
    }
    internal static int HexValue(byte b)
    {
        if (b >= (byte)'0' && b <= (byte)'9') return b - '0';
        if (b >= (byte)'a' && b <= (byte)'f') return b - 'a' + 10;
        if (b >= (byte)'A' && b <= (byte)'F') return b - 'A' + 10;
        return -1;
    }
}
