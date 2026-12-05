using System.Text;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Parse acceptance and rejection. Valid cases cover every value type, containers, the
/// dotted/quoted key forms, TOML 1.1 additions and the encodings that matter for lossless
/// round-tripping (BOM, CRLF, non-ASCII comments). Invalid cases pin the error code
/// so regressions show up as a wrong code, not only as a wrong exception type.
/// </summary>
public class ParseTests
{
    // ------------------------------------------------------------------
    // Valid input
    // ------------------------------------------------------------------

    [Fact]
    public void ParsesAllScalarKinds()
    {
        using var doc = TomlDocument.Parse(
            "s = \"text\"\n" +
            "i = 42\n" +
            "f = 1.5\n" +
            "b = true\n" +
            "d = 1979-05-27\n");

        Assert.Equal(TomlKind.String, doc["s"].Kind);
        Assert.Equal(TomlKind.Integer, doc["i"].Kind);
        Assert.Equal(TomlKind.Float, doc["f"].Kind);
        Assert.Equal(TomlKind.Boolean, doc["b"].Kind);
        Assert.Equal(TomlKind.LocalDate, doc["d"].Kind);

        Assert.Equal("text", doc["s"].Get<string>());
        Assert.Equal(42L, doc["i"].Get<long>());
        Assert.Equal(1.5, doc["f"].Get<double>());
        Assert.True(doc["b"].Get<bool>());
        Assert.Equal("1979-05-27", doc["d"].GetDateTimeRaw());
    }

    [Fact]
    public void ParsesArraysOfMixedTypes()
    {
        using var doc = TomlDocument.Parse(
            "arr = [1, \"x\", true, 1.5, 1979-05-27, [2], {k = 3}]\n");

        var arr = doc["arr"];
        Assert.Equal(TomlKind.Array, arr.Kind);
        Assert.Equal(7, arr.Count);

        Assert.Equal(TomlKind.Integer, arr[0].Kind);
        Assert.Equal(1L, arr[0].Get<long>());
        Assert.Equal("x", arr[1].Get<string>());
        Assert.True(arr[2].Get<bool>());
        Assert.Equal(1.5, arr[3].Get<double>());
        Assert.Equal("1979-05-27", arr[4].GetDateTimeRaw());
        Assert.Equal(TomlKind.Array, arr[5].Kind);
        Assert.Equal(2L, arr[5][0].Get<long>());
        Assert.Equal(TomlKind.InlineTable, arr[6].Kind);
        Assert.Equal("{k = 3}", TestUtil.Str(arr[6].RawUtf8.ToArray()));
    }

    [Fact]
    public void ParsesArrayWithCommentsNewlinesAndTrailingComma()
    {
        using var doc = TomlDocument.Parse(
            "a = [\n" +
            "  1, # one\n" +
            "  2,\n" +
            "]\n");

        Assert.Equal(2, doc["a"].Count);
        Assert.Equal(2L, doc["a"][1].Get<long>());
    }

    [Fact]
    public void ParsesArrayElementsContainingCommasAndBrackets()
    {
        using var doc = TomlDocument.Parse("a = [\"x,y\", \"z]\"]\n");

        Assert.Equal(2, doc["a"].Count);
        Assert.Equal("x,y", doc["a"][0].Get<string>());
        Assert.Equal("z]", doc["a"][1].Get<string>());
    }

    [Fact]
    public void ParsesEmptyArray()
    {
        using var doc = TomlDocument.Parse("a = []\n");
        Assert.Equal(0, doc["a"].Count);
    }

    [Fact]
    public void ParsesNestedArrayIndexing()
    {
        using var doc = TomlDocument.Parse("a = [[1, 2], [3, 4]]\n");
        Assert.Equal(3L, doc["a"][1][0].Get<long>());
    }

