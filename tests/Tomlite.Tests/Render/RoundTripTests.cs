using System.Text;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Invariant I01 (CONTRACTS §4): an unedited document renders back to exactly its input bytes.
/// This is the property that makes the library usable for comment-preserving config editing,
/// so it is exercised with BOMs, both newline conventions, non-ASCII comments and multi-line
/// strings (where a sloppy writer would normalize indentation or escapes).
/// </summary>
public class RoundTripTests
{
    public static TheoryData<string, string> Documents => new()
    {
        {
            "crlf with Chinese comments",
            "# Concord 用户配置\r\nschema_version = 1\r\n\r\n[ui]\r\ntheme = \"dark\"        # 用户主题\r\nwindow_width = 960\r\n\r\n[cache]\r\nenabled = true\r\n"
        },
        {
            "lf document",
            "# header\na = 1\n\n[t]\nb = \"x\"\n"
        },
        {
            "no trailing newline",
            "a = 1\n[t]\nb = 2"
        },
        {
            "mixed indentation and blank lines",
            "\n\n  a = 1\n\t b = 2\n\n\n# comment\n\n"
        },
        {
            "multiline basic string",
            "s = \"\"\"\nline one\n  line two\\t\"\"\"\n"
        },
        {
            "multiline literal string",
            "s = '''\nraw \\n kept\n'''\n"
        },
        {
            "escapes preserved verbatim",
            "a = \"\\u00e9\\t\\n\\\\\"\nb = '\\n not an escape'\n"
        },
        {
            "arrays with comments and trailing commas",
            "a = [\n  1, # first\n  2,\n]\nb = [1,2,3]\n"
        },
        {
            "inline tables and array of tables",
            "x = { a = 1, b = { c = 2 } }\n\n[[t]]\nn = 1\n\n[[t]]\nn = 2\n"
        },
        {
            "numbers keep their lexical form",
            "a = 0xFF\nb = 1_000_000\nc = 6.02e23\nd = -0.0\ne = inf\nf = nan\n"
        },
        {
            "date-times keep their lexical form",
            "a = 1979-05-27T07:32:00Z\nb = 1979-05-27 07:32:00.999999\nc = 07:32\n"
        },
        {
            "comment-only document",
            "# just a comment\n"
        },
        {
            "empty document",
            ""
        },
        {
            "empty quoted key and quoted dots",
            "\"\" = 1\n\"a.b\" = 2\n['c.d']\ne = 3\n"
        },
    };

    [Theory]
    [MemberData(nameof(Documents))]
    public void UneditedDocumentRoundTripsByteForByte(string name, string source)
    {
        Assert.False(string.IsNullOrEmpty(name));

        using var doc = TomlDocument.Parse(source);
        byte[] expected = TestUtil.Utf8(source);
        byte[] actual = doc.ToUtf8Bytes();

        TestUtil.AssertBytesEqual(expected, actual);
    }

