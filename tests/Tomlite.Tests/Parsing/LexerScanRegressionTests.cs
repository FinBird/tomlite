using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Regression pins for the single-line string scanning paths
/// (<c>TomlLexer.ScanBasicString</c> / <c>TomlLexer.ScanLiteralString</c>), exercised only
/// through the public parse API. Complements ParseTests (left untouched): every accepted
/// string is asserted exactly, and every rejection pins the error code plus byte offset and
/// length, so a BCL-based scan replacement (IndexOfAny / SearchValues) can be verified to
/// preserve all error locations. Covers the state-machine edges a scan replacement must not
/// disturb: missing closing quotes landing on EOF offsets, escape error anchors, multiline
/// delimiters in key position, multiline quote runs, CRLF/LF handling, tab and non-ASCII
/// transparency, and parse-phase UTF-8 validation taking precedence over string scanning.
/// </summary>
public class LexerScanRegressionTests
{
    // ------------------------------------------------------------------ accepted strings

    [Fact]
    public void AcceptsEmptyBasicAndLiteralStrings()
    {
        using var doc = TomlDocument.Parse("s = \"\"\nl = ''\n");

        Assert.Equal("", doc["s"].Get<string>());
        Assert.Equal("", doc["l"].Get<string>());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(64)]
    [InlineData(256)]
    [InlineData(1024)]
    [InlineData(4096)]
    public void AcceptsBasicStringsOfVaryingLengths(int length)
    {
        string content = new string('a', length);
        using var doc = TomlDocument.Parse($"s = \"{content}\"\n");

        Assert.Equal(content, doc["s"].Get<string>());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(64)]
    [InlineData(256)]
    [InlineData(1024)]
    [InlineData(4096)]
    public void AcceptsLiteralStringsOfVaryingLengths(int length)
    {
        string content = new string('a', length);
        using var doc = TomlDocument.Parse($"s = '{content}'\n");

        Assert.Equal(content, doc["s"].Get<string>());
    }

    [Fact]
    public void AcceptsLongBasicStringWithEscapedQuoteInMiddle()
    {
        const int half = 2047;
        string escaped = new string('a', half) + "\\\"" + new string('a', half);
        string decoded = new string('a', half) + "\"" + new string('a', half);

        using var doc = TomlDocument.Parse($"s = \"{escaped}\"\n");

        Assert.Equal(decoded, doc["s"].Get<string>());
    }

    [Fact]
    public void AcceptsAllSimpleEscapes()
    {
        using var doc = TomlDocument.Parse("msg = \"\\b\\t\\n\\f\\r\\\"\\\\ end\"\n");

        Assert.Equal("\b\t\n\f\r\"\\ end", doc["msg"].Get<string>());
    }

    [Fact]
    public void AcceptsUnicodeEscapes()
    {
        using var doc = TomlDocument.Parse("s = \"\\u0041\\u00e9\\u4e2d\\U0001F600\"\n");

        Assert.Equal("\u0041\u00E9\u4E2D\U0001F600", doc["s"].Get<string>());
    }

    [Fact]
    public void AcceptsEscapeEAndXUnderDefaultLatestVersion()
    {
        // Latest = TOML 1.1, so \e and \xHH are permitted by default.
        using var doc = TomlDocument.Parse("e = \"a\\eb\"\nx = \"\\x41\"\n");

        Assert.Equal("a\u001Bb", doc["e"].Get<string>());
        Assert.Equal("A", doc["x"].Get<string>());
    }

    [Fact]
    public void AcceptsEscapedQuotesAndBackslashesAtContentEdges()
    {
        using var doc = TomlDocument.Parse("a = \"\\\"x\\\"\"\nb = \"c:\\\\path\"\nc = \"x\\\"\"\n");

        Assert.Equal("\"x\"", doc["a"].Get<string>());
        Assert.Equal("c:\\path", doc["b"].Get<string>());
        Assert.Equal("x\"", doc["c"].Get<string>());
    }

