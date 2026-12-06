using System.Buffers.Text;
using System.Text;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Boundary and parity tests for the 16-byte scalar escape window in
/// <see cref="TomlLexer.ScanBasicString"/> and the trusted escape decoder
/// <see cref="TomlValueDecoder.DecodeStringTrusted"/>.
/// </summary>
public sealed class DenseEscapeBoundaryTests
{
    public static TheoryData<int> ScalarWindowBoundaryLengths =>
    [
        0, 1, 7, 8, 15, 16, 17, 31, 32, 33, 64
    ];

    [Theory]
    [MemberData(nameof(ScalarWindowBoundaryLengths))]
    public void ScanAndDecode_HandlesOrdinaryByteRunsBeforeAndBetweenEscapes(int runLength)
    {
        string prefix = new('a', runLength);
        string middle = new('b', runLength);
        string suffix = new('c', runLength);

        string escapedToml = $"{prefix}\\n{middle}\\t{suffix}\\\"tail";
        string expected = $"{prefix}\n{middle}\t{suffix}\"tail";

        byte[] raw = Encoding.UTF8.GetBytes($"\"{escapedToml}\"");
        var lexer = new TomlLexer(raw, TomlVersion.Latest);
        TomlLexer.StringBody body = lexer.ScanBasicString();

        Assert.True(body.BodyValidated);
        Assert.False(body.IsLiteral);
        Assert.False(body.IsMultiline);
        Assert.Equal(1, body.Start);
        Assert.Equal(raw.Length - 2, body.Length);

        string trusted = TomlValueDecoder.DecodeStringTrusted(raw);
        string untrusted = TomlValueDecoder.DecodeString(raw, raw, TomlVersion.Latest);

        Assert.Equal(expected, trusted);
        Assert.Equal(expected, untrusted);

        byte[] docBytes = Encoding.UTF8.GetBytes($"k = \"{escapedToml}\"\n");
        using var doc = TomlDocument.Parse(docBytes);
        Assert.Equal(expected, doc["k"].Get<string>());
    }

    [Theory]
    [MemberData(nameof(ScalarWindowBoundaryLengths))]
    public void ScanAndDecode_DenseAdjacentEscapesFollowedByBoundaryRun(int runLength)
    {
        string tail = new('z', runLength);
        string escapedToml = $"\\b\\t\\n\\f\\r\\\"\\\\\\e\\x41\\u00E9\\U0001F680{tail}\\n\\t{tail}";
        string expected = $"\b\t\n\f\r\"\\\u001BA\u00E9\U0001F680{tail}\n\t{tail}";

        byte[] raw = Encoding.UTF8.GetBytes($"\"{escapedToml}\"");
        var lexer = new TomlLexer(raw, TomlVersion.Latest);
        TomlLexer.StringBody body = lexer.ScanBasicString();
        Assert.True(body.BodyValidated);

        string trusted = TomlValueDecoder.DecodeStringTrusted(raw);
        string untrusted = TomlValueDecoder.DecodeString(raw, raw, TomlVersion.Latest);

        Assert.Equal(expected, trusted);
        Assert.Equal(untrusted, trusted);
    }

    [Fact]
    public void AllShortEscapesAndUnicodeEscapes_MatchBetweenTrustedAndUntrustedDecoders()
    {
        (string Escaped, string Expected)[] cases =
        [
            (@"\b", "\b"),
            (@"\t", "\t"),
            (@"\n", "\n"),
            (@"\f", "\f"),
            (@"\r", "\r"),
            (@"\""", "\""),
            (@"\\", "\\"),
            (@"\e", "\u001B"),
            (@"\x00\x7f\xff", "\0\u007F\u00FF"),
            (@"\u0041\u03A9\uFFFD", "A\u03A9\uFFFD"),
            (@"\U00000041\U0001F980", "A\U0001F980")
        ];

        foreach ((string escaped, string expected) in cases)
        {
            byte[] raw = Encoding.UTF8.GetBytes($"\"{escaped}\"");
            Assert.Equal(expected, TomlValueDecoder.DecodeString(raw, raw, TomlVersion.Latest));
            Assert.Equal(expected, TomlValueDecoder.DecodeStringTrusted(raw));

            byte[] docBytes = Encoding.UTF8.GetBytes($"v = \"{escaped}\"\n");
            using var doc = TomlDocument.Parse(docBytes);
            Assert.Equal(expected, doc["v"].Get<string>());
        }
    }