    [Fact]
    public void BomIsPreservedByteForByte()
    {
        byte[] source = TestUtil.WithBom("# 注释\r\na = 1\r\n[t]\r\nb = \"x\"\r\n");

        using var doc = TomlDocument.Parse(source);
        byte[] actual = doc.ToUtf8Bytes();

        TestUtil.AssertBytesEqual(source, actual);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, actual.Take(3).ToArray());
    }

    [Fact]
    public void CrlfDocumentRoundTripsWithoutAnyLfNormalisation()
    {
        const string source = "[a]\r\nx = 1\r\n\r\n[b]\r\ny = 2\r\n";

        using var doc = TomlDocument.Parse(source);
        string text = TestUtil.Str(doc.ToUtf8Bytes());

        Assert.Equal(source, text);
        Assert.DoesNotContain("\n", text.Replace("\r\n", string.Empty));
    }

    [Fact]
    public void LfDocumentRoundTripsWithoutAnyCrInjection()
    {
        const string source = "[a]\nx = 1\n\n[b]\ny = 2\n";

        using var doc = TomlDocument.Parse(source);

        Assert.Equal(source, TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.DoesNotContain('\r', TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void ToBytesReturnsADefensiveCopy()
    {
        using var doc = TomlDocument.Parse("a = 1\n");

        byte[] first = doc.ToUtf8Bytes();
        first[0] = (byte)'Z';

        Assert.Equal("a = 1\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void RepeatedToBytesIsStable()
    {
        using var doc = TomlDocument.Parse("# c\r\na = 1\r\n[t]\r\nb = \"x\"\r\n");

        byte[] first = doc.ToUtf8Bytes();
        byte[] second = doc.ToUtf8Bytes();

        TestUtil.AssertBytesEqual(first, second);
    }

    [Fact]
    public void UneditedDocumentOpenedFromFileRoundTripsThroughFile()
    {
        using var temp = new TempDirectory();
        string path = temp.File("roundtrip.toml");
        byte[] source = TestUtil.WithBom("# 中文\r\nschema_version = 1\r\n\r\n[ui]\r\ntheme = \"dark\"        # 用户主题\r\n");

        File.WriteAllBytes(path, source);

        using (var doc = TomlFile.Open(path))
        {
            doc.Save(path);
        }

        TestUtil.AssertBytesEqual(source, File.ReadAllBytes(path));
    }

    [Fact]
    public void ParseThenEditThenParseAgainKeepsContentEquivalent()
    {
        const string source = "# c\na = 1\n[t]\nb = 2\n";

        using var first = TomlDocument.Parse(source);
        first.Root["a"] = 5L;
        byte[] edited = first.ToUtf8Bytes();

        using var second = TomlDocument.Parse(edited);
        Assert.Equal(5L, second["a"].Get<long>());
        Assert.Equal(2L, second["t"]["b"].Get<long>());
        Assert.Contains("# c", TestUtil.Str(edited));

        // Now the edited document is itself a fixed point.
        TestUtil.AssertBytesEqual(edited, second.ToUtf8Bytes());
    }

    [Fact]
    public void Utf8MultibyteContentSurvivesRoundTrip()
    {
        const string source = "greeting = \"你好，世界\"\nemoji = \"hi 👋\"\n# 另一条注释\n";

        using var doc = TomlDocument.Parse(source);
        string text = TestUtil.Str(doc.ToUtf8Bytes());

        Assert.Equal(source, text);
        Assert.Equal("你好，世界", doc["greeting"].Get<string>());
        Assert.Equal("hi 👋", doc["emoji"].Get<string>());
    }

    [Fact]
    public void FormattedWrappedArrayParsesBackWithSameElements()
    {
        const string source = "nums = [1, 22, 333] # keep\n";
        var options = new TomlFormatOptions { ArrayWrapWidth = 10 };

        byte[] formatted;
        using (var doc = TomlDocument.Parse(source))
        {
            formatted = doc.ToUtf8Bytes(TomlWriteMode.Format, options);
        }

        // The re-flowed array (element-per-line with trailing commas) re-parses to the
        // same elements, keeps its comment, and is a fixed point of Format.
        using var reparsed = TomlDocument.Parse(formatted);
        TomlNode nums = reparsed["nums"];
        Assert.Equal(3, nums.Count);
        Assert.Equal(1L, nums[0].Get<long>());
        Assert.Equal(22L, nums[1].Get<long>());
        Assert.Equal(333L, nums[2].Get<long>());
        Assert.Contains("# keep", TestUtil.Str(formatted));

        using var roundTwo = TomlDocument.Parse(formatted);
        TestUtil.AssertBytesEqual(formatted, roundTwo.ToUtf8Bytes(TomlWriteMode.Format, options));
    }

    [Fact]
    public void AlignedEqualsOutputParsesBackAndIsFormatFixedPoint()
    {
        const string source = "a = 1\nbbbb = 2\n";
        var options = new TomlFormatOptions { AlignEquals = true };

        byte[] formatted;
        using (var doc = TomlDocument.Parse(source))
        {
            formatted = doc.ToUtf8Bytes(TomlWriteMode.Format, options);
        }

        using var reparsed = TomlDocument.Parse(formatted);
        Assert.Equal(1L, reparsed["a"].Get<long>());
        Assert.Equal(2L, reparsed["bbbb"].Get<long>());

        // The padded output is itself stable: a second format pads nothing further.
        using var roundTwo = TomlDocument.Parse(formatted);
        TestUtil.AssertBytesEqual(formatted, roundTwo.ToUtf8Bytes(TomlWriteMode.Format, options));
    }
}