    [Fact]
    public void AcceptsQuotedKeyWithEscape()
    {
        using var doc = TomlDocument.Parse("\"a\\tb\" = 1\n");

        Assert.Equal(1L, doc["a\tb"].Get<long>());
    }

    // Tab is legal content in single-line strings; the scan must pass over it in both kinds.
    [Fact]
    public void AcceptsTabsInsideStrings()
    {
        using var doc = TomlDocument.Parse("a = \"x\ty\"\nb = 'x\ty'\n");

        Assert.Equal("x\ty", doc["a"].Get<string>());
        Assert.Equal("x\ty", doc["b"].Get<string>());
    }

    // Bytes >= 0x80 are transparent to the scan (UTF-8 is validated for the whole document
    // before lexing); they must not terminate or error a single-line string.
    [Fact]
    public void AcceptsNonAsciiContentInBothStringKinds()
    {
        using var doc = TomlDocument.Parse("a = \"h\u00E9llo\u4E2D\"\nb = 'h\u00E9llo\u4E2D'\n");

        Assert.Equal("h\u00E9llo\u4E2D", doc["a"].Get<string>());
        Assert.Equal("h\u00E9llo\u4E2D", doc["b"].Get<string>());
    }

    [Fact]
    public void AcceptsStringsInCrlfDocuments()
    {
        using var doc = TomlDocument.Parse("a = \"x\"\r\nb = 'y'\r\n");

        Assert.Equal("x", doc["a"].Get<string>());
        Assert.Equal("y", doc["b"].Get<string>());
    }

    // ------------------------------------------------------------------ control bytes

