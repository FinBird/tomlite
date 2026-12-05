using Xunit;

namespace Tomlite.Tests;

public class ParserCapacityTests
{
    [Fact]
    public void LargeSparseSource_DoesNotPreallocateThousandsOfChildSlots()
    {
        string text = "#" + new string('x', 40 * 1024) + "\n[section]\nx = 1\n";
        using var doc = TomlDocument.Parse(text);

        Assert.Equal(3, doc.ParseResult.NodeCount);
        Assert.InRange(doc.ChildIndex.EnsureCapacity(0), 2, 7);
        Assert.Equal(text, doc.ToTomlString());
        Assert.Equal(1L, doc.Get<long>("section", "x"));
    }

    [Fact]
    public void SparseMarkerScan_DoesNotChangeArrayOrDottedKeySemantics()
    {
        string text = "#" + new string('x', 40 * 1024) + "\n"
            + "[[a.b]]\nv = [1, [{ c.d = 2 }], 3]\n"
            + "[[a.b]]\nv = [4]\n";
        using var doc = TomlDocument.Parse(text);

        var tables = doc["a"]["b"];
        Assert.Equal(2, tables.Count);
        Assert.Equal(2L, tables[0]["v"][1][0]["c"]["d"].Get<long>());
        Assert.Equal(4L, tables[^1]["v"][0].Get<long>());
        Assert.Equal(text, doc.ToTomlString());
    }

    // _scalarOverrides has no direct test: the builder guards it with an invariant
    // check (entries can never outnumber recorded scalar elements) that legal input
    // cannot reach, so it is exercised only as a regression tripwire.

    [Fact]
    public void ExactlySparseMarkerLimit_StillAppliesCapacityCap()
    {
        // 40 KB of marker-free comment plus 128 "kN = N" statements: exactly
        // SparseMarkerLimit '=' markers. The count must succeed and the cap must
        // apply — only the 129th marker abandons the scan.
        var lines = new List<string> { "#" + new string('x', 40 * 1024) };
        for (int i = 0; i < 128; i++) lines.Add($"k{i} = {i}");
        string text = string.Join("\n", lines) + "\n";
        using var doc = TomlDocument.Parse(text);

        Assert.Equal(129, doc.ParseResult.NodeCount);
        // Capped tier: sized for the 128 markers, an order of magnitude below the
        // ~2.6K slots the length heuristic would request for a 42 KB source.
        Assert.InRange(doc.ChildIndex.EnsureCapacity(0), 128, 256);
        Assert.Equal(127L, doc.Get<long>("k127"));
        Assert.Equal(text, doc.ToTomlString());
    }

    [Fact]
    public void SparseMarkerLimitPlusOne_FallsBackToLengthHeuristic()
    {
        // One marker past the limit abandons the sparse scan: capacity comes from the
        // length heuristic (42 KB / 16) instead of the marker count.
        var lines = new List<string> { "#" + new string('x', 40 * 1024) };
        for (int i = 0; i < 129; i++) lines.Add($"k{i} = {i}");
        string text = string.Join("\n", lines) + "\n";
        using var doc = TomlDocument.Parse(text);

        Assert.Equal(130, doc.ParseResult.NodeCount);
        Assert.InRange(doc.ChildIndex.EnsureCapacity(0), 2500, 5000);
        Assert.Equal(128L, doc.Get<long>("k128"));
        Assert.Equal(text, doc.ToTomlString());
    }

    [Fact]
    public void MarkerRichComment_DoesNotCapCapacityAndKeepsSemantics()
    {
        // 129 '=' characters inside one comment: they count toward the scan (it
        // abandons — comment markers are not skipped, so they cannot make the scan
        // succeed early) while the document itself holds a single value. Capacity
        // must come from the length heuristic, and semantics must be unaffected.
        string text = "#" + new string('x', 20 * 1024) + new string('=', 129)
            + new string('x', 20 * 1024) + "\na = 1\n";
        using var doc = TomlDocument.Parse(text);

        Assert.Equal(2, doc.ParseResult.NodeCount);
        Assert.InRange(doc.ChildIndex.EnsureCapacity(0), 2500, 5000);
        Assert.Equal(1L, doc.Get<long>("a"));
        Assert.Equal(text, doc.ToTomlString());
    }
}
