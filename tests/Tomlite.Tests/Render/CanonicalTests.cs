using System.Text;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Canonical write mode (CONTRACTS §5/§6). The emitter re-flows the existing node tree, so the
/// hard requirements are: (1) the output must be accepted by our own parser, (2) the re-parsed
/// document must carry the same values, and (3) emitting twice must be a fixed point. Layout is
/// explicitly not preserved, and comments are documented as discarded.
/// </summary>
public class CanonicalTests
{
    /// <summary>Parses <paramref name="source"/>, emits canonical TOML, and re-parses the result.</summary>
    private static TomlDocument CanonicallyReparse(string source, out byte[] canonical)
    {
        using var original = TomlDocument.Parse(source);
        canonical = original.ToUtf8Bytes(TomlWriteMode.Canonical);
        return TomlDocument.Parse(canonical);
    }

    [Fact]
    public void CanonicalUsesLfAndUtf8Only()
    {
        using var original = TomlDocument.Parse("a = 1\r\n[t]\r\nb = 2\r\n");
        string text = TestUtil.Str(original.ToUtf8Bytes(TomlWriteMode.Canonical));

        Assert.DoesNotContain('\r', text);
        Assert.Contains("[t]", text);
    }

    [Fact]
    public void CanonicalDropsBom()
    {
        using var original = TomlDocument.Parse(TestUtil.WithBom("a = 1\n"));
        byte[] canonical = original.ToUtf8Bytes(TomlWriteMode.Canonical);

        Assert.False(canonical.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
        Assert.Equal("a = 1\n", TestUtil.Str(canonical));
    }

    [Fact]
    public void CanonicalDropsCommentsAndTrailingLayout()
    {
        using var original = TomlDocument.Parse("# doc comment\na = 1      # trailing\n\n# standalone\n");
        string text = TestUtil.Str(original.ToUtf8Bytes(TomlWriteMode.Canonical));

        Assert.Equal("a = 1\n", text);
    }

    // ------------------------------------------------------------------
    // Array of tables
    // ------------------------------------------------------------------

    [Fact]
    public void CanonicalEmitsEveryArrayOfTablesElement()
    {
        using var re = CanonicallyReparse(
            "[[t]]\nn = \"a\"\n[[t]]\nn = \"b\"\n",
            out byte[] canonical);

        string text = TestUtil.Str(canonical);
        Assert.Equal("[[t]]\nn = \"a\"\n\n[[t]]\nn = \"b\"\n", text);
        Assert.Equal("b", re["t"]["n"].Get<string>());
    }

    [Fact]
    public void CanonicalNestedArrayOfTablesReparses()
    {
        using var re = CanonicallyReparse(
            "[[a.b]]\nx = 1\n[[a.b]]\nx = 2\n",
            out byte[] canonical);

        Assert.Contains("[[a.b]]", TestUtil.Str(canonical));
        Assert.Equal(2, re["a"]["b"].Count);
        Assert.Equal(1L, re["a"]["b"][0]["x"].Get<long>());
        Assert.Equal(2L, re["a"]["b"][1]["x"].Get<long>());
    }

    // ------------------------------------------------------------------
    // Dotted keys
    // ------------------------------------------------------------------

    [Fact]
    public void CanonicalKeepsDottedKeys()
    {
        using var re = CanonicallyReparse("a.b.c = 1\na.b.d = 2\n", out byte[] canonical);

        Assert.Equal("a.b.c = 1\na.b.d = 2\n", TestUtil.Str(canonical));
        Assert.Equal(1L, re["a"]["b"]["c"].Get<long>());
        Assert.Equal(2L, re["a"]["b"]["d"].Get<long>());
    }

    [Fact]
    public void CanonicalKeepsDottedKeysInsideASection()
    {
        using var re = CanonicallyReparse("[x]\na.b = 1\nc = 2\n", out byte[] canonical);

        Assert.Equal("[x]\na.b = 1\nc = 2\n", TestUtil.Str(canonical));
        Assert.Equal(1L, re["x"]["a"]["b"].Get<long>());
        Assert.Equal(2L, re["x"]["c"].Get<long>());
    }

    // ------------------------------------------------------------------
    // Dotted key + header mixed shape (fruit.apple.texture)
    // ------------------------------------------------------------------

    [Fact]
    public void CanonicalHandlesDottedKeyExtendedByAHeader()
    {
        const string source =
            "[fruit]\n" +
            "apple.color = \"red\"\n" +
            "\n" +
            "[fruit.apple.texture]\n" +
            "smooth = true\n";

        using var re = CanonicallyReparse(source, out byte[] canonical);

        // Values must survive: this shape is legal TOML and the emitter must not flatten it
        // into a duplicate key or drop the header.
        Assert.Equal("red", re["fruit"]["apple"]["color"].Get<string>());
        Assert.True(re["fruit"]["apple"]["texture"]["smooth"].Get<bool>());
        Assert.Equal("red", re["fruit"]["apple"]["color"].Get<string>());

        string text = TestUtil.Str(canonical);
        Assert.Contains("[fruit]", text);
        Assert.Contains("apple.color = \"red\"", text);
        Assert.Contains("[fruit.apple.texture]", text);
        Assert.Contains("smooth = true", text);
    }

    [Fact]
    public void CanonicalKeepsEachArrayOfTablesElementUnderADottedKey()
    {
        const string source = """
            [fruit]
            apple.color = "red"

            [[fruit.apple.seeds]]
            size = 1
            [fruit.apple.seeds.details]
            ripe = true

            [[fruit.apple.seeds]]
            size = 2
            [fruit.apple.seeds.details]
            ripe = false
            """;

        using var re = CanonicallyReparse(source, out byte[] canonical);

        Assert.Equal("red", re["fruit"]["apple"]["color"].Get<string>());
        TomlNode seeds = re["fruit"]["apple"]["seeds"];
        Assert.Equal(2, seeds.Count);
        Assert.Equal(1L, seeds[0]["size"].Get<long>());
        Assert.True(seeds[0]["details"]["ripe"].Get<bool>());
        Assert.Equal(2L, seeds[1]["size"].Get<long>());
        Assert.False(seeds[1]["details"]["ripe"].Get<bool>());
        Assert.Equal(canonical, re.ToUtf8Bytes(TomlWriteMode.Canonical));
    }

    [Fact]
    public void CanonicalWritesAllAssignmentsBeforeHeadersUnderADottedKey()
    {
        const string source = """
            [fruit]
            apple.color = "red"
            age = 2
            pear.color = "green"

            [fruit.apple.info]
            ripe = true

            [fruit.apple.implicit.details]
            size = 3
            """;

        using var re = CanonicallyReparse(source, out byte[] canonical);

        TomlNode fruit = re["fruit"];
        Assert.Equal(2L, fruit["age"].Get<long>());
        Assert.Equal("green", fruit["pear"]["color"].Get<string>());
        Assert.True(fruit["apple"]["info"]["ripe"].Get<bool>());
        Assert.Equal(3L, fruit["apple"]["implicit"]["details"]["size"].Get<long>());
        Assert.Equal(canonical, re.ToUtf8Bytes(TomlWriteMode.Canonical));
    }

    [Fact]
    public void CanonicalHandlesHeaderExtendedAfterDottedKeyAtRoot()
    {
        using var re = CanonicallyReparse("a.b = 1\n[a.c]\nd = 2\n", out byte[] canonical);

        Assert.Equal(1L, re["a"]["b"].Get<long>());
        Assert.Equal(2L, re["a"]["c"]["d"].Get<long>());
    }

    // ------------------------------------------------------------------
    // Whole-document shapes
    // ------------------------------------------------------------------

    [Fact]
    public void CanonicalHandlesArrayOfTablesPlusNestedTables()
    {
        const string source =
            "[[teams]]\r\n" +
            "name = \"a\"        # c1\r\n" +
            "[[teams]]\r\n" +
            "name = \"b\"\r\n" +
            "\r\n" +
            "[a.b]\r\n" +
            "x = 1\r\n" +
            "\r\n" +
            "[d.e]\r\n" +
            "y = 2\r\n";

        using var re = CanonicallyReparse(source, out byte[] canonical);

        Assert.Equal("b", re["teams"]["name"].Get<string>());
        Assert.Equal(1L, re["a"]["b"]["x"].Get<long>());
        Assert.Equal(2L, re["d"]["e"]["y"].Get<long>());
    }

    [Fact]
    public void CanonicalHandlesNestedHeaders()
    {
        using var re = CanonicallyReparse("[t]\n[t.u]\nx = 1\n[t.v]\ny = 2\n", out byte[] canonical);

        Assert.Equal(1L, re["t"]["u"]["x"].Get<long>());
        Assert.Equal(2L, re["t"]["v"]["y"].Get<long>());
    }

    [Fact]
    public void CanonicalHandlesContainersOnOneLine()
    {
        using var re = CanonicallyReparse(
            "arr = [\n  1, # c\n  2,\n]\nit = { a = 1, b = \"x\" }\n",
            out byte[] canonical);

        Assert.Equal(2, re["arr"].Count);
        Assert.Equal(2L, re["arr"][1].Get<long>());
        Assert.Equal(1L, re["it"]["a"].Get<long>());
        Assert.Equal("x", re["it"]["b"].Get<string>());
    }

    [Fact]
    public void CanonicalHandlesMultilineStrings()
    {
        using var re = CanonicallyReparse(
            "ml = \"\"\"\nline1\nline2\"\"\"\nmlit = '''\nraw\\nx'''\n",
            out byte[] canonical);

        Assert.Equal("line1\nline2", re["ml"].Get<string>());
        Assert.Equal("raw\\nx", re["mlit"].Get<string>());
    }

    [Fact]
    public void CanonicalHandlesToml11Features()
    {
        using var re = CanonicallyReparse(
            "x = \"\\x41\\e\"\ny = [1,]\nz = { a = 1, }\nt = 07:32\n",
            out byte[] canonical);

        Assert.Equal("A\u001B", re["x"].Get<string>());
        Assert.Equal(1, re["y"].Count);
        Assert.Equal(1L, re["z"]["a"].Get<long>());
        Assert.Equal("07:32", re["t"].GetDateTimeRaw());
    }

    [Fact]
    public void CanonicalOfEmptyDocumentIsEmpty()
    {
        using var original = TomlDocument.Parse("");
        Assert.Empty(original.ToUtf8Bytes(TomlWriteMode.Canonical));
    }

    [Fact]
    public void CanonicalPreservesKeyQuoting()
    {
        using var re = CanonicallyReparse("\"a.b\" = 1\n", out byte[] canonical);

        Assert.Equal("\"a.b\" = 1\n", TestUtil.Str(canonical));
        Assert.Equal(1L, re["a.b"].Get<long>());
    }

    [Fact]
    public void CanonicalPreservesScalarLexemes()
    {
        using var original = TomlDocument.Parse("a = 0xFF\nb = 1_000\nc = 'lit'\n");
        string text = TestUtil.Str(original.ToUtf8Bytes(TomlWriteMode.Canonical));

        // Documented behaviour: scalars are copied, not re-encoded.
        Assert.Contains("0xFF", text);
        Assert.Contains("1_000", text);
        Assert.Contains("'lit'", text);
    }

    // ------------------------------------------------------------------
    // Fixed point / idempotence
    // ------------------------------------------------------------------

    public static TheoryData<string, string> ReparseCases => new()
    {
        { "aot x2", "[[t]]\nn = \"a\"\n[[t]]\nn = \"b\"\n" },
        { "dotted", "a.b.c = 1\na.b.d = 2\n" },
        { "dotted+header", "[fruit]\napple.color = \"red\"\n\n[fruit.apple.texture]\nsmooth = true\n" },
        { "implicit then dotted", "[fruit.first.branch]\nx = 1\n[fruit.apple.info]\nripe = true\n[fruit]\napple.color = \"red\"\n" },
        { "mixed", "r = 1\n[t]\nq = 2\n[[a]]\nn = 1\n[[a]]\nn = 2\n" },
        { "nested headers", "[t]\n[t.u]\nx = 1\n[t.v]\ny = 2\n" },
        { "containers", "arr = [\n 1, # c\n 2,\n]\nit = { a = 1, b = \"x\" }\n" },
        { "aot nested", "[[a.b]]\nx = 1\n[[a.b]]\nx = 2\n" },
        { "crlf", "[[teams]]\r\nname=\"a\"        # c1\r\n[[teams]]\r\nname=\"b\"\r\n\r\n[a.b]\r\nx=1\r\n\r\n[d.e]\r\ny=2\r\n" },
        { "strings", "s = 'lit\\n'\nml = \"\"\"\nline1\nline2\"\"\"\n" },
    };

    [Theory]
    [MemberData(nameof(ReparseCases))]
    public void CanonicalOutputIsAParseableFixedPoint(string name, string source)
    {
        Assert.False(string.IsNullOrEmpty(name));

        using var first = TomlDocument.Parse(source);
        byte[] canonical = first.ToUtf8Bytes(TomlWriteMode.Canonical);

        // Parseable by our own parser.
        using var reparsed = TomlDocument.Parse(canonical);

        // Emitting the reparsed document changes nothing.
        byte[] twice = reparsed.ToUtf8Bytes(TomlWriteMode.Canonical);

        Assert.Equal(TestUtil.Visible(canonical), TestUtil.Visible(twice));
    }

    [Fact]
    public void CanonicalOfEditedDocumentReflectsTheEdit()
    {
        using var doc = TomlDocument.Parse("# c\r\na = 1\r\n[t]\r\nb = 2\r\n");
        doc.Root["a"] = 5L;

        string text = TestUtil.Str(doc.ToUtf8Bytes(TomlWriteMode.Canonical));

        Assert.Equal("a = 5\n\n[t]\nb = 2\n", text);
    }
}
