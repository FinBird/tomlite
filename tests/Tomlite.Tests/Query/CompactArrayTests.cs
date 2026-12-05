using System.Runtime.CompilerServices;
using System.Text;
using Xunit;

namespace Tomlite.Tests;

public class CompactArrayTests
{
    [Fact]
    public void ScalarElementsUseCompactSegmentsAndStillCountTowardsLimits()
    {
        // A3: scalar elements carry only the value span (8 B); parent/sibling are derived
        // from ownership runs + sparse overrides, so nothing else is stored per element.
        Assert.Equal(8, Unsafe.SizeOf<ScalarArrayEntry>());
        string text = "a=[" + string.Join(',', Enumerable.Range(0, 9000)) + "]";
        using var doc = TomlDocument.Parse(text);
        Assert.Equal(2, doc.ParseResult.NodeCount);
        Assert.Equal(9002, doc.ParseResult.LogicalNodeCount);
        Assert.Equal(9000, doc["a"].Count);
        Assert.Equal(0, doc["a"][0].Get<int>());
        Assert.Equal(4096, doc["a"][4096].Get<int>());
        Assert.Equal(8999, doc["a"][^1].Get<int>());
        Assert.Throws<TomlResourceLimitException>(() => TomlDocument.Parse(text,
            new TomlParseOptions { MaxNodeCount = 9001 }));
        using var exact = TomlDocument.Parse(text, new TomlParseOptions { MaxNodeCount = 9002 });
        Assert.Equal(9000, exact["a"].Count);
    }

    [Fact]
    public void MixedArrayCheckpointsPreserveOrderAndNestedOwnership()
    {
        string text = "a=[" + string.Join(',', Enumerable.Range(0, 300)
            .Select(i => i % 3 == 0 ? $"{{v={i}}}" : i % 3 == 1 ? $"[{i}]" : i.ToString())) + "]";
        using var doc = TomlDocument.Parse(text);
        Assert.Equal(300, doc["a"].Count);
        for (int i = 299; i >= 0; i--)
        {
            var element = doc["a"][i];
            int value = i % 3 == 0 ? element["v"].Get<int>() : i % 3 == 1 ? element[0].Get<int>() : element.Get<int>();
            Assert.Equal(i, value);
        }
        Assert.Equal(300, doc["a"].Elements.CountElements());
        Assert.Equal(Encoding.UTF8.GetBytes(text), doc.ToUtf8Bytes());
        using var canonical = TomlDocument.Parse(doc.ToUtf8Bytes(TomlWriteMode.Canonical));
        Assert.Equal(300, canonical["a"].Count);
    }

    [Fact]
    public void CompactScalarReplacementKeepsOtherBytesAndRebuildsIndices()
    {
        const string text = "# head\r\na = [ 1, # first\r\n 2, 3 ] # tail\r\n";
        using var doc = TomlDocument.Parse(text);
        var oldCursor = doc["a"][1];
        doc["a"][1] = 12345;
        Assert.Equal(text.Replace(" 2,", " 12345,"), doc.ToTomlString());
        Assert.Equal(12345, oldCursor.Get<int>());
        Assert.Equal(3, doc["a"].Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => doc["a"][-1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => doc["a"][3]);
    }

    [Fact]
    public void ArrayOfTablesUsesRecordedCountsAndBoundedIndexCheckpoints()
    {
        string text = string.Concat(Enumerable.Range(0, 2000).Select(i => $"[[s]]\nid={i}\n"));
        using var doc = TomlDocument.Parse(text);
        var array = doc["s"];
        var index = doc.ParseResult.Arrays![array.ResolveNodeId()];
        Assert.Equal(2000, index.Count);
        Assert.NotNull(index.Checkpoints);
        int expected = 0;
        foreach (var element in array.Elements) Assert.Equal(expected++, element["id"].Get<int>());
        Assert.Equal(2000, expected);
        Assert.Equal(1999, array[^1]["id"].Get<int>());
    }

    [Fact]
    public void ParentOfPendingChildRetainsItsElementMarker()
    {
        using var doc = TomlDocument.Create();
        var element = doc["s"].AppendTable();
        element["id"] = 7;
        var parent = element["id"].Parent;
        Assert.Equal(7, parent["id"].Get<int>());
        Assert.Equal(1, parent.Count);
    }

    [Fact]
    public void ImplicitLastAoTKeyWriteMatchesReadWithinAnExplicitElement()
    {
        using var doc = TomlDocument.Parse("[[s]]\n[[s.t]]\nid=1\n[[s.t]]\nid=2\n[[s]]\n[[s.t]]\nid=3\n");
        var first = doc["s"][0];
        Assert.Equal(2, first["t"]["id"].Get<int>());
        first["t"]["id"] = 4;
        Assert.Equal(1, first["t"][0]["id"].Get<int>());
        Assert.Equal(4, first["t"][1]["id"].Get<int>());
        Assert.Equal(3, doc["s"][1]["t"][0]["id"].Get<int>());
    }

    [Fact]
    public void OversizedByteInputIsRejectedBeforeDefensiveCopy()
    {
        byte[] input = new byte[2 * 1024 * 1024];
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<TomlResourceLimitException>(() => TomlDocument.Parse(input));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 64 * 1024);
    }

    [Theory]
    [InlineData("[a.b.c]\n[a]\nb.x=2\n[a.b]\n")]
    [InlineData("[a.b.c.d]\n[a]\nb.x=2\n[a.b]\n")]
    public void ImplicitTableDefinedByDottedKeyCannotBeRedefined(string text)
    {
        var exception = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(text));
        Assert.Equal(TomlErrorCode.InvalidTableRedefinition, exception.Code);
    }

    [Theory]
    [InlineData("[a.b.c]\n[a]\nb.x=2\n")]
    [InlineData("[a.b.c]\n[a.b]\nx=2\n")]
    [InlineData("[a.b.c]\n[a]\nb.x=2\n[a.b.new]\nx=3\n")]
    public void LegalImplicitTableDefinitionsStillRoundTrip(string text)
    {
        using var doc = TomlDocument.Parse(text);
        Assert.Equal(text, doc.ToTomlString());
        using var re = TomlDocument.Parse(doc.ToUtf8Bytes(TomlWriteMode.Canonical));
        Assert.True(re["a"].Exists);
    }
}

internal static class ArrayElementTestExtensions
{
    public static int CountElements(this ArrayElementEnumerator elements)
    {
        int count = 0;
        foreach (var element in elements) count++;
        return count;
    }
}
