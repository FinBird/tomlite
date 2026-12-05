using System.Text;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Format-mode emission: indentation normalization with comment/lexeme preservation.
/// Semantic equivalence is asserted via Canonical output (deterministic re-encode) of the
/// original and the formatted document.
/// </summary>
public class FormatModeTests
{
    private static string Format(string toml, TomlFormatOptions? options = null)
        => TestUtil.Str(TomlDocument.Parse(toml).ToUtf8Bytes(TomlWriteMode.Format));

    private static void AssertSemanticEquality(string original, string formatted)
    {
        byte[] canonicalOriginal = TomlDocument.Parse(original).ToUtf8Bytes(TomlWriteMode.Canonical);
        byte[] canonicalFormatted = TomlDocument.Parse(formatted).ToUtf8Bytes(TomlWriteMode.Canonical);
        TestUtil.AssertBytesEqual(canonicalOriginal, canonicalFormatted);
    }

    [Fact]
    public void NormalizesIndentation_PreservesCommentsAndTrailingComment()
    {
        const string source =
            "# top comment\r\n" +
            "\r\n" +
            "[a]\r\n" +
            "    x = 1   # trailing\r\n" +
            "[b]\r\n" +
            "\ty = 2\r\n";

        const string expected =
            "# top comment\n" +
            "\n" +
            "[a]\n" +
            "  x = 1   # trailing\n" +
            "[b]\n" +
            "  y = 2\n";

        Assert.Equal(expected, Format(source));
        AssertSemanticEquality(source, Format(source));
    }

    [Fact]
    public void StandaloneCommentInsideTable_AlignsWithEntries()
    {
        const string source = "[a]\n# about x\n    x = 1\n";

        const string expected = "[a]\n  # about x\n  x = 1\n";

        Assert.Equal(expected, Format(source));
    }

    [Fact]
    public void RootKeysStayAtColumnZero()
    {
        Assert.Equal("a = 1\nb = 2\n", Format("  a = 1\n\tb = 2\n"));
    }

    [Fact]
    public void NestedHeaders_EntriesIndentByLogicalDepth()
    {
        const string source = "[a]\nx = 1\n\n[a.b]\ny = 2\n\n[a.b.c]\nz = 3\n";

        const string expected =
            "[a]\n" +
            "  x = 1\n" +
            "\n" +
            "[a.b]\n" +
            "    y = 2\n" +
            "\n" +
            "[a.b.c]\n" +
            "      z = 3\n";

        Assert.Equal(expected, Format(source));
    }

    [Fact]
    public void IndentTables_IndentsSubTablesByDepth()
    {
        const string source = "[a]\nx = 1\n\n[a.b]\ny = 2\n";

        var options = new TomlFormatOptions { IndentTables = true };
        const string expected =
            "[a]\n" +
            "  x = 1\n" +
            "\n" +
            "  [a.b]\n" +
            "    y = 2\n";

        Assert.Equal(expected, TestUtil.Str(
            TomlDocument.Parse(source).ToUtf8Bytes(TomlWriteMode.Format, options)));
    }

    [Fact]
    public void ArrayOfTables_HeadersAndEntries()
    {
        const string source =
            "# servers\n" +
            "[[s]]\n" +
            "  name = \"a\"\n" +
            "\n" +
            "[[s]]\n" +
            "  name = \"b\"\n";

        const string expected =
            "# servers\n" +
            "[[s]]\n" +
            "  name = \"a\"\n" +
            "\n" +
            "[[s]]\n" +
            "  name = \"b\"\n";

        Assert.Equal(expected, Format(source));
        AssertSemanticEquality(source, Format(source));
    }

    [Fact]
    public void DottedAssignmentsAndNestedArrayTables_KeepValuesAndComments()
    {
        const string source = """
            [fruit]
            apple.color = "red"
            age = 2 # belongs to fruit

            # first seed
            [[fruit.apple.seeds]]
            size = 1

            # second seed
            [[fruit.apple.seeds]]
            size = 2
            """;

        string formatted = Format(source);
        using var doc = TomlDocument.Parse(formatted);
        Assert.Equal(2L, doc["fruit"]["age"].Get<long>());
        Assert.Equal("red", doc["fruit"]["apple"]["color"].Get<string>());
        TomlNode seeds = doc["fruit"]["apple"]["seeds"];
        Assert.Equal(2, seeds.Count);
        Assert.Equal(1L, seeds[0]["size"].Get<long>());
        Assert.Equal(2L, seeds[1]["size"].Get<long>());
        Assert.Contains("age = 2 # belongs to fruit", formatted);
        Assert.Single(formatted.Split('\n'), line => line == "# first seed");
        Assert.Single(formatted.Split('\n'), line => line == "# second seed");
        Assert.Equal(formatted, Format(formatted));
    }

