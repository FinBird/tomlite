using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// <see cref="TomlNode.LeadingTriviaUtf8"/> / <see cref="TomlNode.TrailingCommentUtf8"/>
/// contract: exact source bytes for statements that own a real top-level line.
/// Leading trivia spans from after the previous statement's terminator up to the line
/// indentation (whole-line comments, blank lines and their CRLF/LF bytes preserved, the
/// document's leading BOM excluded). The trailing comment spans the '#' and everything
/// after it up to the statement end (separator spaces and the line terminator excluded).
/// Nodes without a line of their own (root, missing, implicit/dotted ancestors, array-of-
/// tables containers, array elements, inline-table members) report both spans empty.
/// </summary>
public class TomlNodeTriviaTests
{
    // ------------------------------------------------------------------
    // Leading trivia: BOM, indentation, blank lines, mixed terminators
    // ------------------------------------------------------------------

    [Fact]
    public void Assignment_LeadingTrivia_PreservesTriviaBytes_ExcludesBomIndentAndTerminator()
    {
        // BOM, CRLF, a whitespace-only blank line, LF, an indented comment line, CRLF.
        const string text = "\uFEFF# top\r\n \t\r\n  a = 1\n\t# second\r\n  b = 2";
        using var doc = TomlDocument.Parse(text);

        // BOM stripped; the blank line's spaces/tab and both CRLFs kept; "  " indentation excluded.
        AssertTrivia(doc["a"], "# top\r\n \t\r\n", "");
        // Previous statement's LF excluded; the comment line's tab indentation preserved.
        AssertTrivia(doc["b"], "\t# second\r\n", "");

        // A BOM immediately followed by a statement contributes no leading trivia.
        using var bomOnly = TomlDocument.Parse(TestUtil.WithBom("x = 1\r\n"));
        AssertTrivia(bomOnly["x"], "", "");
    }

    // ------------------------------------------------------------------
    // Trailing comments: hash included, separator/terminator excluded
    // ------------------------------------------------------------------

    [Fact]
    public void TrailingComment_KeepsCommentBytes_ExcludesSeparatorSpacesAndTerminator()
    {
        const string text =
            "a = 1  # keep  gap  \r\n" +
            "b = 2#tight\n" +
            "c = 3\t# tab\n" +
            "# standalone\n" +
            "d = 4\n" +
            "last = 5 # eof comment";
        using var doc = TomlDocument.Parse(text);

        // Two spaces before '#' excluded; trailing spaces inside the comment kept; CRLF excluded.
        Assert.Equal("# keep  gap  ", TestUtil.Str(doc["a"].TrailingCommentUtf8.ToArray()));
        Assert.Equal("#tight", TestUtil.Str(doc["b"].TrailingCommentUtf8.ToArray()));
        Assert.Equal("# tab", TestUtil.Str(doc["c"].TrailingCommentUtf8.ToArray()));

        // A standalone comment line belongs to leading trivia, never to the following statement.
        AssertTrivia(doc["d"], "# standalone\n", "");
        Assert.Equal("# eof comment", TestUtil.Str(doc["last"].TrailingCommentUtf8.ToArray()));
    }

    // ------------------------------------------------------------------
    // Table headers, AoT elements and implicit ancestors
    // ------------------------------------------------------------------

    [Fact]
    public void Headers_UseTheirOwnLine_ImplicitAncestorsAndAotContainersStayEmpty()
    {
        const string text =
            "# doc\r\n" +
            "[t]   # table comment  \r\n" +
            "k = 1\n" +
            "\n" +
            "[a.b]\n" +
            "x = 2\r\n" +
            "[[srv]] # first\r\n" +
            "n = 1\n" +
            "\n" +
            "[[srv]]\r\n" +
            "n = 2 # second\r\n" +
            "[z] # eof header";
        using var doc = TomlDocument.Parse(text);

        AssertTrivia(doc["t"], "# doc\r\n", "# table comment  ");
        AssertTrivia(doc["t"]["k"], "", "");

        // "a" exists only because a deeper header implied it: no line, no trivia.
        AssertNoLine(doc["a"]);
        AssertTrivia(doc["a"]["b"], "\n", "");

        // The container owns no header; each indexed element owns its own [[srv]] line.
        AssertNoLine(doc["srv"]);
        AssertTrivia(doc["srv"][0], "", "# first");
        AssertTrivia(doc["srv"][1], "\n", "");
        AssertTrivia(doc["srv"][1]["n"], "", "# second");

        // Header comment at EOF without a trailing terminator.
        AssertTrivia(doc["z"], "", "# eof header");
    }

    // ------------------------------------------------------------------
    // '#' bytes inside quoted keys and multi-line/container values
    // ------------------------------------------------------------------