    [Theory]
    [InlineData("\u0001")]
    [InlineData("\u0007")]
    [InlineData("\u000B")]
    [InlineData("\u000C")]
    [InlineData("\u001F")]
    [InlineData("\u007F")]
    public void RejectsControlBytesInBasicStringAtExactOffset(string control)
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse($"a = \"x{control}y\"\n"));

        Assert.Equal(TomlErrorCode.InvalidString, ex.Code);
        Assert.Equal(6, ex.ByteOffset);
        Assert.Equal(1, ex.ByteLength);
    }

    [Theory]
    [InlineData("\u0001")]
    [InlineData("\u0007")]
    [InlineData("\u000B")]
    [InlineData("\u000C")]
    [InlineData("\u001F")]
    [InlineData("\u007F")]
    public void RejectsControlBytesInLiteralStringAtExactOffset(string control)
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse($"a = 'x{control}y'\n"));

        Assert.Equal(TomlErrorCode.InvalidString, ex.Code);
        Assert.Equal(6, ex.ByteOffset);
        Assert.Equal(1, ex.ByteLength);
    }

    [Fact]
    public void ControlErrorCarriesLineAndColumn()
    {
        // The control byte sits at byte offset 6, the 7th code point of line 1.
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse("a = \"x\u0001y\"\n"));

        Assert.Equal(1, ex.Line);
        Assert.Equal(7, ex.Column);
    }

    // ------------------------------------------------------------------ newlines

    [Theory]
    [InlineData("\n")]
    [InlineData("\r")]
    [InlineData("\r\n")]
    public void RejectsNewlinesInSingleLineBasicStringAtExactOffset(string newline)
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse($"a = \"x{newline}y\"\n"));

        Assert.Equal(TomlErrorCode.InvalidString, ex.Code);
        Assert.Equal(6, ex.ByteOffset);
        Assert.Equal(1, ex.ByteLength);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r")]
    [InlineData("\r\n")]
    public void RejectsNewlinesInSingleLineLiteralStringAtExactOffset(string newline)
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse($"a = 'x{newline}y'\n"));

        Assert.Equal(TomlErrorCode.InvalidString, ex.Code);
        Assert.Equal(6, ex.ByteOffset);
        Assert.Equal(1, ex.ByteLength);
    }

    // ------------------------------------------------------------------ missing closing quote

    [Theory]
    [InlineData("a = \"abc", 8)]
    [InlineData("a = \"ab\tc", 9)]
    [InlineData("a = 'abc", 8)]
    [InlineData("a = 'ab\tc", 9)]
    public void RejectsMissingClosingQuoteAtEofOffset(string toml, int expectedOffset)
    {
        // Without any special byte before EOF the scan walks to the very end; the error
        // offset must be exactly the document length (tab content passes through first).
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(toml));

        Assert.Equal(TomlErrorCode.UnexpectedEof, ex.Code);
        Assert.Equal(expectedOffset, ex.ByteOffset);
        Assert.Equal(toml.Length, ex.ByteOffset); // all inputs here are pure ASCII
        Assert.Equal(0, ex.ByteLength);
    }

    [Theory]
    [InlineData("a = \"abc\n", 8)]
    [InlineData("a = 'abc\n", 8)]
    public void RejectsNewlineInsteadOfClosingQuoteAtNewlineOffset(string toml, int expectedOffset)
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(toml));

        Assert.Equal(TomlErrorCode.InvalidString, ex.Code);
        Assert.Equal(expectedOffset, ex.ByteOffset);
        Assert.Equal(1, ex.ByteLength);
    }

    // ------------------------------------------------------------------ escape errors

    [Fact]
    public void RejectsInvalidEscapeAtEscapeCharOffset()
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse("a = \"\\q\"\n"));

        Assert.Equal(TomlErrorCode.InvalidEscape, ex.Code);
        Assert.Equal(6, ex.ByteOffset); // the 'q' after the backslash
        Assert.Equal(1, ex.ByteLength);
    }

    [Fact]
    public void RejectsUnicodeEscapeWithNonHexDigit()
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse("a = \"\\uZZZZ\"\n"));

        Assert.Equal(TomlErrorCode.InvalidEscape, ex.Code);
        Assert.Equal(6, ex.ByteOffset); // the 'u'
        Assert.Equal(2, ex.ByteLength);
    }

    [Fact]
    public void RejectsSurrogateUnicodeEscape()
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse("a = \"\\uD800\"\n"));

        Assert.Equal(TomlErrorCode.InvalidEscape, ex.Code);
        Assert.Equal(6, ex.ByteOffset);
        Assert.Equal(2, ex.ByteLength);
    }

    [Fact]
    public void RejectsOutOfRangeLongUnicodeEscape()
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse("a = \"\\U00110000\"\n"));

        Assert.Equal(TomlErrorCode.InvalidEscape, ex.Code);
        Assert.Equal(6, ex.ByteOffset);
        Assert.Equal(2, ex.ByteLength);
    }

    [Fact]
    public void RejectsUnterminatedEscapeAtEofOffset()
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse("a = \"x\\"));

        Assert.Equal(TomlErrorCode.UnexpectedEof, ex.Code);
        Assert.Equal(7, ex.ByteOffset);
        Assert.Equal(0, ex.ByteLength);
    }

    // ------------------------------------------------------------------ multiline basic

    [Fact]
    public void AcceptsMultilineBasicWithOpeningNewlineTrim()
    {
        using var doc = TomlDocument.Parse("a = \"\"\"\nline\n\"\"\"\n");
        Assert.Equal("line\n", doc["a"].Get<string>());

        using var crlf = TomlDocument.Parse("a = \"\"\"\r\nx\r\n\"\"\"\n");
        Assert.Equal("x\r\n", crlf["a"].Get<string>());
    }

    [Theory]
    [InlineData("a = \"\"\"x\"\"\"\n", "x")]
    [InlineData("a = \"\"\"x\"\"\"\"\n", "x\"")]
    [InlineData("a = \"\"\"x\"\"\"\"\"\n", "x\"\"")]
    public void AcceptsMultilineBasicClosingQuoteRuns(string toml, string expected)
    {
        // 3/4/5 consecutive closing quotes are legal; only 6+ is an error.
        using var doc = TomlDocument.Parse(toml);

        Assert.Equal(expected, doc["a"].Get<string>());
    }

    [Fact]
    public void AcceptsMultilineBasicEscapesAndLineContinuation()
    {
        using var doc = TomlDocument.Parse("a = \"\"\"x\\\"y\"\"\"\n");
        Assert.Equal("x\"y", doc["a"].Get<string>());

        using var continuation = TomlDocument.Parse("a = \"\"\"x\\\n  y\"\"\"\n");
        Assert.Equal("xy", continuation["a"].Get<string>());
    }

    [Fact]
    public void RejectsTooManyQuotesInMultilineBasic()
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse("a = \"\"\"x\"\"\"\"\"\"\n"));

        Assert.Equal(TomlErrorCode.InvalidString, ex.Code);
        Assert.Equal(8, ex.ByteOffset);
        Assert.Equal(6, ex.ByteLength);
    }

    [Fact]
    public void RejectsUnterminatedMultilineBasicAtEofOffset()
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse("a = \"\"\"abc\n"));

        Assert.Equal(TomlErrorCode.UnexpectedEof, ex.Code);
        Assert.Equal(11, ex.ByteOffset);
        Assert.Equal(0, ex.ByteLength);
    }

    [Fact]
    public void RejectsSingleExtraQuoteAfterMultilineOpener()
    {
        // """" selects the multiline opener plus one lone quote: unterminated.
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse("a = \"\"\"\"\n"));

        Assert.Equal(TomlErrorCode.UnexpectedEof, ex.Code);
        Assert.Equal(9, ex.ByteOffset);
        Assert.Equal(0, ex.ByteLength);
    }

    // ------------------------------------------------------------------ multiline literal

    [Fact]
    public void AcceptsMultilineLiteralWithOpeningNewlineTrim()
    {
        using var doc = TomlDocument.Parse("a = '''\nline\n'''\n");

        Assert.Equal("line\n", doc["a"].Get<string>());
    }

    [Fact]
    public void AcceptsSingleQuoteInsideMultilineLiteral()
    {
        using var doc = TomlDocument.Parse("a = '''it's'''\n");

        Assert.Equal("it's", doc["a"].Get<string>());
    }

    [Fact]
    public void RejectsTooManyQuotesInMultilineLiteral()
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse("a = '''x''''''\n"));

        Assert.Equal(TomlErrorCode.InvalidString, ex.Code);
        Assert.Equal(8, ex.ByteOffset);
        Assert.Equal(6, ex.ByteLength);
    }

    // ------------------------------------------------------------------ key position

    [Theory]
    [InlineData("\"\"\"a\"\"\" = 1\n", 0, 3)]
    [InlineData("'''a''' = 1\n", 0, 3)]
    public void RejectsMultilineDelimiterInKeyPosition(string toml, int expectedOffset, int expectedLength)
    {
        // Keys scan strings with allowMultiline: false; the delimiter run is rejected as a
        // whole (offset 0, length 3), not misinterpreted as a single-line string.
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(toml));

        Assert.Equal(TomlErrorCode.InvalidString, ex.Code);
        Assert.Equal(expectedOffset, ex.ByteOffset);
        Assert.Equal(expectedLength, ex.ByteLength);
    }

    // ------------------------------------------------------------------ UTF-8 precedence

    [Fact]
    public void RejectsInvalidUtf8InsideStringAtParseEntry()
    {
        // Whole-document UTF-8 validation runs at parse entry, before the lexer, so a bad
        // byte inside a string must surface as InvalidUtf8, never as a string error.
        byte[] invalid = { (byte)'a', (byte)' ', (byte)'=', (byte)' ', (byte)'"', (byte)'x', 0xFF, (byte)'"', (byte)'\n' };
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(invalid));

        Assert.Equal(TomlErrorCode.InvalidUtf8, ex.Code);
        Assert.Equal(6, ex.ByteOffset);

        // ED A0 80 has well-formed sequence shape but encodes a lone surrogate.
        byte[] surrogate = { (byte)'a', (byte)' ', (byte)'=', (byte)' ', (byte)'"', 0xED, 0xA0, 0x80, (byte)'"', (byte)'\n' };
        var ex2 = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(surrogate));

        Assert.Equal(TomlErrorCode.InvalidUtf8, ex2.Code);
        Assert.Equal(5, ex2.ByteOffset);
    }

    // ------------------------------------------------------------------
    // A1 lockstep contract: every one of the four value-string scan paths
    // (single-line basic / literal, multi-line basic / literal) either throws
    // TomlSyntaxException or returns BodyValidated == true. BodyValidated == false
    // is reserved for non-string bodies (bare keys). The parser relies on this to
    // skip the second validation walk (guarded by a Debug.Assert there), so these
    // direct probes pin the contract against future fast paths that might forget
    // to set the flag on an accepted string.
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("basic", "\"hello \\t world \\u00e9\"")]
    [InlineData("basic-empty", "\"\"")]
    [InlineData("basic-escaped-quote", "\"a \\\" b\"")]
    [InlineData("literal", "'plain \\ literal'")]
    [InlineData("literal-empty", "''")]
    public void AcceptedSingleLineStrings_AreBodyValidated(string label, string token)
    {
        bool isBasic = label.StartsWith("basic", StringComparison.Ordinal);
        byte[] source = System.Text.Encoding.UTF8.GetBytes(token);
        var lexer = new TomlLexer(source, TomlVersion.Latest);

        var body = isBasic ? lexer.ScanBasicString(allowMultiline: false) : lexer.ScanLiteralString(allowMultiline: false);

        Assert.True(body.BodyValidated, $"{label}: accepted string must be BodyValidated (lockstep contract).");
    }

    [Theory]
    [InlineData("\"\"\"\nmulti \\u00e9 line \"\"\"")]
    [InlineData("\"\"\"line continuation \\\n   joined\"\"\"")]
    [InlineData("'''plain multi\nline'''")]
    public void AcceptedMultilineStrings_AreBodyValidated(string token)
    {
        byte[] source = System.Text.Encoding.UTF8.GetBytes(token);
        var lexer = new TomlLexer(source, TomlVersion.Latest);
        bool isBasic = token[0] == '"';

        var body = isBasic ? lexer.ScanMultilineBasic() : lexer.ScanMultilineLiteral();

        Assert.True(body.BodyValidated, $"Multiline {(isBasic ? "basic" : "literal")} scan accepted the token but left BodyValidated == false.");
    }

    [Fact]
    public void RejectedStrings_ThrowRatherThanReturnUnvalidated()
    {
        // Invalid escapes / control bytes must throw — never return a token with
        // BodyValidated == false that a consumer could silently accept. (TomlLexer is a
        // ref struct, so the throws are asserted with try/catch instead of Assert.Throws.)
        byte[] badEscape = System.Text.Encoding.UTF8.GetBytes("\"bad \\q escape\"");
        var lexer1 = new TomlLexer(badEscape, TomlVersion.Latest);
        var threw1 = false;

        try
        {
            _ = lexer1.ScanBasicString(allowMultiline: false);
        }
        catch (TomlSyntaxException)
        {
            threw1 = true;
        }

        Assert.True(threw1, "Invalid escape must throw.");

        byte[] controlByte = { (byte)'"', (byte)'a', 0x01, (byte)'"' };
        var lexer2 = new TomlLexer(controlByte, TomlVersion.Latest);
        var threw2 = false;

        try
        {
            _ = lexer2.ScanBasicString(allowMultiline: false);
        }
        catch (TomlSyntaxException)
        {
            threw2 = true;
        }

        Assert.True(threw2, "Control byte inside a basic string must throw.");
    }
}
