using System.Text;
using Tomlite;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Regression tests for the unified key/index cursor path (TomlNodePath).
/// Covers the historical anchor-loss family of bugs: nested array indexing
/// (n=[[1,2]] -> n[0][1]), inline-table sub-keys inside arrays (a=[{b=1}] ->
/// a[0].b), arbitrary interleaved key/index levels (AoT inside AoT, arrays of
/// inline tables, mixed depth), Entries/Elements staying anchored to their
/// element, stale cursors re-resolving after edits, real bounds (negative and
/// past-the-end) and pending AppendTable staging through nested keys.
/// </summary>
public class CursorRegressionTests
{
    // ------------------------------------------------------------------
    // Nested arrays: n = [[1, 2]] — n[0][1]
    // ------------------------------------------------------------------

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(0, 1, 2)]
    public void NestedArray_ReadsEveryPosition(int outer, int inner, int expected)
    {
        using var doc = TomlDocument.Parse("n = [[1, 2]]\n");
        Assert.Equal(expected, doc["n"][outer][inner].Get<int>());
        Assert.Equal(TomlKind.Integer, doc["n"][outer][inner].Kind);
    }

    [Fact]
    public void NestedArray_ChainedCursorMatchesDirectNavigation()
    {
        using var doc = TomlDocument.Parse("n = [[1, 2]]\n");
        var n0 = doc["n"][0];
        Assert.Equal(doc["n"][0][1].Get<int>(), n0[1].Get<int>());
        Assert.True(n0[1].Equals(doc["n"][0][1]));
    }

    [Theory]
    [InlineData(0, 0, 10)]
    [InlineData(0, 1, 20)]
    public void NestedArray_WritesEveryPosition(int outer, int inner, int newValue)
    {
        using var doc = TomlDocument.Parse("n = [[1, 2]]\n");
        doc["n"][outer][inner] = newValue;

        Assert.Equal(newValue, doc["n"][outer][inner].Get<int>());
        var updated = TomlDocument.Parse(doc.ToTomlString());
        Assert.Equal(newValue, updated["n"][outer][inner].Get<int>());
    }

    [Fact]
    public void NestedArray_WriteThroughChainedCursorPersists()
    {
        using var doc = TomlDocument.Parse("n = [[1, 2]]\n");
        var n0 = doc["n"][0];
        n0[1] = 9;

        Assert.Equal(9, doc["n"][0][1].Get<int>());
        Assert.Equal("n = [[1, 9]]\n", doc.ToTomlString());
    }

    [Fact]
    public void NestedArray_CountReportsInnerLength()
    {
        using var doc = TomlDocument.Parse("n = [[1, 2, 3], [4]]\n");
        Assert.Equal(2, doc["n"].Count);
        Assert.Equal(3, doc["n"][0].Count);
        Assert.Equal(1, doc["n"][1].Count);
        Assert.Equal(4, doc["n"][1][0].Get<int>());
    }

    // ------------------------------------------------------------------
    // Three-deep arrays
    // ------------------------------------------------------------------

    [Fact]
    public void TripleNestedArray_ReadsWritesAllDepths()
    {
        using var doc = TomlDocument.Parse("m = [[[1, 2], [3, 4]], [[5, 6]]]\n");

        Assert.Equal(1, doc["m"][0][0][0].Get<int>());
        Assert.Equal(6, doc["m"][1][0][1].Get<int>());

        doc["m"][1][0][1] = 60;
        Assert.Equal(60, doc["m"][1][0][1].Get<int>());
        Assert.Equal(1, doc["m"][0][0][0].Get<int>()); // earlier positions untouched
        Assert.Equal("m = [[[1, 2], [3, 4]], [[5, 60]]]\n", doc.ToTomlString());
    }

    // ------------------------------------------------------------------
    // Inline tables inside arrays: a = [{b = 1}]
    // ------------------------------------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void InlineTableInArray_SubKeyRead(int index)
    {
        using var doc = TomlDocument.Parse("a = [{b = 1}, {b = 2}, {b = 3}]\n");
        var element = doc["a"][index];
        Assert.Equal(TomlKind.InlineTable, element.Kind);
        Assert.Equal(index + 1, element["b"].Get<int>());
        Assert.Equal(index + 1, doc["a"][index]["b"].Get<int>());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void InlineTableInArray_SubKeyWrite(int index)
    {
        using var doc = TomlDocument.Parse("a = [{b = 1}, {b = 2}, {b = 3}]\n");
        doc["a"][index]["b"] = 100 + index;

        Assert.Equal(100 + index, doc["a"][index]["b"].Get<int>());
        for (int i = 0; i < 3; i++)
        {
            int expected = i == index ? 100 + index : i + 1;
            Assert.Equal(expected, doc["a"][i]["b"].Get<int>());
        }
    }

    [Fact]
    public void InlineTableInArray_ChainedCursorWritePersists()
    {
        using var doc = TomlDocument.Parse("a = [{b = 1}]\n");
        var a0 = doc["a"][0];
        a0["b"] = 42;

        Assert.Equal(42, a0["b"].Get<int>());
        Assert.Equal("a = [{b = 42}]\n", doc.ToTomlString());
    }

    [Fact]
    public void InlineTableInArray_CountAndContainsKey()
    {
        using var doc = TomlDocument.Parse("a = [{b = 1, c = 2}]\n");
        Assert.Equal(2, doc["a"][0].Count);
        Assert.True(doc["a"][0].ContainsKey("b"));
        Assert.True(doc["a"][0].ContainsKey("c"));
        Assert.False(doc["a"][0].ContainsKey("d"));
    }

    // ------------------------------------------------------------------
    // Arbitrary interleaved key/index levels
    // ------------------------------------------------------------------

    [Fact]
    public void ArrayOfInlineTables_InsideNestedArray_MixedDepth()
    {
        using var doc = TomlDocument.Parse("t = [[{x = 1}, {x = 2}], [{x = 3}]]\n");

        Assert.Equal(2, doc["t"][0].Count);
        Assert.Equal(2, doc["t"][0][1]["x"].Get<int>());
        Assert.Equal(3, doc["t"][1][0]["x"].Get<int>());

        doc["t"][0][1]["x"] = 20;
        doc["t"][1][0]["x"] = 30;
        Assert.Equal(20, doc["t"][0][1]["x"].Get<int>());
        Assert.Equal(30, doc["t"][1][0]["x"].Get<int>());
        Assert.Equal("t = [[{x = 1}, {x = 20}], [{x = 30}]]\n", doc.ToTomlString());
    }

    [Fact]
    public void ArrayInsideAoTElement_IndexAndKeyInterleave()
    {
        using var doc = TomlDocument.Parse("""
            [[srv]]
            name = "s1"
            ports = [8001, 8002]

            [[srv]]
            name = "s2"
            ports = [9001]
            """);

        Assert.Equal(8002, doc["srv"][0]["ports"][1].Get<int>());
        Assert.Equal(9001, doc["srv"][1]["ports"][0].Get<int>());

        doc["srv"][0]["ports"][1] = 8888;
        Assert.Equal(8888, doc["srv"][0]["ports"][1].Get<int>());
        Assert.Equal(8001, doc["srv"][0]["ports"][0].Get<int>());
        Assert.Contains("8888", doc.ToTomlString());
    }

    [Fact]
    public void AoTInsideAoT_DeepMixedNavigation()
    {
        using var doc = TomlDocument.Parse("""
            [[a]]
            [[a.b]]
            x = 1

            [[a.b]]
            x = 2

            [[a]]
            [[a.b]]
            x = 3
            """);

        Assert.Equal(TomlKind.ArrayOfTables, doc["a"][0]["b"].Kind);
        Assert.Equal(2, doc["a"][0]["b"].Count);
        Assert.Equal(1, doc["a"][0]["b"][0]["x"].Get<int>());
        Assert.Equal(2, doc["a"][0]["b"][1]["x"].Get<int>());
        Assert.Equal(3, doc["a"][1]["b"][0]["x"].Get<int>());

        doc["a"][1]["b"][0]["x"] = 30;
        Assert.Equal(30, doc["a"][1]["b"][0]["x"].Get<int>());
        Assert.Equal(1, doc["a"][0]["b"][0]["x"].Get<int>());
    }

    [Fact]
    public void KeyAfterIndexAfterKey_FullInterleaveChain()
    {
        using var doc = TomlDocument.Parse("""
            [grid]
            cells = [{ meta = [10, 20] }, { meta = [30, 40] }]
            """);

        Assert.Equal(20, doc["grid"]["cells"][0]["meta"][1].Get<int>());
        Assert.Equal(40, doc["grid"]["cells"][1]["meta"][1].Get<int>());

        doc["grid"]["cells"][1]["meta"][0] = 33;
        Assert.Equal(33, doc["grid"]["cells"][1]["meta"][0].Get<int>());
        Assert.Equal(10, doc["grid"]["cells"][0]["meta"][0].Get<int>());
        Assert.Equal(40, doc["grid"]["cells"][1]["meta"][1].Get<int>());
    }

    [Fact]
    public void ScalarArrays_MixedTypesStayAnchored()
    {
        using var doc = TomlDocument.Parse("nums = [1, 2, 3]\nstrs = [\"x\", \"y\"]\n");

        Assert.Equal(1, doc["nums"][0].Get<int>());
        Assert.Equal(3, doc["nums"][2].Get<int>());
        Assert.Equal("y", doc["strs"][1].Get<string>());

        doc["nums"][2] = 30;
        Assert.Equal(30, doc["nums"][2].Get<int>());
        Assert.Equal(1, doc["nums"][0].Get<int>());
    }

    // ------------------------------------------------------------------
    // Real bounds: past-the-end and negative indices
    // ------------------------------------------------------------------

    [Fact]
    public void OutOfRangeIndex_ThrowsForArraysAndAoT()
    {
        using var doc = TomlDocument.Parse("n = [[1, 2]]\na = [{b = 1}]\n[[s]]\nk = 1\n");
        Assert.Throws<ArgumentOutOfRangeException>(() => doc["n"][1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => doc["n"][0][2]);
        Assert.Throws<ArgumentOutOfRangeException>(() => doc["a"][1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => doc["s"][1]);
    }

    [Fact]
    public void NegativeIndex_ThrowsForArraysAndAoT()
    {
        using var doc = TomlDocument.Parse("n = [[1, 2]]\n[[s]]\nk = 1\n");
        Assert.Throws<ArgumentOutOfRangeException>(() => doc["n"][-1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => doc["n"][0][-1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => doc["s"][-1]);
    }

    [Fact]
    public void FromEndIndexing_WorksThroughMixedPaths()
    {
        using var doc = TomlDocument.Parse("n = [[1, 2, 3]]\n[[s]]\nk = 1\n\n[[s]]\nk = 2\n");
        Assert.Equal(3, doc["n"][0][^1].Get<int>());
        Assert.Equal(2, doc["s"][^1]["k"].Get<int>());
    }

    [Fact]
    public void WriteToOutOfRangeIndex_Throws()
    {
        using var doc = TomlDocument.Parse("n = [[1, 2]]\n");
        Assert.Throws<ArgumentOutOfRangeException>(() => doc["n"][0][2] = 9);
        Assert.Throws<ArgumentOutOfRangeException>(() => doc["n"][0][-1] = 9);
    }

    // ------------------------------------------------------------------
    // Stale cursors: handles re-resolve after edits
    // ------------------------------------------------------------------

    [Fact]
    public void StaleCursors_ReResolveAfterEditCommit()
    {
        using var doc = TomlDocument.Parse("n = [[1, 2]]\na = [{b = 1}]\n[[s]]\nk = 1\n");

        var n01 = doc["n"][0][1];
        var a0b = doc["a"][0]["b"];
        var s0k = doc["s"][0]["k"];

        doc["n"][0][1] = 20;
        doc["a"][0]["b"] = 10;
        doc["s"][0]["k"] = 100;

        Assert.Equal(20, n01.Get<int>());
        Assert.Equal(10, a0b.Get<int>());
        Assert.Equal(100, s0k.Get<int>());
    }

    [Fact]
    public void StaleEntryValue_FromBeforeEdit_ReflectsUpdate()
    {
        using var doc = TomlDocument.Parse("a = [{b = 1}]\n");
        var pairs = new List<(string Key, TomlNode Node)>();
        foreach (var (key, node) in doc["a"][0].Entries)
        {
            pairs.Add((key, node));
        }

        doc["a"][0]["b"] = 99;
        Assert.Equal(99, pairs.Single(p => p.Key == "b").Node.Get<int>());
    }

    [Fact]
    public void StaleElements_ReflectUpdateAfterCommit()
    {
        using var doc = TomlDocument.Parse("arr = [1, 2, 3]\n");
        var elements = new List<TomlNode>();
        foreach (var e in doc["arr"].Elements)
        {
            elements.Add(e);
        }

        doc["arr"][1] = 22;
        Assert.Equal(22, elements[1].Get<int>());
        Assert.Equal(1, elements[0].Get<int>());
    }

    // ------------------------------------------------------------------
    // Entries: children stay anchored to their own element
    // ------------------------------------------------------------------

    [Fact]
    public void Entries_OnAoTElement_ReadsThatElementNotTheLast()
    {
        using var doc = TomlDocument.Parse("""
            [[f]]
            name = "apple"

            [[f]]
            name = "banana"

            [[f]]
            name = "cherry"
            """);

        string[] expected = ["apple", "banana", "cherry"];
        for (int i = 0; i < 3; i++)
        {
            var seen = new Dictionary<string, string>();
            foreach (var (key, node) in doc["f"][i].Entries)
            {
                seen[key] = node.Get<string>();
            }
            Assert.Equal(expected[i], seen["name"]);
        }
    }

    [Fact]
    public void Entries_OnAoTElement_ValueSeesLaterEditsOfItsOwnElement()
    {
        using var doc = TomlDocument.Parse("""
            [[f]]
            name = "apple"

            [[f]]
            name = "banana"
            """);

        var firstName = default(TomlNode);
        foreach (var (key, node) in doc["f"][0].Entries)
        {
            if (key == "name")
            {
                firstName = node;
            }
        }
        Assert.NotNull(firstName);

        doc["f"][0]["name"] = "apricot";
        Assert.Equal("apricot", firstName!.Get<string>()); // anchored to element 0
        Assert.Equal("banana", doc["f"][1]["name"].Get<string>());
    }

    [Fact]
    public void Entries_OnInlineTableArrayElement_Anchored()
    {
        using var doc = TomlDocument.Parse("a = [{b = 1}, {b = 2}]\n");
        var seen = new Dictionary<string, int>();
        foreach (var (key, node) in doc["a"][0].Entries)
        {
            seen[key] = node.Get<int>();
        }
        Assert.Equal(1, seen["b"]);
    }

    [Fact]
    public void Entries_OnAoTInsideAoT_Anchored()
    {
        using var doc = TomlDocument.Parse("""
            [[a]]
            [[a.b]]
            x = 1

            [[a.b]]
            x = 2

            [[a]]
            [[a.b]]
            x = 3
            """);

        var entries = new Dictionary<string, TomlNode>();
        foreach (var (key, node) in doc["a"][0].Entries)
        {
            entries[key] = node;
        }
        Assert.Equal(2, entries["b"].Count);
        Assert.Equal(1, entries["b"][0]["x"].Get<int>());
        Assert.Equal(2, entries["b"][1]["x"].Get<int>());
    }

    [Fact]
    public void Entries_ChildCursorsEqualDirectNavigation()
    {
        using var doc = TomlDocument.Parse("""
            [[srv]]
            ports = [8001]

            [[srv]]
            ports = [9001]
            """);

        int matches = 0;
        foreach (var (key, node) in doc["srv"][1].Entries)
        {
            if (key == "ports")
            {
                matches++;
                Assert.True(node.Equals(doc["srv"][1]["ports"]));
                Assert.Equal(9001, node[0].Get<int>());
            }
        }
        Assert.Equal(1, matches);
    }

    // ------------------------------------------------------------------
    // Elements: linear traversal, anchored element cursors
    // ------------------------------------------------------------------

    [Fact]
    public void Elements_TraversesEveryElementOnce()
    {
        var text = "arr = [" + string.Join(", ", Enumerable.Range(0, 2000)) + "]\n";
        using var doc = TomlDocument.Parse(text);

        int count = 0;
        long sum = 0;
        foreach (var e in doc["arr"].Elements)
        {
            sum += e.Get<int>();
            count++;
        }
        Assert.Equal(2000, count);
        Assert.Equal((long)1999 * 2000 / 2, sum);
    }

    [Fact]
    public void Elements_OnAoT_YieldsAnchoredElementCursors()
    {
        using var doc = TomlDocument.Parse("""
            [[s]]
            k = 1

            [[s]]
            k = 2

            [[s]]
            k = 3
            """);

        int i = 0;
        foreach (var e in doc["s"].Elements)
        {
            i++;
            Assert.Equal(i, e["k"].Get<int>());
            Assert.Equal(TomlKind.Table, e.Kind);
        }
        Assert.Equal(3, i);
    }

    [Fact]
    public void Elements_OnNestedArrays_Anchored()
    {
        using var doc = TomlDocument.Parse("n = [[1, 2], [3, 4]]\n");
        var flattened = new List<int>();
        foreach (var inner in doc["n"].Elements)
        {
            foreach (var value in inner.Elements)
            {
                flattened.Add(value.Get<int>());
            }
        }
        Assert.Equal([1, 2, 3, 4], flattened);
    }

    [Fact]
    public void Elements_CountIsStableAcrossEnumeration()
    {
        using var doc = TomlDocument.Parse("arr = [1, 2, 3]\n");
        var elements = doc["arr"].Elements;
        var listed = new List<int>();
        foreach (var e in elements)
        {
            listed.Add(e.Get<int>());
        }
        Assert.Equal(3, listed.Count);
        Assert.Equal([1, 2, 3], listed);
    }

    // ------------------------------------------------------------------
    // Parent / PathText / Equals across mixed shapes
    // ------------------------------------------------------------------

    [Fact]
    public void Parent_ClimbsThroughMixedPathsWithoutLoss()
    {
        using var doc = TomlDocument.Parse("n = [[1, 2]]\n[[s]]\nname = \"n1\"\n");

        var n01 = doc["n"][0][1];
        Assert.True(n01.Parent.Equals(doc["n"][0]));
        Assert.True(n01.Parent.Parent.Equals(doc["n"]));

        var s0name = doc["s"][0]["name"];
        Assert.True(s0name.Parent.Equals(doc["s"][0]));
        Assert.True(s0name.Parent.Parent.Equals(doc["s"]));
        Assert.Equal("n1", s0name.Parent["name"].Get<string>());
    }

    [Fact]
    public void Parent_OfRootIsItself()
    {
        using var doc = TomlDocument.Parse("a = 1\n");
        Assert.True(doc.Root.Parent.Equals(doc.Root));
    }

    [Theory]
    [InlineData("n[0][1]")]
    [InlineData("a[0].b")]
    [InlineData("grid.cells[1].meta[0]")]
    [InlineData("s[0].b[0].k")]
    public void PathText_RendersInterleavedSteps(string expectedSuffix)
    {
        using var doc = TomlDocument.Parse("""
            n = [[1, 2]]
            a = [{b = 1}]
            grid = { cells = [{ meta = [10] }, { meta = [20] }] }
            [[s]]
            [[s.b]]
            k = 1
            """);

        var node = expectedSuffix switch
        {
            "n[0][1]" => doc["n"][0][1],
            "a[0].b" => doc["a"][0]["b"],
            "grid.cells[1].meta[0]" => doc["grid"]["cells"][1]["meta"][0],
            _ => doc["s"][0]["b"][0]["k"],
        };
        Assert.Equal(expectedSuffix, node.PathText);
    }

    [Fact]
    public void Equals_AndHashCode_DistinguishMixedPaths()
    {
        using var doc = TomlDocument.Parse("n = [[1, 2]]\na = [{b = 1}]\n");

        Assert.True(doc["n"][0][1].Equals(doc["n"][0][1]));
        Assert.False(doc["n"][0][1].Equals(doc["n"][0][0]));
        Assert.False(doc["n"][0][1].Equals(doc["a"][0]["b"]));
        Assert.Equal(doc["n"][0][1].GetHashCode(), doc["n"][0][1].GetHashCode());
        Assert.NotEqual(doc["n"][0][1].GetHashCode(), doc["n"][0][0].GetHashCode());
    }

    // ------------------------------------------------------------------
    // Pending AppendTable: staging, nested keys, flush-on-read
    // ------------------------------------------------------------------

    [Fact]
    public void PendingElement_NestedStagedKeys_FlushOnRead()
    {
        using var doc = TomlDocument.Parse("x = 0\n");

        var e = doc["srv"].AppendTable();
        e["name"] = "e1";
        e["tls"]["enabled"] = true;

        // Reads through the staging cursor flush and observe committed state.
        Assert.Equal(TomlKind.Table, e.Kind);
        Assert.Equal("e1", e["name"].Get<string>());
        Assert.Equal("e1", doc["srv"][0]["name"].Get<string>());
        Assert.Equal("e1", doc["srv"][^1]["name"].Get<string>());
        Assert.True(doc["srv"][0]["tls"]["enabled"].Get<bool>());
    }

    [Fact]
    public void PendingElement_EntriesAreAnchoredAfterFlush()
    {
        using var doc = TomlDocument.Parse("x = 0\n");
        doc["srv"].AppendTable()["name"] = "e1";
        doc["srv"].AppendTable()["name"] = "e2";

        var seen = new Dictionary<string, TomlNode>();
        foreach (var (key, node) in doc["srv"][0].Entries)
        {
            seen[key] = node;
        }
        Assert.Equal("e1", seen["name"].Get<string>());
        Assert.True(seen["name"].Equals(doc["srv"][0]["name"]));
    }

    [Fact]
    public void PendingElement_NestedPendingThenMoreAppends()
    {
        using var doc = TomlDocument.Parse("x = 0\n");

        var first = doc["srv"].AppendTable();
        first["name"] = "e1";
        doc["srv"].AppendTable()["name"] = "e2";

        Assert.Equal(2, doc["srv"].Count);
        Assert.Equal("e1", doc["srv"][0]["name"].Get<string>());
        Assert.Equal("e2", doc["srv"][1]["name"].Get<string>());
    }

    [Fact]
    public void PendingElement_StagedSetArrayFlushes()
    {
        using var doc = TomlDocument.Parse("x = 0\n");
        var e = doc["srv"].AppendTable();
        e["ports"].SetArray([8001, 8002]);

        Assert.Equal(2, doc["srv"][0]["ports"].Count);
        Assert.Equal(8002, doc["srv"][0]["ports"][1].Get<int>());
    }

    [Fact]
    public void PendingElement_ReUsedCursorAfterCommit_ThrowsOnStaging()
    {
        using var doc = TomlDocument.Parse("x = 0\n");
        var e = doc["srv"].AppendTable();
        e["name"] = "e1";
        _ = e.Kind; // flush

        Assert.Throws<InvalidOperationException>(() => e["extra"] = 1);
        Assert.Equal("e1", doc["srv"][0]["name"].Get<string>());
    }

    [Fact]
    public void PendingElement_ContainsKeyAndRemoveWorkAfterFlush()
    {
        using var doc = TomlDocument.Parse("x = 0\n");
        var e = doc["srv"].AppendTable();
        e["name"] = "e1";
        e["port"] = 1;
        _ = e.Count; // flush

        Assert.True(e.ContainsKey("port"));
        Assert.True(e.Remove("port"));
        Assert.False(e.ContainsKey("port"));
        Assert.Equal("e1", e["name"].Get<string>());
    }

    // ------------------------------------------------------------------
    // Safe navigation and missing semantics across mixed paths
    // ------------------------------------------------------------------

    [Fact]
    public void SafeNavigation_MissingInsideElements_YieldsMissing()
    {
        using var doc = TomlDocument.Parse("a = [{b = 1}]\nn = [[1, 2]]\n");
        Assert.False(doc["a"][0]["missing"].Exists);
        Assert.Equal(TomlKind.Missing, doc["a"][0]["missing"].Kind);
        Assert.Throws<ArgumentOutOfRangeException>(() => doc["n"][0][5]); // real bounds still throw
        Assert.False(doc["nope"]["deeper"].Exists);
    }

    [Fact]
    public void KeyNavigation_IntoScalarArrayElement_Throws()
    {
        using var doc = TomlDocument.Parse("n = [[1, 2]]\n");
        Assert.Throws<TomlUnsupportedEditException>(() => doc["n"][0]["key"]);
    }

    [Fact]
    public void Write_ThroughMissingElementPath_ThrowsPrecisely()
    {
        using var doc = TomlDocument.Parse("n = [[1, 2]]\n");
        // Indexer evaluation resolves the element first: real bounds throw on both
        // the read and the write path (never silently address another element).
        Assert.Throws<ArgumentOutOfRangeException>(() => doc["n"][5]);
        Assert.Throws<ArgumentOutOfRangeException>(() => doc["n"][5]["k"] = 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => { doc["n"][0][-1] = 1; });
    }

    // ------------------------------------------------------------------
    // Raw text fidelity through mixed paths
    // ------------------------------------------------------------------

    [Fact]
    public void RawUtf8_AccurateThroughMixedPaths()
    {
        using var doc = TomlDocument.Parse("a = [{b = \"2024-01-01\"}]\nn = [[1.5]]\n");
        Assert.Equal("\"2024-01-01\"", Encoding.UTF8.GetString(doc["a"][0]["b"].RawUtf8));
        Assert.Equal("1.5", Encoding.UTF8.GetString(doc["n"][0][0].RawUtf8));
    }
}
