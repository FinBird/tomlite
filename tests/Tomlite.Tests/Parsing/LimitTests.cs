using System.Text;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Resource limits (CONTRACTS §3.8). Every exceeded <see cref="TomlParseOptions"/> budget must
/// surface as <see cref="TomlResourceLimitException"/>, and each limit is tested at its boundary
/// so off-by-one regressions are caught.
/// </summary>
public class LimitTests
{
    // ------------------------------------------------------------------
    // File size
    // ------------------------------------------------------------------

    [Fact]
    public void FileSizeOverLimitThrows()
    {
        var options = new TomlParseOptions { MaxFileSize = 10 };

        Assert.Throws<TomlResourceLimitException>(
            () => TomlDocument.Parse("a = 123456789\n", options));
    }

    [Fact]
    public void FileSizeAtExactlyTheLimitIsAccepted()
    {
        const string source = "a = 1\n";
        var options = new TomlParseOptions { MaxFileSize = Encoding.UTF8.GetByteCount(source) };

        using var doc = TomlDocument.Parse(source, options);
        Assert.Equal(1L, doc["a"].Get<long>());
    }

    [Fact]
    public void FileSizeLimitCountsBytesNotCharacters()
    {
        // "a = \"é\"\n" is 8 characters but 9 UTF-8 bytes.
        const string source = "a = \"é\"\n";
        int byteCount = Encoding.UTF8.GetByteCount(source);

        using (var ok = TomlDocument.Parse(source, new TomlParseOptions { MaxFileSize = byteCount }))
        {
            Assert.Equal("é", ok["a"].Get<string>());
        }

        Assert.Throws<TomlResourceLimitException>(
            () => TomlDocument.Parse(source, new TomlParseOptions { MaxFileSize = byteCount - 1 }));
    }

    [Fact]
    public void NegativeFileSizeLimitDisablesTheCheck()
    {
        var options = new TomlParseOptions { MaxFileSize = -1 };
        using var doc = TomlDocument.Parse("a = 1\n", options);

        Assert.Equal(1L, doc["a"].Get<long>());
    }

    // ------------------------------------------------------------------
    // Nesting depth
    // ------------------------------------------------------------------

    [Fact]
    public void DeeplyNestedArraysOverLimitThrow()
    {
        var options = new TomlParseOptions { MaxDepth = 8 };
        string source = "a = " + new string('[', 12) + "1" + new string(']', 12) + "\n";

        Assert.Throws<TomlResourceLimitException>(() => TomlDocument.Parse(source, options));
    }

    [Fact]
    public void DeeplyNestedInlineTablesOverLimitThrow()
    {
        var options = new TomlParseOptions { MaxDepth = 8 };

        var sb = new StringBuilder("a = ");
        for (int i = 0; i < 12; i++)
        {
            sb.Append("{ x = ");
        }
        sb.Append('1');
        for (int i = 0; i < 12; i++)
        {
            sb.Append(" }");
        }
        sb.Append('\n');
        string source = sb.ToString();

        Assert.Throws<TomlResourceLimitException>(() => TomlDocument.Parse(source, options));
    }

    [Fact]
    public void DefaultDepthLimitRejectsExtremelyDeepNesting()
    {
        string source = "a = " + new string('[', 300) + "1" + new string(']', 300) + "\n";

        Assert.Throws<TomlResourceLimitException>(() => TomlDocument.Parse(source));
    }

    [Fact]
    public void DeeplyNestedTableHeadersOverTheDefaultLimitThrow()
    {
        var sb = new StringBuilder("[");
        sb.Append(string.Join(".", Enumerable.Range(0, 70).Select(i => "t" + i)));
        sb.Append("]\nx = 1\n");

        Assert.Throws<TomlResourceLimitException>(() => TomlDocument.Parse(sb.ToString()));
    }

    [Fact]
    public void DepthBelowTheLimitIsAccepted()
    {
        var options = new TomlParseOptions { MaxDepth = 8 };
        string source = "a = " + new string('[', 8) + "1" + new string(']', 8) + "\n";

        using var doc = TomlDocument.Parse(source, options);
        Assert.Equal(TomlKind.Array, doc["a"].Kind);
    }