    [Fact]
    public void ParsesInlineTables_IncludingEmptyNestedAndTrailingComma()
    {
        using var doc = TomlDocument.Parse(
            "a = {}\n" +
            "b = { x = 1, }\n" +
            "c = { d = { e = 2 } }\n");

        Assert.Equal(TomlKind.InlineTable, doc["a"].Kind);
        Assert.Equal(1L, doc["b"]["x"].Get<long>());
        Assert.Equal(2L, doc["c"]["d"]["e"].Get<long>());
    }

    [Fact]
    public void ParsesMultilineInlineTable()
    {
        using var doc = TomlDocument.Parse("a = {\n  x = 1,\n  y = 2,\n}\n");
        Assert.Equal(2L, doc["a"]["y"].Get<long>());
    }

    [Fact]
    public void ParsesArrayOfTables_AndSectionReturnsLastElement()
    {
        using var doc = TomlDocument.Parse("[[t]]\nn = \"a\"\n[[t]]\nn = \"b\"\n");

        Assert.Equal(TomlKind.ArrayOfTables, doc["t"].Kind);
        Assert.Equal("b", doc["t"]["n"].Get<string>());
    }

    [Fact]
    public void ParsesNestedArrayOfTables()
    {
        using var doc = TomlDocument.Parse("[[a.b]]\nx = 1\n[[a.b]]\nx = 2\n");
        Assert.Equal(2L, doc["a"]["b"]["x"].Get<long>());
    }

    [Fact]
    public void ParsesTableHeaders_AndNestedTables()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n\n[t.u]\ny = 2\n\n[t.v]\nz = 3\n");