    [Fact]
    public void DottedKeysAndInlineTables_CopyVerbatim()
    {
        const string source = "a.b = 1\na.c = { x = 2, y = [3, 4] }\n";

        Assert.Equal(source, Format(source));
        AssertSemanticEquality(source, Format(source));
    }

    [Fact]
    public void MultiLineString_ContentPreserved()
    {
        const string source = "s = \"\"\"\n  keep   this\n\"\"\"\n";

        Assert.Equal(source, Format(source));
        AssertSemanticEquality(source, Format(source));
    }

    [Fact]
    public void ValueLexemesKeepTheirSpelling()
    {
        const string source = "hex = 0x1F\nbig = 1_000\nf = 1.50e2\n";

        Assert.Equal(source, Format(source));
        AssertSemanticEquality(source, Format(source));
    }

    [Fact]
    public void FormattingIsIdempotent()
    {
        const string source =
            "# lead\n" +
            "[conf]\n" +
            "\tdeep = { a = 1, b = [10, 20] }   # inline\n" +
            "\n" +
            "[[items]]\n" +
            "    n = 1\n" +
            "[[items]]\n" +
            "    n = 2\n";

        string once = Format(source);
        string twice = TestUtil.Str(TomlDocument.Parse(once).ToUtf8Bytes(TomlWriteMode.Format));

        Assert.Equal(once, twice);
    }

    [Fact]
    public void BomIsPreserved()
    {
        byte[] source = TestUtil.WithBom("a = 1\n");
        using var doc = TomlDocument.Parse(source);

        byte[] formatted = doc.ToUtf8Bytes(TomlWriteMode.Format);

        Assert.Equal(0xEF, formatted[0]);
        Assert.Equal(0xBB, formatted[1]);
        Assert.Equal(0xBF, formatted[2]);
        Assert.Equal("a = 1\n", TestUtil.Str(formatted[3..]));
    }

    [Fact]
    public void EmptyDocument_FormatsToEmpty()
    {
        using var doc = TomlDocument.Create();

        Assert.Equal(string.Empty, TestUtil.Str(doc.ToUtf8Bytes(TomlWriteMode.Format)));
    }

    [Fact]
    public void ToTomlString_Format_MatchesToUtf8Bytes()
    {
        using var doc = TomlDocument.Parse("[a]\n  x = 1\n");

        Assert.Equal(
            TestUtil.Str(doc.ToUtf8Bytes(TomlWriteMode.Format)),
            doc.ToTomlString(TomlWriteMode.Format));
    }