    [Fact]
    public void DeepNestingIsAlsoRejectedOnWrite()
    {
        using var doc = TomlDocument.Create();

        // A 200-level table header exceeds MaxDepth; the commit-time re-parse rejects it.
        var segments = Enumerable.Range(0, 200).Select(i => "k" + i).ToArray();
        Assert.ThrowsAny<TomlException>(() => doc.EnsureTable(segments));
    }

    // ------------------------------------------------------------------
    // Token length
    // ------------------------------------------------------------------

    [Fact]
    public void TokenOverLimitThrows()
    {
        var options = new TomlParseOptions { MaxTokenLength = 10 };

        Assert.Throws<TomlResourceLimitException>(
            () => TomlDocument.Parse("a = \"" + new string('x', 40) + "\"\n", options));
    }

    [Fact]
    public void TokenAtTheBoundaryIsAccepted()
    {
        var options = new TomlParseOptions { MaxTokenLength = 10 };

        using var doc = TomlDocument.Parse("a = \"12345678\"\n", options);
        Assert.Equal("12345678", doc["a"].Get<string>());
    }

    [Fact]
    public void TokenJustOverTheBoundaryThrows()
    {
        var options = new TomlParseOptions { MaxTokenLength = 10 };

        Assert.Throws<TomlResourceLimitException>(
            () => TomlDocument.Parse("a = \"123456789\"\n", options));
    }

    [Fact]
    public void LongMultilineStringIsAlsoLimited()
    {
        var options = new TomlParseOptions { MaxTokenLength = 16 };
        string source = "a = \"\"\"\n" + new string('y', 100) + "\"\"\"\n";

        Assert.Throws<TomlResourceLimitException>(() => TomlDocument.Parse(source, options));
    }

    // ------------------------------------------------------------------
    // Node count
    // ------------------------------------------------------------------

    [Fact]
    public void TooManyNodesThrows()
    {
        var options = new TomlParseOptions { MaxNodeCount = 5 };
        string source = "a = 1\nb = 2\nc = 3\nd = 4\ne = 5\nf = 6\n";

        Assert.Throws<TomlResourceLimitException>(() => TomlDocument.Parse(source, options));
    }

    [Fact]
    public void NodeCountUnderTheLimitIsAccepted()
    {
        var options = new TomlParseOptions { MaxNodeCount = 5 };

        using var doc = TomlDocument.Parse("a = 1\nb = 2\nc = 3\nd = 4\n", options);
        Assert.Equal(4L, doc["d"].Get<long>());
    }

    // ------------------------------------------------------------------
    // Interaction with other paths
    // ------------------------------------------------------------------

    [Fact]
    public void LimitExceptionIsNotASyntaxException()
    {
        var options = new TomlParseOptions { MaxFileSize = 1 };

        var ex = Assert.Throws<TomlResourceLimitException>(() => TomlDocument.Parse("a = 1\n", options));
        Assert.IsNotType<TomlSyntaxException>(ex);
        Assert.Contains("exceeds", ex.Message);
    }

    [Fact]
    public void LimitsSurviveEditing()
    {
        // A document parsed with relaxed limits stays editable because commits reuse options.
        var options = new TomlParseOptions { MaxDepth = 200 };
        string source = "a = " + new string('[', 100) + "1" + new string(']', 100) + "\n";

        using var doc = TomlDocument.Parse(source, options);
        doc.Root["b"] = 2L;

        using var reread = TomlDocument.Parse(doc.ToUtf8Bytes(), options);
        Assert.Equal(2L, reread["b"].Get<long>());
    }

    [Fact]
    public void EditsThatWouldExceedTheLimitAreRejected()
    {
        // The commit re-parses with the document's options, so an edit that pushes the
        // document past MaxNodeCount must fail instead of producing an unparseable file.
        // The root pseudo-node counts too: 3 keys + root = 4 nodes, so a budget of 5 allows
        // exactly one more key.
        var options = new TomlParseOptions { MaxNodeCount = 5 };

        using var doc = TomlDocument.Parse("a = 1\nb = 2\nc = 3\n", options);
        doc.Root["d"] = 4L;

        Assert.Throws<TomlResourceLimitException>(() => doc.Root["e"] = 5L);
        Assert.Equal(4L, doc.Root["d"].Get<long>());
    }
}