    [Fact]
    public void HashInsideQuotedKeysMultilineValuesArraysAndInlineTables_IsNotATrailingComment()
    {
        const string text =
            "# hdr\n" +
            "[\"t#h\"] # header hash\n" +
            "\"k#1\" = 1  # real one\n" +
            "s = \"\"\"\n" +
            "line # not comment\n" +
            "\"\"\"   # after multiline\n" +
            "arr = [\n" +
            "  1, # item\n" +
            "  2, # item2\n" +
            "]  # after array\n" +
            "i = { s = \"# in inline\" } # after inline\n" +
            "lit = '''\n" +
            "# literal\n" +
            "'''# after literal";
        using var doc = TomlDocument.Parse(text);

        AssertTrivia(doc["t#h"], "# hdr\n", "# header hash");
        AssertTrivia(doc["t#h"]["k#1"], "", "# real one");

        // Only the '#' after the closing delimiters counts.
        Assert.Equal("# after multiline", TestUtil.Str(doc["t#h"]["s"].TrailingCommentUtf8.ToArray()));
        Assert.Equal("# after array", TestUtil.Str(doc["t#h"]["arr"].TrailingCommentUtf8.ToArray()));
        Assert.Equal("# after inline", TestUtil.Str(doc["t#h"]["i"].TrailingCommentUtf8.ToArray()));
        Assert.Equal("# after literal", TestUtil.Str(doc["t#h"]["lit"].TrailingCommentUtf8.ToArray()));
    }

    // ------------------------------------------------------------------
    // Nodes without a real line
    // ------------------------------------------------------------------

    [Fact]
    public void SyntheticAndElementNodes_ReportNoTrivia()
    {
        const string text =
            "root = 0\n" +
            "arr = [\"# not comment\", { m = \"# no\" }]\n" +
            "# above inline\n" +
            "inline = { x = 1, y = { z = \"# nope\" } }\n" +
            "# above dotted\n" +
            "a.b = 3\n" +
            "a.c = 4\n";
        using var doc = TomlDocument.Parse(text);

        AssertNoLine(doc.Root);
        AssertNoLine(doc["missing"]);

        // An assignment whose value is an array or an inline table still owns its line.
        AssertTrivia(doc["inline"], "# above inline\n", "");
        AssertTrivia(doc["a"]["b"], "# above dotted\n", "");

        // Dotted-key ancestors, array elements and inline-table members have no line.
        AssertNoLine(doc["a"]);
        AssertNoLine(doc["arr"][0]);
        AssertNoLine(doc["arr"][1]);
        AssertNoLine(doc["arr"][1]["m"]);
        AssertNoLine(doc["inline"]["x"]);
        AssertNoLine(doc["inline"]["y"]);
        AssertNoLine(doc["inline"]["y"]["z"]);
    }

    // ------------------------------------------------------------------
    // Pending AppendTable flush + disposed document
    // ------------------------------------------------------------------

    [Fact]
    public void PendingAppendTableElement_FlushesOnTriviaRead_DisposedDocumentThrows()
    {
        using (var doc = TomlDocument.Parse("k = 1\n"))
        {
            var element = doc["srv"].AppendTable();
            element["name"] = "e1";

            // Reading trivia resolves the cursor like any other read: the staged element commits.
            AssertTrivia(element, "\n", "");
            Assert.Equal(2, doc.Version);
            Assert.Equal("k = 1\n\n[[srv]]\nname = \"e1\"\n", doc.ToTomlString());
        }

        var disposed = TomlDocument.Parse("# c\na = 1 # t\n");
        var node = disposed["a"];
        disposed.Dispose();

        Assert.Throws<ObjectDisposedException>(() => { _ = node.LeadingTriviaUtf8; });
        Assert.Throws<ObjectDisposedException>(() => { _ = node.TrailingCommentUtf8; });
        Assert.Throws<ObjectDisposedException>(() => { _ = disposed.Root.LeadingTriviaUtf8; });
    }

    // ------------------------------------------------------------------
    // Cursor follows the edited baseline; Preserve output stays byte-exact
    // ------------------------------------------------------------------

    [Fact]
    public void CapturedCursor_RereadsTriviaAgainstEditedBaseline_PreserveIsByteExact()
    {
        using var doc = TomlDocument.Parse(
            "# top\na = 1  # note a\n\n[ui]\n# theme docs\ntheme = \"dark\" # theme comment\n");
        var theme = doc["ui"]["theme"];

        AssertTrivia(theme, "# theme docs\n", "# theme comment");

        // Normal value edit: length changes, so every later offset shifts.
        doc["a"] = 20L;

        AssertTrivia(theme, "# theme docs\n", "# theme comment");
        AssertTrivia(doc["a"], "# top\n", "# note a");

        const string expected =
            "# top\na = 20  # note a\n\n[ui]\n# theme docs\ntheme = \"dark\" # theme comment\n";
        Assert.Equal(expected, doc.ToTomlString());
        Assert.Equal(expected, TestUtil.Str(doc.ToUtf8Bytes()));

        using var reparsed = TomlDocument.Parse(doc.ToUtf8Bytes());
        AssertTrivia(reparsed["ui"]["theme"], "# theme docs\n", "# theme comment");
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static void AssertTrivia(TomlNode node, string expectedLeading, string expectedTrailing)
    {
        AssertBytes(expectedLeading, node.LeadingTriviaUtf8);
        AssertBytes(expectedTrailing, node.TrailingCommentUtf8);
    }

    private static void AssertNoLine(TomlNode node)
    {
        Assert.True(node.LeadingTriviaUtf8.IsEmpty, $"'{node.PathText}' should have no leading trivia.");
        Assert.True(node.TrailingCommentUtf8.IsEmpty, $"'{node.PathText}' should have no trailing comment.");
    }

    private static void AssertBytes(string expected, ReadOnlySpan<byte> actual)
        => TestUtil.AssertBytesEqual(TestUtil.Utf8(expected), actual.ToArray());
}