        Assert.Equal(1L, doc["t"]["x"].Get<long>());
        Assert.Equal(2L, doc["t"]["u"]["y"].Get<long>());
        Assert.Equal(3L, doc["t"]["v"]["z"].Get<long>());
    }

    [Fact]
    public void ParsesDottedKeys()
    {
        using var doc = TomlDocument.Parse("a.b.c = 1\na.b.d = 2\n");

        Assert.Equal(1L, doc["a"]["b"]["c"].Get<long>());
        Assert.Equal(2L, doc["a"]["b"]["d"].Get<long>());
        Assert.Equal(2L, doc["a"]["b"]["d"].Get<long>());
    }

    [Fact]
    public void ParsesQuotedKeys_AsSingleSegments()
    {
        using var doc = TomlDocument.Parse("\"plain.key\" = 3\n[\"b.c\"]\ny = 2\n");

        Assert.Equal(3L, doc["plain.key"].Get<long>());
        Assert.Equal(2L, doc["b.c"]["y"].Get<int>());

        // The dot is part of the key, so it is not a two-segment path.
        Assert.False(doc["b"]["c"].Exists);
        Assert.False(doc["plain"]["key"].Exists);
    }

    [Fact]
    public void ParsesLiteralQuotedSectionKeys()
    {
        using var doc = TomlDocument.Parse("['a.b']\nx = 1\n");
        Assert.Equal(1L, doc["a.b"]["x"].Get<long>());
    }

    [Fact]
    public void ParsesEmptyQuotedKey()
    {
        using var doc = TomlDocument.Parse("\"\" = 1\n");
        Assert.Equal(1L, doc[""].Get<long>());
    }

    [Fact]
    public void ParsesBasicLiteralAndMultilineStrings()
    {
        using var doc = TomlDocument.Parse(
            "a = 'lit\\n'\n" +
            "b = \"esc\\n\"\n" +
            "c = '''\nml\n'''\n" +
            "d = \"\"\"\nml2 \\u00e9\"\"\"\n");

        Assert.Equal("lit\\n", doc["a"].Get<string>());
        Assert.Equal("esc\n", doc["b"].Get<string>());
        Assert.Equal("ml\n", doc["c"].Get<string>());
        Assert.Equal("ml2 é", doc["d"].Get<string>());
    }

    [Fact]
    public void ParsesToml11Escapes()
    {
        using var doc = TomlDocument.Parse("a = \"\\x41\\e\\u00e9\\U0001F600\"\n");

        string value = doc["a"].Get<string>();
        Assert.Equal("A", value[0].ToString());
        Assert.Equal(0x1B, (int)value[1]);
        Assert.Equal('é', value[2]);
        Assert.Equal(char.ConvertFromUtf32(0x1F600), value.Substring(3));
    }

    [Fact]
    public void ParsesIntegerRadixesAndUnderscores()
    {
        using var doc = TomlDocument.Parse(
            "a = 0xDEADBEEF\n" +
            "b = 0o755\n" +
            "c = 0b1010\n" +
            "d = 1_000_000\n" +
            "e = -9223372036854775808\n");

        Assert.Equal(0xDEADBEEF, doc["a"].Get<long>());
        Assert.Equal(493L, doc["b"].Get<long>());
        Assert.Equal(10L, doc["c"].Get<long>());
        Assert.Equal(1_000_000L, doc["d"].Get<long>());
        Assert.Equal(long.MinValue, doc["e"].Get<long>());
    }

    [Fact]
    public void ParsesFloatsIncludingSpecialValues()
    {
        using var doc = TomlDocument.Parse(
            "a = inf\nb = -inf\nc = nan\nd = 3.14\ne = 1e10\nf = -0.0\n");

        Assert.True(double.IsPositiveInfinity(doc["a"].Get<double>()));
        Assert.True(double.IsNegativeInfinity(doc["b"].Get<double>()));
        Assert.True(double.IsNaN(doc["c"].Get<double>()));
        Assert.Equal(3.14, doc["d"].Get<double>(), 12);
        Assert.Equal(1e10, doc["e"].Get<double>());
        Assert.Equal(
            BitConverter.DoubleToInt64Bits(-0.0),
            BitConverter.DoubleToInt64Bits(doc["f"].Get<double>()));
    }

    [Fact]
    public void ParsesAllFourDateTimeKinds()
    {
        using var doc = TomlDocument.Parse(
            "odt = 1979-05-27T07:32:00Z\n" +
            "ldt = 1979-05-27T07:32:00.999999\n" +
            "ld = 1979-05-27\n" +
            "lt = 07:32:00\n" +
            "lt2 = 07:32\n");

        Assert.Equal(TomlKind.OffsetDateTime, doc["odt"].Kind);
        Assert.Equal(TomlKind.LocalDateTime, doc["ldt"].Kind);
        Assert.Equal(TomlKind.LocalDate, doc["ld"].Kind);
        Assert.Equal(TomlKind.LocalTime, doc["lt"].Kind);
        Assert.Equal(TomlKind.LocalTime, doc["lt2"].Kind);

        Assert.Equal("1979-05-27T07:32:00Z", doc["odt"].GetDateTimeRaw());
        Assert.Equal("1979-05-27T07:32:00.999999", doc["ldt"].GetDateTimeRaw());
        Assert.Equal("1979-05-27", doc["ld"].GetDateTimeRaw());
        Assert.Equal("07:32:00", doc["lt"].GetDateTimeRaw());
        Assert.Equal("07:32", doc["lt2"].GetDateTimeRaw());
    }

    [Fact]
    public void ParsesDateTimeWithSpaceSeparatorAndOffset()
    {
        using var doc = TomlDocument.Parse(
            "a = 1979-05-27 07:32:00Z\n" +
            "b = 1979-05-27T07:32:00+05:30\n");

        Assert.Equal(TomlKind.OffsetDateTime, doc["a"].Kind);
        Assert.Equal("1979-05-27 07:32:00Z", doc["a"].GetDateTimeRaw());
        Assert.Equal("1979-05-27T07:32:00+05:30", doc["b"].GetDateTimeRaw());
    }

    [Fact]
    public void ParsesChineseCommentsAndIndentation()
    {
        using var doc = TomlDocument.Parse(
            "# 用户配置\n" +
            "  theme = \"dark\"  # 用户主题\n" +
            "\ta = 1\n");

        Assert.Equal("dark", doc["theme"].Get<string>());
        Assert.Equal(1L, doc["a"].Get<long>());
    }

    [Fact]
    public void ParsesCrlfDocument()
    {
        using var doc = TomlDocument.Parse("# 中文\r\na = 1\r\n[t]\r\nb = 2\r\n");

        Assert.Equal(1L, doc["a"].Get<long>());
        Assert.Equal(2L, doc["t"]["b"].Get<long>());
    }

    [Fact]
    public void ParsesBomDocument()
    {
        using var doc = TomlDocument.Parse(TestUtil.WithBom("a = 1\n[t]\nb = \"x\"\n"));

        Assert.Equal(1L, doc["a"].Get<long>());
        Assert.Equal("x", doc["t"]["b"].Get<string>());
    }

    [Fact]
    public void ParsesEmptyAndCommentOnlyDocuments()
    {
        using (var empty = TomlDocument.Parse(""))
        {
            Assert.Empty(empty.ToUtf8Bytes());
        }

        using (var comments = TomlDocument.Parse("# only\n"))
        {
            Assert.Equal(7, comments.ToUtf8Bytes().Length);
        }

        using (var bomOnly = TomlDocument.Parse(new byte[] { 0xEF, 0xBB, 0xBF }))
        {
            Assert.Equal(3, bomOnly.ToUtf8Bytes().Length);
        }
    }

    [Fact]
    public void KeysAreCaseSensitiveAndCasePreserving()
    {
        using var doc = TomlDocument.Parse("A = 1\na = 2\n");
        Assert.Equal(1L, doc["A"].Get<long>());
        Assert.Equal(2L, doc["a"].Get<long>());
    }

    [Fact]
    public void UnicodeKeysAreNotNormalized()
    {
        // U+00E9 versus U+0065 U+0301: canonically equivalent, byte-wise different keys.
        using var doc = TomlDocument.Parse("\"\u00e9\" = 1\n\"e\u0301\" = 2\n");

        Assert.Equal(1L, doc["\u00e9"].Get<long>());
        Assert.Equal(2L, doc["e\u0301"].Get<long>());
        Assert.Equal(2, doc.Root.Count);
    }

    [Fact]
    public void ParseCopiesInputBuffer()
    {
        byte[] buffer = TestUtil.Utf8("a = 1\n");
        using var doc = TomlDocument.Parse(buffer);

        Array.Clear(buffer);
        Assert.Equal(1L, doc["a"].Get<long>());
    }

    [Fact]
    public void ParseStringRejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => TomlDocument.Parse((string)null!));
    }

    // ------------------------------------------------------------------
    // Invalid input
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("a = 1\na = 2\n", TomlErrorCode.DuplicateKey)]
    [InlineData("a = 1\n\"a\" = 2\n", TomlErrorCode.DuplicateKey)]
    [InlineData("[a]\nx = 1\n[a]\ny = 2\n", TomlErrorCode.InvalidTableRedefinition)]
    [InlineData("a.b = 1\n[a]\n", TomlErrorCode.InvalidTableRedefinition)]
    [InlineData("[[a]]\nx = 1\n[a]\ny = 2\n", TomlErrorCode.InvalidTableRedefinition)]
    [InlineData("a = { b = 1 }\na.c = 2\n", TomlErrorCode.InlineTableExtension)]
    [InlineData("a = { b = 1 }\n[a.c]\nx = 2\n", TomlErrorCode.InlineTableExtension)]
    [InlineData("a = []\n[a]\n", TomlErrorCode.InvalidTableRedefinition)]
    public void RejectsDuplicateAndRedefinedKeys(string toml, TomlErrorCode expectedCode)
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(toml));
        Assert.Equal(expectedCode, ex.Code);
    }

    [Fact]
    public void AcceptsHeaderThatDefinesAnOtherwiseImplicitTable()
    {
        // [a.b] creates the implicit parent a; a later [a] is legal.
        using var doc = TomlDocument.Parse("[a.b]\nx = 1\n[a]\ny = 2\n");

        Assert.Equal(1L, doc["a"]["b"]["x"].Get<long>());
        Assert.Equal(2L, doc["a"]["y"].Get<long>());
    }

    [Fact]
    public void AcceptsMultipleArrayOfTableElements()
    {
        using var doc = TomlDocument.Parse("[[a]]\nx = 1\n[[a]]\ny = 2\n");
        Assert.Equal(2L, doc["a"]["y"].Get<long>());
    }

    [Theory]
    [InlineData("a = null\n", TomlErrorCode.InvalidNumber)]
    [InlineData("a = \"x\u0001y\"\n", TomlErrorCode.InvalidString)]
    [InlineData("a = 'x\u0001y'\n", TomlErrorCode.InvalidString)]
    [InlineData("# x\u0001y\na = 1\n", TomlErrorCode.InvalidToken)]
    [InlineData("a = \"abc\n", TomlErrorCode.InvalidString)]
    [InlineData("a = 'abc\n", TomlErrorCode.InvalidString)]
    [InlineData("a = \"\\q\"\n", TomlErrorCode.InvalidEscape)]
    [InlineData("a = 1 b\n", TomlErrorCode.UnexpectedToken)]
    [InlineData("a = 1\rb = 2\n", TomlErrorCode.InvalidToken)]
    public void RejectsMalformedTokens(string toml, TomlErrorCode expectedCode)
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(toml));
        Assert.Equal(expectedCode, ex.Code);
    }

    [Fact]
    public void RejectsUnterminatedMultilineString()
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse("a = \"\"\"abc\n"));
        Assert.Contains(
            ex.Code,
            new[] { TomlErrorCode.UnexpectedEof, TomlErrorCode.InvalidString });
    }

    [Fact]
    public void RejectsNulByteOutsideString()
    {
        Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse("a = 1\n\0\n"));
    }

    [Theory]
    [InlineData("2020-13-01")]
    [InlineData("2020-01-32")]
    [InlineData("2020-02-30")]
    [InlineData("2021-02-29")]
    [InlineData("24:00:00")]
    [InlineData("12:60:00")]
    public void RejectsInvalidDateTimeComponents(string value)
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse($"x = {value}\n"));
        Assert.Equal(TomlErrorCode.InvalidDateTime, ex.Code);
    }

    [Fact]
    public void AcceptsLeapDayInLeapYear()
    {
        using var doc = TomlDocument.Parse("x = 2020-02-29\n");
        Assert.Equal("2020-02-29", doc["x"].GetDateTimeRaw());
    }

    [Fact]
    public void RejectsInvalidUtf8ByteSequences()
    {
        // 0xFF can never start a UTF-8 sequence.
        byte[] invalid = { (byte)'a', (byte)' ', (byte)'=', (byte)' ', (byte)'"', 0xFF, (byte)'"', (byte)'\n' };
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(invalid));
        Assert.Equal(TomlErrorCode.InvalidUtf8, ex.Code);

        // ED A0 80 encodes a lone surrogate: well-formed byte shape, invalid UTF-8.
        byte[] surrogate = { (byte)'a', (byte)'=', (byte)'"', 0xED, 0xA0, 0x80, (byte)'"', (byte)'\n' };
        var ex2 = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(surrogate));
        Assert.Equal(TomlErrorCode.InvalidUtf8, ex2.Code);
    }

    [Fact]
    public void RejectsNonAsciiBareKeys()
    {
        // TOML 1.0/1.1 bare keys are ASCII only; non-ASCII keys must be quoted.
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse("é = 1\n"));
        Assert.Equal(TomlErrorCode.InvalidToken, ex.Code);
    }

    [Fact]
    public void SyntaxExceptionCarriesLineColumnAndOffset()
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse("a = 1\na = 2\n"));

        Assert.Equal(2, ex.Line);
        Assert.Equal(1, ex.Column);
        Assert.Equal(6, ex.ByteOffset);
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
    }

    [Fact]
    public void SyntaxExceptionColumnCountsCodePointsNotEmpty()
    {
        // Line 2 is "# 中文 \x01": five code points precede the control character, so the
        // column is 6 even though 中文 occupies six UTF-8 bytes.
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse("x = 1\n# 中文 \u0001\n"));

        Assert.Equal(2, ex.Line);
        Assert.Equal(6, ex.Column);
    }
}
