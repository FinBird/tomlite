using System.Runtime.CompilerServices;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// NodeEntry line-span invariants (NodeEntry.cs contract; established by
/// TomlParser.FinishLine): the line terminator directly follows the statement text, so
/// <c>NewlineStart == StatementStart + StatementLength</c> whenever
/// <c>NewlineLength &gt; 0</c>, and the terminator bytes are exactly "\n" or "\r\n".
/// Nodes with <c>NewlineLength == 0</c> (EOF-terminated statements, synthetic dotted
/// tables, inline-table entries, implicit tables, root) own no terminator; their
/// StatementEnd must equal the plain statement end.
/// </summary>
public class NodeEntrySpanInvariantTests
{
    // ------------------------------------------------------------------
    // Layout guard
    // ------------------------------------------------------------------

    [Fact]
    public void NodeEntry_SizeOf_MatchesLegacyBaseline()
    {
        // Legacy layout: 15 int fields + Kind (1B) + Flags (2B) = 64 bytes with 1 byte
        // padding after Kind. Any accidental layout change (field added/removed/reordered)
        // fails here; a deliberate packed-layout experiment must update this pin explicitly.
        Assert.Equal(64, Unsafe.SizeOf<NodeEntry>());
    }

    // ------------------------------------------------------------------
    // Newline-span invariants across document shapes
    // ------------------------------------------------------------------

    public static TheoryData<string, string> Corpus => new()
    {
        { "LF simple", "a = 1\nb = 2\n" },
        { "CRLF simple", "a = 1\r\n# c\r\nb = 2\r\n" },
        { "mixed newlines", "a = 1\r\nb = 2\nc = 3\r\n" },
        { "BOM with CRLF", "\uFEFFa = 1\r\n" },
        { "EOF without terminator (LF)", "a = 1\nb = 2" },
        { "EOF without terminator (CRLF)", "a = 1\r\nb = 2" },
        { "blank lines and whole-line comments", "\n\n# head\n\n\nx = 1\n\n# tail comment\n" },
        { "table headers", "[t]\nk = 1\n\n# between\n[u]\nm = \"v\"\n" },
        { "array of tables", "[[a]]\np = 1\n[[a]]\np = 2\n" },
        { "dotted keys", "a.b.c = 1\nd = 2\n" },
        { "inline table with dotted entry", "i = { x = 1, y.z = 2 }\n" },
        { "array with comment and multiline string", "arr = [ 1, 2, # element comment\n 3 ]\ns = \"\"\"\ntext\n\"\"\"\n" },
        { "empty document", "" },
        { "single newline only", "\n" },
    };

    [Theory]
    [MemberData(nameof(Corpus))]
    public void NewlineSpans_SatisfyInvariants(string label, string text)
    {
        using var doc = TomlDocument.Parse(TestUtil.Utf8(text));
        var result = doc.ParseResult;
        byte[] source = doc.SourceArray;

        for (int id = 0; id < result.NodeCount; id++)
        {
            var node = result.Nodes[id];

            // Terminator length domain: LF, CRLF or none (a bare CR is a parse error).
            Assert.True(node.NewlineLength is 0 or 1 or 2,
                $"{label}: node {id} has NewlineLength = {node.NewlineLength}");

            if (node.NewlineLength == 0)
            {
                // No terminator: StatementEnd must not extend past the statement text.
                Assert.Equal(
                    node.StatementStart + node.StatementLength,
                    TomlPatchBuilder.StatementEnd(node));
                continue;
            }

            Assert.Equal(node.StatementStart + node.StatementLength, node.NewlineStart);
            Assert.Equal(
                node.StatementStart + node.StatementLength + node.NewlineLength,
                TomlPatchBuilder.StatementEnd(node));

            // The claimed terminator must be real terminator bytes in the source.
            int nl = node.NewlineStart;
            Assert.True(nl + node.NewlineLength <= source.Length,
                $"{label}: node {id} terminator runs past end of source");
            if (node.NewlineLength == 1)
            {
                Assert.True(source[nl] == (byte)'\n',
                    $"{label}: node {id} claims a 1-byte terminator but bytes are {TestUtil.Visible(source[nl..(nl + 1)])}");
            }
            else
            {
                Assert.True(source[nl] == (byte)'\r' && source[nl + 1] == (byte)'\n',
                    $"{label}: node {id} claims a CRLF terminator but bytes are {TestUtil.Visible(source[nl..(nl + 2)])}");
            }
        }
    }

