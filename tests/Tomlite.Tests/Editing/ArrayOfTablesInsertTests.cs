using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Array-of-tables editing: inserting NEW keys into committed elements (anchored to the
/// exact element node), alongside the existing replace/remove semantics.
/// </summary>
public class ArrayOfTablesInsertTests
{
    private const string TwoElements =
        "[[servers]]\nname = \"a\"\n\n[[servers]]\nname = \"b\"\n";

    [Fact]
    public void InsertIntoFirstElement_LandsBeforeSecondHeader()
    {
        using var doc = TomlDocument.Parse(TwoElements);

        doc["servers"][0]["port"] = 8001L;

        Assert.Equal(
            "[[servers]]\nname = \"a\"\nport = 8001\n\n[[servers]]\nname = \"b\"\n",
            TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(8001L, (long)doc["servers"][0]["port"]);
        Assert.False(doc["servers"][1].ContainsKey("port"));
    }

    [Fact]
    public void InsertIntoLastElement_AppendsAtDocumentEnd()
    {
        using var doc = TomlDocument.Parse(TwoElements);

        doc["servers"][^1]["port"] = 8002L;

        Assert.Equal(
            "[[servers]]\nname = \"a\"\n\n[[servers]]\nname = \"b\"\nport = 8002\n",
            TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(8002L, (long)doc["servers"][^1]["port"]);
        Assert.False(doc["servers"][0].ContainsKey("port"));
    }

    [Fact]
    public void ContainerPathWrite_TargetsLastElement_AsBefore()
    {
        using var doc = TomlDocument.Parse(TwoElements);

        doc["servers"]["port"] = 9000L;

        Assert.Equal(
            "[[servers]]\nname = \"a\"\n\n[[servers]]\nname = \"b\"\nport = 9000\n",
            TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void InsertIntoEmptyElement_LandsRightAfterItsHeader()
    {
        using var doc = TomlDocument.Parse("[[s]]\n\n[[s]]\nx = 1\n");

        doc["s"][0]["k"] = 5L;

        Assert.Equal("[[s]]\nk = 5\n\n[[s]]\nx = 1\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(5L, (long)doc["s"][0]["k"]);
    }

    [Fact]
    public void ReplaceAndInsert_MixedOnSameElement()
    {
        using var doc = TomlDocument.Parse(TwoElements);

        doc["servers"][0]["name"] = "a2";    // replace existing
        doc["servers"][0]["tls"] = true;     // insert new

        Assert.Equal(
            "[[servers]]\nname = \"a2\"\ntls = true\n\n[[servers]]\nname = \"b\"\n",
            TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void SameKeyInsertedTwiceInOneTransaction_LastWins()
    {
        using var doc = TomlDocument.Parse(TwoElements);
        int containerId = TomlPathWalker.ResolveValue(doc, new[] { "servers" });
        int element0 = doc.GetArrayElementNode(containerId, 0);

        doc.Edit(tx =>
        {
            tx.InsertNode(element0, "port", "8001"u8);
            tx.InsertNode(element0, "port", "8002"u8); // rewrites the buffered line
        });

        Assert.Equal(
            "[[servers]]\nname = \"a\"\nport = 8002\n\n[[servers]]\nname = \"b\"\n",
            TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void InsertIntoContainer_RedirectsToLastElement()
    {
        using var doc = TomlDocument.Parse(TwoElements);
        int containerId = TomlPathWalker.ResolveValue(doc, new[] { "servers" });

        doc.Edit(tx => tx.InsertNode(containerId, "fresh", "true"u8));

        Assert.Equal(
            "[[servers]]\nname = \"a\"\n\n[[servers]]\nname = \"b\"\nfresh = true\n",
            TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void RemoveExistingKeyInElement_StillWorks()
    {
        using var doc = TomlDocument.Parse(TwoElements);

        Assert.True(doc["servers"][0].Remove("name"));

        Assert.Equal(
            "[[servers]]\n\n[[servers]]\nname = \"b\"\n",
            TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void NewElementAppendTable_StillWorks()
    {
        using var doc = TomlDocument.Parse(TwoElements);

        var third = doc["servers"].AppendTable();
        third["name"] = "c";

        // Appended headers keep the established blank-line separator.
        Assert.Equal(
            TwoElements + "\n[[servers]]\nname = \"c\"\n",
            TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(3, doc["servers"].Count);
    }
}