    [Theory]
    [InlineData(@"\e")]
    [InlineData(@"\x41")]
    public void Toml11Escapes_AreRejectedUnderToml10WithExactOffsetAndCode(string escape)
    {
        byte[] raw = Encoding.UTF8.GetBytes($"\"prefix\\n{escape}suffix\"");
        TomlSyntaxException lexerEx = ScanExpectingError(raw, TomlVersion.V1_0);
        TomlSyntaxException parseEx = Assert.Throws<TomlSyntaxException>(
            () => TomlDocument.Parse(
                Encoding.UTF8.GetBytes($"k = \"prefix\\n{escape}suffix\"\n"),
                new TomlParseOptions { Version = TomlVersion.V1_0 }));

        Assert.Equal(TomlErrorCode.InvalidEscape, lexerEx.Code);
        Assert.Equal(9, lexerEx.ByteOffset);
        Assert.Equal(2, lexerEx.ByteLength);
        Assert.Equal(lexerEx.Code, parseEx.Code);
        Assert.Equal(13, parseEx.ByteOffset);
        Assert.Equal(lexerEx.ByteLength, parseEx.ByteLength);
    }

    public static TheoryData<byte> IllegalControlBytes =>
    [
        0x00,
        0x01,
        0x08,
        0x0B,
        0x0C,
        0x1F,
        0x7F
    ];

    [Theory]
    [MemberData(nameof(IllegalControlBytes))]
    public void IllegalControlCharacters_AreRejectedInsideAndPastScalarWindow(byte ctrl)
    {
        // 1. Before any escape (vector fast path)
        // 2. Inside the 16-byte scalar window right after an escape (offset = 1 ("") + 2 (\n) + 4 = 7)
        // 3. Past the 16-byte scalar window after returning to SearchValues (offset = 1 + 2 + 20 = 23)
        int[] plainRunAfterEscape = [0, 4, 15, 16, 20];

        foreach (int run in plainRunAfterEscape)
        {
            byte[] raw = run == 0
                ? [(byte)'"', ctrl, (byte)'"']
                : BuildRawBasicWithControlAfterEscape(run, ctrl);

            int expectedOffset = run == 0 ? 1 : 3 + run;
            TomlSyntaxException lexerEx = ScanExpectingError(raw, TomlVersion.Latest);

            Assert.Equal(TomlErrorCode.InvalidString, lexerEx.Code);
            Assert.Equal(expectedOffset, lexerEx.ByteOffset);
            Assert.Equal(1, lexerEx.ByteLength);

            byte[] docBytes = [.. "k = "u8, .. raw, (byte)'\n'];
            TomlSyntaxException parseEx = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(docBytes));
            Assert.Equal(lexerEx.Code, parseEx.Code);
            Assert.Equal(expectedOffset + 4, parseEx.ByteOffset);
            Assert.Equal(1, parseEx.ByteLength);
        }