    // ------------------------------------------------------------------
    // EOF: the last statement has a 0-length terminator, earlier ones 1/2
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("a = 1\nb = 2", 0, 6, 1)]
    [InlineData("a = 1\r\nb = 2", 0, 7, 2)]
    public void StatementAtEof_HasZeroLengthTerminator(string text, int firstStart, int lastStart, int expectedTerminator)
    {
        using var doc = TomlDocument.Parse(TestUtil.Utf8(text));
        var result = doc.ParseResult;

        var first = FindStatementNode(result, firstStart, 5);
        Assert.Equal(expectedTerminator, first.NewlineLength);

        var last = FindStatementNode(result, lastStart, 5);
        Assert.Equal(0, last.NewlineLength);
        Assert.Equal(first.StatementStart + first.StatementLength + first.NewlineLength, last.StatementStart);
    }

    [Theory]
    [InlineData("a = 1\nb = 2\n", 6, 1)]
    [InlineData("a = 1\r\nb = 2\r\n", 7, 2)]
    public void StatementBeforeTrailingNewline_HasFullTerminator(string text, int lastStart, int expectedLength)
    {
        using var doc = TomlDocument.Parse(TestUtil.Utf8(text));
        var result = doc.ParseResult;

        var last = FindStatementNode(result, lastStart, 5);
        Assert.Equal(expectedLength, last.NewlineLength);
        Assert.Equal(text.Length, last.NewlineStart + last.NewlineLength);
    }

    // ------------------------------------------------------------------
    // Synthetic spans: inline dotted entries own no newline
    // ------------------------------------------------------------------

    [Fact]
    public void InlineDottedEntry_SyntheticNodesCarryNoNewline()
    {
        // "i = { a.b = 1 }\n": entry text "a.b = 1" at [6, 13).
        using var doc = TomlDocument.Parse(TestUtil.Utf8("i = { a.b = 1 }\n"));
        var result = doc.ParseResult;
        int aNameId = doc.Keys.TryGetId("a"u8);
        int bNameId = doc.Keys.TryGetId("b"u8);
        Assert.True(aNameId >= 0 && bNameId >= 0);

        var dotted = FindNode(result, n => n.Kind == TomlKind.Table
            && (n.Flags & TomlNodeFlags.DottedKeyTable) != 0
            && n.NameId == aNameId);
        Assert.Equal(6, dotted.StatementStart);
        Assert.Equal(7, dotted.StatementLength);
        Assert.Equal("a.b = 1", TestUtil.Str(doc.SourceArray.AsSpan(dotted.StatementStart, dotted.StatementLength).ToArray()));
        Assert.Equal(0, dotted.NewlineLength);
        Assert.Equal(dotted.StatementStart + dotted.StatementLength, TomlPatchBuilder.StatementEnd(dotted));

        var leaf = FindNode(result, n => n.Kind == TomlKind.Integer && n.NameId == bNameId);
        Assert.Equal(6, leaf.StatementStart);
        Assert.Equal(7, leaf.StatementLength);
        Assert.Equal(0, leaf.NewlineLength);
        Assert.Equal(leaf.StatementStart + leaf.StatementLength, TomlPatchBuilder.StatementEnd(leaf));

        var owner = FindStatementNode(result, 0, 15);
        Assert.Equal(TomlKind.InlineTable, owner.Kind);
        Assert.Equal(1, owner.NewlineLength);
        Assert.True(doc.SourceArray[owner.NewlineStart] == (byte)'\n');
    }

    // ------------------------------------------------------------------
    // Edits: comment attribution and exact output
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("x = 1\n# keep me\ny = 2\n", "y", "x = 1\n# keep me\n")]
    [InlineData("x = 1\r\n# keep me\r\ny = 2\r\n", "x", "# keep me\r\ny = 2\r\n")]
    public void RemoveStatement_KeepsStandaloneCommentAbove(string text, string key, string expected)
    {
        using var doc = TomlDocument.Parse(text);
        Assert.True(doc.Root.Remove(key));
        Assert.Equal(expected, TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void RemoveInsideSection_DeletesTrailingComment_KeepsStandaloneComment()
    {
        using var doc = TomlDocument.Parse(
            "# h\r\n\r\n[ui]\r\n# standalone\r\ntheme = \"dark\" # trailing\r\nw = 960\r\n");

        Assert.True(doc["ui"].Remove("theme"));

        Assert.Equal("# h\r\n\r\n[ui]\r\n# standalone\r\nw = 960\r\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Theory]
    [InlineData("y", "x = 1\r\nz = 3\r\n")]
    [InlineData("x", "y = 2\nz = 3\r\n")]
    public void RemoveStatement_PreservesMixedLineEndingsExactly(string key, string expected)
    {
        using var doc = TomlDocument.Parse("x = 1\r\ny = 2\nz = 3\r\n");
        Assert.True(doc.Root.Remove(key));
        Assert.Equal(expected, TestUtil.Str(doc.ToUtf8Bytes()));
    }

    // ------------------------------------------------------------------
    // Dotted keys and implicit tables: remove / insert with and without EOF newline
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("a.b = 1\nc = 2\r\n", "c = 2\r\n")]
    [InlineData("a.b = 1\r\nc = 2\n", "c = 2\n")]
    public void DottedStatement_Remove_KeepsSurroundingLines(string text, string expected)
    {
        using var doc = TomlDocument.Parse(text);
        Assert.True(doc["a"].Remove("b"));
        Assert.Equal(expected, TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Theory]
    [InlineData("a.b = 1", "a.b = 1\na.c = 2\n")]
    [InlineData("a.b = 1\n", "a.b = 1\na.c = 2\n")]
    public void InsertIntoDottedTable_WritesDottedKeyLine(string text, string expected)
    {
        using var doc = TomlDocument.Parse(text);
        doc["a"]["c"] = 2L;

        Assert.Equal(expected, TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.True(doc.TryGet<long>(out long b, "a", "b"));
        Assert.Equal(1L, b);
        Assert.True(doc.TryGet<long>(out long c, "a", "c"));
        Assert.Equal(2L, c);
    }

    // ------------------------------------------------------------------
    // [t] / [[t]]: delete and insert under LF and CRLF
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("[t]\nx = 1\ny = 2\n", "[t]\nx = 1\n", "[t]\nx = 1\nz = 5\n")]
    [InlineData("[t]\r\nx = 1\r\ny = 2\r\n", "[t]\r\nx = 1\r\n", "[t]\r\nx = 1\r\nz = 5\r\n")]
    public void TableSection_RemoveThenInsert(string text, string afterRemove, string afterInsert)
    {
        using var doc = TomlDocument.Parse(text);

        Assert.True(doc["t"].Remove("y"));
        Assert.Equal(afterRemove, TestUtil.Str(doc.ToUtf8Bytes()));

        doc["t"]["z"] = 5L;
        Assert.Equal(afterInsert, TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Theory]
    [InlineData("[[t]]\nx = 1\n[[t]]\ny = 2\n", "[[t]]\nx = 1\n[[t]]\n", "[[t]]\nx = 1\n[[t]]\nz = 5\n")]
    [InlineData("[[t]]\r\nx = 1\r\n[[t]]\r\ny = 2\r\n", "[[t]]\r\nx = 1\r\n[[t]]\r\n", "[[t]]\r\nx = 1\r\n[[t]]\r\nz = 5\r\n")]
    public void ArrayOfTables_RemoveThenInsert_LastElement(string text, string afterRemove, string afterInsert)
    {
        using var doc = TomlDocument.Parse(text);

        // Element-cursor remove addresses its own element (the supported form for
        // array-of-tables members; [[t]] resolves to the last element only for reads).
        Assert.True(doc["t"][1].Remove("y"));
        Assert.Equal(afterRemove, TestUtil.Str(doc.ToUtf8Bytes()));

        doc["t"]["z"] = 5L;
        Assert.Equal(afterInsert, TestUtil.Str(doc.ToUtf8Bytes()));
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static NodeEntry FindStatementNode(TomlParseResult result, int statementStart, int statementLength)
        => FindNode(result, n => n.StatementStart == statementStart && n.StatementLength == statementLength);

    private static NodeEntry FindNode(TomlParseResult result, Func<NodeEntry, bool> predicate)
    {
        for (int id = 0; id < result.NodeCount; id++)
        {
            var node = result.Nodes[id];
            if (predicate(node))
            {
                return node;
            }
        }

        throw new Xunit.Sdk.XunitException($"No node matching the predicate in {result.NodeCount} nodes.");
    }
}