    [Fact]
    public void SaveWithFormatOptions_WritesFormattedBytes()
    {
        string path = Path.Combine(Path.GetTempPath(), $"tomlite-format-{Guid.NewGuid():N}.toml");
        try
        {
            using var doc = TomlDocument.Parse("[a]\n    x = 1\n");

            doc.SaveAtomic(path, new TomlSaveOptions
            {
                Mode = TomlWriteMode.Format,
                ConflictPolicy = TomlConflictPolicy.Overwrite,
                FormatOptions = new TomlFormatOptions { IndentStyle = TomlIndentStyle.Tab },
            });

            Assert.Equal("[a]\n\tx = 1\n", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SaveFormat_TargetVersion10_With11Syntax_ThrowsSaveException()
    {
        using var doc = TomlDocument.Parse("s = \"\\e\"\n"); // \e is TOML 1.1-only

        var ex = Assert.Throws<TomlSaveException>(() => doc.SaveAtomic(
            Path.Combine(Path.GetTempPath(), $"tomlite-format-gate-{Guid.NewGuid():N}.toml"),
            new TomlSaveOptions
            {
                Mode = TomlWriteMode.Format,
                ConflictPolicy = TomlConflictPolicy.Overwrite,
                Version = TomlVersion.V1_0,
            }));
        Assert.Contains("formatted output", ex.Message);
    }

    [Fact]
    public void InvalidFormatOptions_AreRejected()
    {
        using var doc = TomlDocument.Parse("a = 1\n");

        Assert.Throws<ArgumentOutOfRangeException>(() => doc.ToUtf8Bytes(
            TomlWriteMode.Format,
            new TomlFormatOptions { IndentSize = 9 }));

        Assert.Throws<ArgumentOutOfRangeException>(() => doc.SaveAtomic(
            Path.Combine(Path.GetTempPath(), $"tomlite-format-opt-{Guid.NewGuid():N}.toml"),
            new TomlSaveOptions
            {
                Mode = TomlWriteMode.Format,
                ConflictPolicy = TomlConflictPolicy.Overwrite,
                FormatOptions = new TomlFormatOptions { IndentSize = -1 },
            }));
    }

    [Fact]
    public void TabIndentStyle_OneTabPerLevel()
    {
        const string source = "[a]\nx = 1\n\n[a.b]\ny = 2\n";

        var options = new TomlFormatOptions { IndentStyle = TomlIndentStyle.Tab };
        const string expected = "[a]\n\tx = 1\n\n[a.b]\n\t\ty = 2\n";

        Assert.Equal(expected, TestUtil.Str(
            TomlDocument.Parse(source).ToUtf8Bytes(TomlWriteMode.Format, options)));
    }

    [Fact]
    public void ZeroSpaceIndentSize_DoesNotIndentHeadersEntriesOrComments()
    {
        using var doc = TomlDocument.Parse(" [a.b]\n  # comment\n   x = 1\n");
        var options = new TomlFormatOptions { IndentSize = 0, IndentTables = true };

        Assert.Equal("[a.b]\n# comment\nx = 1\n", doc.ToTomlString(TomlWriteMode.Format, options));
    }

    [Fact]
    public void IndentEntriesFalse_FlatLayout()
    {
        const string source = "[a]\n  x = 1\n";

        var options = new TomlFormatOptions { IndentEntries = false };
        const string expected = "[a]\nx = 1\n";

        Assert.Equal(expected, TestUtil.Str(
            TomlDocument.Parse(source).ToUtf8Bytes(TomlWriteMode.Format, options)));
    }

    [Fact]
    public void IndentTablesTrue_EntriesFalse_EntriesAlignWithHeader()
    {
        // Entries must not land LEFT of their indented header when entry indentation is off.
        const string source = "[a]\nx = 1\n\n[a.b]\ny = 2\n";

        var options = new TomlFormatOptions { IndentTables = true, IndentEntries = false };
        const string expected =
            "[a]\n" +
            "x = 1\n" +
            "\n" +
            "  [a.b]\n" +
            "  y = 2\n";

        Assert.Equal(expected, TestUtil.Str(
            TomlDocument.Parse(source).ToUtf8Bytes(TomlWriteMode.Format, options)));
    }

    [Fact]
    public void EofTrailingComments_ArePreserved()
    {
        const string source = "a = 1\n# eof comment\n\n# eof blank above\n";

        const string expected = "a = 1\n# eof comment\n\n# eof blank above\n";

        Assert.Equal(expected, Format(source));
    }

    [Fact]
    public void EofCommentWithoutNewline_IsPreserved()
    {
        const string source = "a = 1\n# eof";

        const string expected = "a = 1\n# eof\n";

        Assert.Equal(expected, Format(source));
    }

    [Fact]
    public void CommentOnlyDocument_IsPreserved()
    {
        const string source = "# only comments\n\n# the end\n";

        Assert.Equal(source, Format(source));
    }

    // ------------------------------------------------------------------
    // AlignEquals
    // ------------------------------------------------------------------

    private static string FormatWith(string toml, TomlFormatOptions options)
        => TestUtil.Str(TomlDocument.Parse(toml).ToUtf8Bytes(TomlWriteMode.Format, options));

    [Fact]
    public void AlignEquals_PadsRunToWidestKey()
    {
        const string source = "[a]\nx = 1\nlongkey = 2\n";

        var options = new TomlFormatOptions { AlignEquals = true };
        const string expected =
            "[a]\n" +
            "  x       = 1\n" +
            "  longkey = 2\n";

        string formatted = FormatWith(source, options);
        Assert.Equal(expected, formatted);
        AssertSemanticEquality(source, formatted);
        Assert.Equal(formatted, FormatWith(formatted, options));
    }

    [Fact]
    public void AlignEquals_BlankLineAndCommentBreakRuns()
    {
        const string source = "[a]\na = 1\nbb = 2\n\ncc = 3\nd = 4\n";

        var options = new TomlFormatOptions { AlignEquals = true };
        // Two independent runs; each aligns to its own widest key.
        const string expected =
            "[a]\n" +
            "  a  = 1\n" +
            "  bb = 2\n" +
            "\n" +
            "  cc = 3\n" +
            "  d  = 4\n";

        string formatted = FormatWith(source, options);
        Assert.Equal(expected, formatted);
        AssertSemanticEquality(source, formatted);

        // A standalone comment between two assignments leaves both as single-statement
        // runs: nothing is padded.
        const string commented = "a = 1\n# note\nbb = 2\n";
        Assert.Equal(commented, FormatWith(commented, options));
    }

    [Fact]
    public void AlignEquals_SingleStatementRunStaysUnpadded()
    {
        var options = new TomlFormatOptions { AlignEquals = true };

        Assert.Equal("[t]\n  x = 1\n", FormatWith("[t]\nx = 1\n", options));

        // Runs of one created by a blank-line gap are not padded either.
        const string source = "y = 1\n\nlonger = 2\n";
        Assert.Equal(source, FormatWith(source, options));
    }

    [Fact]
    public void AlignEquals_OnlyGrowsExistingWhitespace()
    {
        const string source = "a   = 1\nb = 2\n";

        var options = new TomlFormatOptions { AlignEquals = true };
        // The three existing spaces before the first '=' are kept; the narrower key is
        // padded up to that width, never trimmed down.
        const string expected = "a   = 1\nb   = 2\n";

        string formatted = FormatWith(source, options);
        Assert.Equal(expected, formatted);
        AssertSemanticEquality(source, formatted);
        Assert.Equal(formatted, FormatWith(formatted, options));
    }

    [Fact]
    public void AlignEquals_MultilineStatementsBreakRuns()
    {
        const string source = "a = 1\ns = \"\"\"\nx\n\"\"\"\nbbbb = 2\narr = [\n  1,\n]\n";

        var options = new TomlFormatOptions { AlignEquals = true };

        // The multi-line string and multi-line array neither participate nor join their
        // neighbors into a run, so nothing is padded anywhere.
        Assert.Equal(source, FormatWith(source, options));
    }

    [Fact]
    public void AlignEquals_TrailingCommentStatementsParticipate()
    {
        const string source = "a = 1 # keep\nbb = 2\n";

        var options = new TomlFormatOptions { AlignEquals = true };
        const string expected = "a  = 1 # keep\nbb = 2\n";

        string formatted = FormatWith(source, options);
        Assert.Equal(expected, formatted);
        AssertSemanticEquality(source, formatted);
    }

    [Fact]
    public void AlignEquals_WithIndentEntriesFalse_EntriesStayAtColumnZero()
    {
        const string source = "[a]\nx = 1\nlongkey = 2\n";

        var options = new TomlFormatOptions { AlignEquals = true, IndentEntries = false };
        const string expected =
            "[a]\n" +
            "x       = 1\n" +
            "longkey = 2\n";

        string formatted = FormatWith(source, options);
        Assert.Equal(expected, formatted);
        AssertSemanticEquality(source, formatted);
    }

    [Fact]
    public void AlignEquals_QuotedKeyContainingEquals_IsNotConfused()
    {
        const string source = "\"k=y\" = 1\nb = 2\n";

        var options = new TomlFormatOptions { AlignEquals = true };
        // The '=' inside the quoted key must not be mistaken for the separator; the
        // alignment column follows the real one.
        const string expected = "\"k=y\" = 1\nb     = 2\n";

        string formatted = FormatWith(source, options);
        Assert.Equal(expected, formatted);
        AssertSemanticEquality(source, formatted);
    }

    [Fact]
    public void AlignEquals_DottedKeysShareTheRun()
    {
        const string source = "a.x = 1\nb = 2\n";

        var options = new TomlFormatOptions { AlignEquals = true };
        const string expected = "a.x = 1\nb   = 2\n";

        Assert.Equal(expected, FormatWith(source, options));
    }

    [Fact]
    public void AlignEquals_BomOnlyLeadingTriviaDoesNotBreakFirstRun()
    {
        byte[] source = TestUtil.WithBom("a = 1\nbbbb = 2\n");

        using var doc = TomlDocument.Parse(source);
        byte[] formatted = doc.ToUtf8Bytes(TomlWriteMode.Format, new TomlFormatOptions { AlignEquals = true });

        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, formatted[..3]);
        // The BOM is layout, not a gap: the first statement still joins the run.
        Assert.Equal("a    = 1\nbbbb = 2\n", TestUtil.Str(formatted[3..]));
    }

    [Fact]
    public void AlignEquals_MultibyteKeysAlignByByteWidth()
    {
        const string source = "\"名字\" = 1\nb = 2\n";

        var options = new TomlFormatOptions { AlignEquals = true };
        // Widths count UTF-8 bytes (the emitter is byte-span based), so multibyte keys
        // align by byte count, not display columns.
        const string expected = "\"名字\" = 1\nb        = 2\n";

        Assert.Equal(expected, FormatWith(source, options));
    }

    [Fact]
    public void AlignEquals_OffByDefault_LeavesSpacingUntouched()
    {
        const string source = "a = 1\nbbbb = 2\n";

        Assert.Equal(source, Format(source));
        Assert.Equal(source, FormatWith(source, TomlFormatOptions.Default));
    }

    [Fact]
    public void AlignEqualsAndWrap_RichDocumentIsIdempotent()
    {
        const string source =
            "# head\n" +
            "[conf]\n" +
            "a = 1   # one\n" +
            "longer = 2\n" +
            "\n" +
            "# split\n" +
            "m = [1, 22, 333]\n" +
            "s = \"\"\"\nraw\n\"\"\"\n" +
            "z = 4\n";

        var options = new TomlFormatOptions { AlignEquals = true, ArrayWrapWidth = 10 };
        string once = FormatWith(source, options);
        string twice = FormatWith(once, options);

        Assert.Equal(once, twice);
        Assert.Contains("  a      = 1   # one\n", once);
        Assert.Contains("  longer = 2\n", once);
        Assert.Contains("  m = [\n      1,\n      22,\n      333,\n      ]\n", once);
        Assert.Contains("  z = 4\n", once);

        // The re-flowed output re-parses to the same document.
        using var reparsed = TomlDocument.Parse(once);
        Assert.Equal(1L, reparsed["conf"]["a"].Get<long>());
        Assert.Equal(2L, reparsed["conf"]["longer"].Get<long>());
        Assert.Equal(3, reparsed["conf"]["m"].Count);
        Assert.Equal(333L, reparsed["conf"]["m"][2].Get<long>());
        Assert.Equal(4L, reparsed["conf"]["z"].Get<long>());
    }

    // ------------------------------------------------------------------
    // ArrayWrapWidth
    // ------------------------------------------------------------------

    [Fact]
    public void ArrayWrapWidth_WrapsSingleLineArray()
    {
        const string source = "nums = [1, 22, 333]\n";

        var options = new TomlFormatOptions { ArrayWrapWidth = 10 };
        const string expected =
            "nums = [\n" +
            "       1,\n" +
            "       22,\n" +
            "       333,\n" +
            "       ]\n";

        string formatted = FormatWith(source, options);
        Assert.Equal(expected, formatted);
        Assert.Equal(formatted, FormatWith(formatted, options));

        // Element-per-line output re-parses to the same values. Canonical-mode byte
        // comparison cannot be used here: canonical folds array spans but keeps their
        // trailing commas, which wrapping intentionally adds.
        using var reparsed = TomlDocument.Parse(formatted);
        Assert.Equal(3, reparsed["nums"].Count);
        Assert.Equal(1L, reparsed["nums"][0].Get<long>());
        Assert.Equal(22L, reparsed["nums"][1].Get<long>());
        Assert.Equal(333L, reparsed["nums"][2].Get<long>());

        // Interior spaces and a source trailing comma normalize into the same wrapped
        // shape (element spans are trimmed; empty trailing elements are skipped).
        Assert.Equal(expected, FormatWith("nums = [ 1, 22, 333, ]\n", options));
    }

    [Fact]
    public void ArrayWrapWidth_ThresholdBoundary()
    {
        const string source = "nums = [1, 22, 333]\n"; // rendered width 19

        // Exactly at the threshold: no wrap.
        Assert.Equal(source, FormatWith(source, new TomlFormatOptions { ArrayWrapWidth = 19 }));
        // One over the threshold: wrap.
        Assert.Equal(
            "nums = [\n       1,\n       22,\n       333,\n       ]\n",
            FormatWith(source, new TomlFormatOptions { ArrayWrapWidth = 18 }));
    }

    [Fact]
    public void ArrayWrapWidth_MultilineSourceArrayUntouched()
    {
        const string source = "a = [\n  1, # first\n  2,\n]\n";

        Assert.Equal(source, FormatWith(source, new TomlFormatOptions { ArrayWrapWidth = 1 }));
    }

    [Fact]
    public void ArrayWrapWidth_InlineTableValueUntouched()
    {
        const string source = "a = { list = [1, 22, 333, 4444, 55555], other = 2 }\n";

        // Wrapping targets only assignment top-level values; arrays inside inline
        // tables are copied verbatim.
        Assert.Equal(source, FormatWith(source, new TomlFormatOptions { ArrayWrapWidth = 10 }));
    }

    [Fact]
    public void ArrayWrapWidth_NestedElementsStaySingleLine()
    {
        const string source = "m = [[1, 2], { x = 1 }, [3, 4, 5, 6]]\n";

        var options = new TomlFormatOptions { ArrayWrapWidth = 10 };
        const string expected =
            "m = [\n" +
            "    [1, 2],\n" +
            "    { x = 1 },\n" +
            "    [3, 4, 5, 6],\n" +
            "    ]\n";

        string formatted = FormatWith(source, options);
        Assert.Equal(expected, formatted);
        Assert.Equal(formatted, FormatWith(formatted, options));

        // Nested elements are copied verbatim, so their values survive unchanged.
        using var reparsed = TomlDocument.Parse(formatted);
        Assert.Equal(3, reparsed["m"].Count);
        Assert.Equal(1L, reparsed["m"][0][0].Get<long>());
        Assert.Equal(2L, reparsed["m"][0][1].Get<long>());
        Assert.Equal(1L, reparsed["m"][1]["x"].Get<long>());
        Assert.Equal(4, reparsed["m"][2].Count);
    }

    [Fact]
    public void ArrayWrapWidth_TrailingCommentKeptAfterClosingBracket()
    {
        const string source = "vals = [1, 22, 333] # keep me\n";

        var options = new TomlFormatOptions { ArrayWrapWidth = 10 };
        const string expected =
            "vals = [\n" +
            "       1,\n" +
            "       22,\n" +
            "       333,\n" +
            "       ] # keep me\n";

        string formatted = FormatWith(source, options);
        Assert.Equal(expected, formatted);

        using var reparsed = TomlDocument.Parse(formatted);
        Assert.Equal(3, reparsed["vals"].Count);
        Assert.Equal(333L, reparsed["vals"][2].Get<long>());
    }

    [Fact]
    public void ArrayWrapWidth_EmptyArrayNeverWraps()
    {
        const string source = "averylongkeyname = []\n";

        // No elements means nothing to put on their own lines; left as-is.
        Assert.Equal(source, FormatWith(source, new TomlFormatOptions { ArrayWrapWidth = 5 }));
    }

    [Fact]
    public void ArrayWrapWidth_NonArrayValuesNeverWrap()
    {
        const string stringSource = "s = \"012345678901234567890123456789\"\n";
        const string inlineSource = "c = { a = 1, b = 2, d = 3, e = 4, f = 5 }\n";
        var options = new TomlFormatOptions { ArrayWrapWidth = 10 };

        Assert.Equal(stringSource, FormatWith(stringSource, options));
        Assert.Equal(inlineSource, FormatWith(inlineSource, options));
    }

    [Fact]
    public void ArrayWrapWidth_CrlfInputWrapsToLf()
    {
        byte[] formatted = TomlDocument.Parse(TestUtil.Utf8("nums = [1, 22, 333]\r\n"))
            .ToUtf8Bytes(TomlWriteMode.Format, new TomlFormatOptions { ArrayWrapWidth = 10 });

        Assert.Equal(
            "nums = [\n       1,\n       22,\n       333,\n       ]\n",
            TestUtil.Str(formatted));
        Assert.DoesNotContain("\r", TestUtil.Str(formatted));
    }

    [Fact]
    public void ArrayWrapWidth_TabIndent_ElementsAlignedUnderOpeningBracket()
    {
        const string source = "[t]\nnums = [1, 22, 333]\n";

        var options = new TomlFormatOptions { ArrayWrapWidth = 10, IndentStyle = TomlIndentStyle.Tab };
        // Tab indent plus the value's byte offset: the closing bracket sits under the
        // opening one under any tab width.
        const string expected =
            "[t]\n" +
            "\tnums = [\n" +
            "\t       1,\n" +
            "\t       22,\n" +
            "\t       333,\n" +
            "\t       ]\n";

        Assert.Equal(expected, FormatWith(source, options));
    }

    [Fact]
    public void ArrayWrapWidth_SaveWithVersion10_TrailingCommasAre10Legal()
    {
        string path = Path.Combine(Path.GetTempPath(), $"tomlite-wrap10-{Guid.NewGuid():N}.toml");
        try
        {
            using var doc = TomlDocument.Parse("nums = [1, 22, 333]\n");

            // Trailing commas inside arrays are valid TOML 1.0, so the wrapped output
            // passes the save path's 1.0 conformance gate.
            doc.SaveAtomic(path, new TomlSaveOptions
            {
                Mode = TomlWriteMode.Format,
                ConflictPolicy = TomlConflictPolicy.Overwrite,
                Version = TomlVersion.V1_0,
                FormatOptions = new TomlFormatOptions { ArrayWrapWidth = 10 },
            });

            string written = File.ReadAllText(path);
            Assert.Equal("nums = [\n       1,\n       22,\n       333,\n       ]\n", written);

            using var strict = TomlDocument.Parse(written, new TomlParseOptions { Version = TomlVersion.V1_0 });
            Assert.Equal(3, strict["nums"].Count);
            Assert.Equal(22L, strict["nums"][1].Get<long>());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ArrayWrapWidth_NegativeIsRejected()
    {
        using var doc = TomlDocument.Parse("a = [1]\n");

        Assert.Throws<ArgumentOutOfRangeException>(() => doc.ToUtf8Bytes(
            TomlWriteMode.Format,
            new TomlFormatOptions { ArrayWrapWidth = -1 }));

        Assert.Throws<ArgumentOutOfRangeException>(() => doc.SaveAtomic(
            Path.Combine(Path.GetTempPath(), $"tomlite-wrapneg-{Guid.NewGuid():N}.toml"),
            new TomlSaveOptions
            {
                Mode = TomlWriteMode.Format,
                ConflictPolicy = TomlConflictPolicy.Overwrite,
                FormatOptions = new TomlFormatOptions { ArrayWrapWidth = -1 },
            }));
    }

    // ------------------------------------------------------------------
    // AlignEquals + ArrayWrapWidth combined
    // ------------------------------------------------------------------

    [Fact]
    public void AlignEqualsAndArrayWrap_WrappedStatementBreaksAlignRun()
    {
        const string source = "[srv]\nhost = \"h\"\nflags = [1, 22, 333]\nport = 80\n";

        var options = new TomlFormatOptions { AlignEquals = true, ArrayWrapWidth = 10 };
        // The wrapped statement isolates itself from the run (otherwise its second pass
        // would break the run and drop the neighbors' padding), so host/port stay
        // unpadded and the array re-flows with continuation lines at its value column.
        const string expected =
            "[srv]\n" +
            "  host = \"h\"\n" +
            "  flags = [\n" +
            "          1,\n" +
            "          22,\n" +
            "          333,\n" +
            "          ]\n" +
            "  port = 80\n";

        string formatted = FormatWith(source, options);
        Assert.Equal(expected, formatted);
        Assert.Equal(formatted, FormatWith(formatted, options));

        using var reparsed = TomlDocument.Parse(formatted);
        Assert.Equal("h", reparsed["srv"]["host"].Get<string>());
        Assert.Equal(3, reparsed["srv"]["flags"].Count);
        Assert.Equal(22L, reparsed["srv"]["flags"][1].Get<long>());
        Assert.Equal(80L, reparsed["srv"]["port"].Get<long>());
    }

    [Fact]
    public void AlignEqualsAndArrayWrap_ShortArrayDoesNotJoinRunWhenWrappingEnabled()
    {
        const string source = "[a]\nx = 1\nvv = [1, 2]\nyyy = 22\n";

        var options = new TomlFormatOptions { AlignEquals = true, ArrayWrapWidth = 20 };
        // While wrapping is on, array-value assignments never join a run (run padding
        // could push a short array line over the wrap threshold on a later pass). The
        // array line breaks the run, so each neighbor lands in a singleton — unpadded —
        // run of its own.
        const string expected =
            "[a]\n" +
            "  x = 1\n" +
            "  vv = [1, 2]\n" +
            "  yyy = 22\n";

        string formatted = FormatWith(source, options);
        Assert.Equal(expected, formatted);
        AssertSemanticEquality(source, formatted);
        Assert.Equal(formatted, FormatWith(formatted, options));

        // With wrapping off, the array line joins the run and aligns as before.
        const string expectedWrappingOff =
            "[a]\n" +
            "  x   = 1\n" +
            "  vv  = [1, 2]\n" +
            "  yyy = 22\n";
        Assert.Equal(expectedWrappingOff, FormatWith(source, new TomlFormatOptions { AlignEquals = true }));
    }

    [Fact]
    public void AlignEqualsAndArrayWrap_PaddingNeverMovesArrayLineOverWrapThreshold()
    {
        // Review counterexample (I-batch F1): with the array line in the run, `b = [1]`
        // (7 bytes) was padded to `b    = [1]` (10 bytes) — past the wrap threshold — so
        // the second pass reflowed it and Format was not idempotent. Excluded from runs,
        // an array line's width never changes, so the wrap decision is identical on
        // every pass.
        const string source = "aaaa = 1\nb = [1]\n";

        var options = new TomlFormatOptions { AlignEquals = true, ArrayWrapWidth = 7 };

        string once = FormatWith(source, options);
        // The array line breaks the run, so `aaaa` lands in a singleton run unpadded
        // and the first pass is byte-identical to the input.
        Assert.Equal(source, once);
        Assert.Equal(once, FormatWith(once, options));
    }

    [Fact]
    public void AlignEqualsAndArrayWrap_RichDocumentAnyCombinationIsIdempotent()
    {
        // Multi-table, several runs, arrays under / exactly at / over the wrap
        // threshold: every pass sees the same line widths, so run membership and every
        // wrap decision are identical across passes.
        const string source =
            "# cfg\n" +
            "aaaa = 1\n" +
            "b = [1]\n" +
            "mm = [1, 2, 3]\n" +
            "cccccccc = 2\n" +
            "dd = 3\n" +
            "\n" +
            "[srv]\n" +
            "host = \"h\"\n" +
            "flags = [1, 22, 333]\n" +
            "port = 80\n";

        var options = new TomlFormatOptions { AlignEquals = true, ArrayWrapWidth = 14 };
        // `b` (7) and `mm` (rendered 14, exactly at the threshold) stay single-line and
        // unpadded; `flags` (rendered 19) reflows; only the array-free `cccccccc`/`dd`
        // pair aligns — the array lines in between break the other runs.
        const string expected =
            "# cfg\n" +
            "aaaa = 1\n" +
            "b = [1]\n" +
            "mm = [1, 2, 3]\n" +
            "cccccccc = 2\n" +
            "dd       = 3\n" +
            "\n" +
            "[srv]\n" +
            "  host = \"h\"\n" +
            "  flags = [\n" +
            "          1,\n" +
            "          22,\n" +
            "          333,\n" +
            "          ]\n" +
            "  port = 80\n";

        string once = FormatWith(source, options);
        string twice = FormatWith(once, options);

        Assert.Equal(expected, once);
        Assert.Equal(once, twice);
        // No Canonical byte comparison here: canonical keeps the trailing commas that
        // wrapping intentionally adds (same caveat as ArrayWrapWidth_WrapsSingleLineArray);
        // the re-parse assertions below carry the semantic check instead.

        using var reparsed = TomlDocument.Parse(once);
        Assert.Equal(1L, reparsed["aaaa"].Get<long>());
        Assert.Equal(1L, reparsed["b"][0].Get<long>());
        Assert.Equal(3, reparsed["mm"].Count);
        Assert.Equal(3L, reparsed["mm"][2].Get<long>());
        Assert.Equal(3L, reparsed["dd"].Get<long>());
        Assert.Equal("h", reparsed["srv"]["host"].Get<string>());
        Assert.Equal(3, reparsed["srv"]["flags"].Count);
        Assert.Equal(333L, reparsed["srv"]["flags"][2].Get<long>());
        Assert.Equal(80L, reparsed["srv"]["port"].Get<long>());
    }
}