        static byte[] BuildRawBasicWithControlAfterEscape(int plainAfterEscape, byte controlByte)
        {
            byte[] buf = new byte[3 + plainAfterEscape + 2];
            buf[0] = (byte)'"';
            buf[1] = (byte)'\\';
            buf[2] = (byte)'n';
            buf.AsSpan(3, plainAfterEscape).Fill((byte)'a');
            buf[3 + plainAfterEscape] = controlByte;
            buf[4 + plainAfterEscape] = (byte)'"';
            return buf;
        }
    }

    [Theory]
    [InlineData(@"\uD800", TomlErrorCode.InvalidEscape, 2, 2)]
    [InlineData(@"\uDFFF", TomlErrorCode.InvalidEscape, 2, 2)]
    [InlineData(@"\U0000D800", TomlErrorCode.InvalidEscape, 2, 2)]
    [InlineData(@"\U00110000", TomlErrorCode.InvalidEscape, 2, 2)]
    [InlineData(@"\q", TomlErrorCode.InvalidEscape, 2, 1)]
    [InlineData(@"aaaa\nbbbbbbbbbbbbbbbb\q", TomlErrorCode.InvalidEscape, 24, 1)]
    public void InvalidEscapesAndSurrogates_PinExactErrorCodeOffsetAndLength(
        string bodyText,
        TomlErrorCode expectedCode,
        int expectedOffsetInRaw,
        int expectedLength)
    {
        byte[] raw = Encoding.UTF8.GetBytes($"\"{bodyText}\"");
        TomlSyntaxException lexerEx = ScanExpectingError(raw, TomlVersion.Latest);

        Assert.Equal(expectedCode, lexerEx.Code);
        Assert.Equal(expectedOffsetInRaw, lexerEx.ByteOffset);
        Assert.Equal(expectedLength, lexerEx.ByteLength);

        byte[] docBytes = Encoding.UTF8.GetBytes($"k = \"{bodyText}\"\n");
        TomlSyntaxException parseEx = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(docBytes));
        Assert.Equal(expectedCode, parseEx.Code);
        Assert.Equal(expectedOffsetInRaw + 4, parseEx.ByteOffset);
        Assert.Equal(expectedLength, parseEx.ByteLength);
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("\"abc")]
    [InlineData("\"\\")]
    [InlineData("\"\\n\\t")]
    [InlineData("\"\\nabcdefghijklmno")]
    [InlineData("\"\\nabcdefghijklmnopqrstuvwxyz")]
    public void UnterminatedBasicStrings_PinUnexpectedEofAtExactEndOffset(string rawText)
    {
        byte[] raw = Encoding.UTF8.GetBytes(rawText);
        TomlSyntaxException lexerEx = ScanExpectingError(raw, TomlVersion.Latest);

        Assert.Equal(TomlErrorCode.UnexpectedEof, lexerEx.Code);

        byte[] docBytes = Encoding.UTF8.GetBytes($"k = {rawText}");
        TomlSyntaxException parseEx = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(docBytes));
        Assert.Equal(lexerEx.Code, parseEx.Code);
        Assert.Equal(lexerEx.ByteOffset + 4, parseEx.ByteOffset);
        Assert.Equal(lexerEx.ByteLength, parseEx.ByteLength);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void MultilineLineEndingBackslash_MatchesTrustedAndUntrustedDecoders(string newline)
    {
        string opener = $"\"\"\"{newline}";
        string body = $"  hello \\{newline}   \t  world\\n!\\{newline}end\"\"\"";
        byte[] raw = Encoding.UTF8.GetBytes(opener + body);

        var lexer = new TomlLexer(raw, TomlVersion.Latest);
        TomlLexer.StringBody scanned = lexer.ScanBasicString(allowMultiline: true);
        Assert.True(scanned.BodyValidated);
        Assert.True(scanned.IsMultiline);

        string trusted = TomlValueDecoder.DecodeStringTrusted(raw);
        string untrusted = TomlValueDecoder.DecodeString(raw, raw, TomlVersion.Latest);

        Assert.Equal("  hello world\n!end", untrusted);
        Assert.Equal(untrusted, trusted);
    }

    [Fact]
    public void DecodeStringTrusted_MatchesDecodeStringAcrossCorpusShapedAndRandomizedInputs()
    {
        var rng = new Random(20261206);
        string[] escapeTokens = ["\\n", "\\t", "\\\"", "\\\\", "\\r", "\\b", "\\f", "\\u00E9", "\\U0001F680", "\\e", "\\x41"];
        byte[] utf8Plain = Encoding.UTF8.GetBytes("abcXYZ0123_-/");

        var sb = new StringBuilder(512);
        Span<byte> intBuf = stackalloc byte[16];
        for (int sample = 0; sample < 250; sample++)
        {
            sb.Clear();
            bool multiline = (sample % 5) == 0;
            sb.Append(multiline ? "\"\"\"\n" : "\"");

            int segments = (sample % 8) + 1;
            for (int seg = 0; seg < segments; seg++)
            {
                int plainLen = rng.Next(0, 40);
                for (int j = 0; j < plainLen; j++)
                {
                    if ((j % 17) == 5 && (sample % 3) == 0)
                        sb.Append('\u00E9');
                    else
                        sb.Append((char)utf8Plain[rng.Next(utf8Plain.Length)]);
                }

                if (seg + 1 < segments || (sample % 2) == 0)
                {
                    sb.Append(escapeTokens[rng.Next(escapeTokens.Length)]);
                }
            }

            if (multiline && (sample % 2) == 0)
            {
                sb.Append("\\\r\n   \t ");
                Utf8Formatter.TryFormat(sample, intBuf, out int written);
                sb.Append(Encoding.UTF8.GetString(intBuf[..written]));
            }

            sb.Append(multiline ? "\"\"\"" : "\"");

            byte[] raw = Encoding.UTF8.GetBytes(sb.ToString());
            string expected = TomlValueDecoder.DecodeString(raw, raw, TomlVersion.Latest);
            string actual = TomlValueDecoder.DecodeStringTrusted(raw);
            Assert.Equal(expected, actual);
        }
    }

    private static TomlSyntaxException ScanExpectingError(byte[] raw, TomlVersion version)
    {
        try
        {
            var lexer = new TomlLexer(raw, version);
            _ = lexer.ScanBasicString();
            throw new Xunit.Sdk.XunitException("Expected TomlSyntaxException was not thrown.");
        }
        catch (TomlSyntaxException ex)
        {
            return ex;
        }
    }
}
