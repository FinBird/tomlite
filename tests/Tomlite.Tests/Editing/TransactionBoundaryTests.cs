using Xunit;

namespace Tomlite.Tests;

public class TransactionBoundaryTests
{
    [Theory]
    [InlineData("")]
    [InlineData("root = 0\n")]
    [InlineData("\uFEFFroot = 0\r\n")]
    [InlineData("[existing]\nvalue = 9")]
    public void PendingSections_KeepInterleavedKeysInTheirOwnTables(string source)
    {
        using var doc = TomlDocument.Parse(source);
        doc.Edit(tx =>
        {
            tx.EnsureSection(["a"]);
            tx.EnsureSection(["b"]);
            tx.Add(["a", "x"], 1L);
            tx.Upsert(["b", "x"], 2L);
            tx.Upsert(["a", "x"], 3L);
            tx.Add(["b", "removed"], 4L);
            tx.Remove(["b", "removed"]);
            tx.Add(["a", "removed"], 5L);
            tx.Remove(["a", "removed"]);
            tx.Upsert(["a", "removed"], 6L);
            tx.Upsert(["newRoot"], 7L);
        });

        Assert.Equal(3L, doc["a"]["x"].Get<long>());
        Assert.Equal(2L, doc["b"]["x"].Get<long>());
        Assert.Equal(6L, doc["a"]["removed"].Get<long>());
        Assert.False(doc["b"]["removed"].Exists);
        Assert.Equal(7L, doc["newRoot"].Get<long>());
        if (source.Contains("existing", StringComparison.Ordinal))
            Assert.Equal(9L, doc["existing"]["value"].Get<long>());
        if (source.StartsWith('\uFEFF'))
        {
            Assert.StartsWith("\uFEFF", doc.ToTomlString());
            Assert.DoesNotContain("\n", doc.ToTomlString().Replace("\r\n", "", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PendingParentAndChild_KeepOwnershipAcrossHeaderOrder(bool childFirst)
    {
        using var doc = TomlDocument.Create();
        doc.Edit(tx =>
        {
            if (childFirst) tx.EnsureSection(["a", "child"]);
            tx.EnsureSection(["a"]);
            if (!childFirst) tx.EnsureSection(["a", "child"]);
            tx.EnsureSection(["other"]);
            tx.Upsert(["a", "child", "x"], 1L);
            tx.Upsert(["a", "x"], 2L);
            tx.Upsert(["other", "x"], 3L);
        });
        Assert.Equal(1L, doc["a"]["child"]["x"].Get<long>());
        Assert.Equal(2L, doc["a"]["x"].Get<long>());
        Assert.Equal(3L, doc["other"]["x"].Get<long>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PendingSections_KeepExistingEofTableKeysBeforeNewHeaders(bool headerFirst)
    {
        using var doc = TomlDocument.Parse("[existing]\nvalue = 9\n");
        doc.Edit(tx =>
        {
            if (headerFirst) tx.EnsureSection(["new"]);
            tx.Upsert(["existing", "x"], 1L);
            if (!headerFirst) tx.EnsureSection(["new"]);
            tx.Upsert(["new", "x"], 2L);
            tx.Add(["existing", "y"], 3L);
        });
        Assert.Equal(1L, doc["existing"]["x"].Get<long>());
        Assert.Equal(3L, doc["existing"]["y"].Get<long>());
        Assert.Equal(2L, doc["new"]["x"].Get<long>());
        Assert.False(doc["new"]["y"].Exists);
    }

    [Fact]
    public void InsertBuffer_ReorderingPreservesHandlesAndAppendPositionAfterCancellation()
    {
        var buffer = new TomlInsertBuffer([], 0, TomlPatchBuilder.LfNewline);
        int a = buffer.AppendLine(TestUtil.Utf8("[a]"), blankLineBefore: false);
        int b = buffer.AppendLine(TestUtil.Utf8("[b]"), blankLineBefore: false);
        int x = buffer.InsertLineAfter(a, TestUtil.Utf8("x = 1"), blankLineBefore: false);
        int removed = buffer.InsertLineAfter(x, TestUtil.Utf8("removed = 0"), blankLineBefore: false);
        buffer.DeactivateLine(removed);
        buffer.InsertLineAfter(removed, TestUtil.Utf8("y = 2"), blankLineBefore: false);
        buffer.UpdateLine(x, TestUtil.Utf8("x = 10"));
        buffer.UpdateLine(b, TestUtil.Utf8("[renamed]"));
        buffer.AppendLine(TestUtil.Utf8("[c]"), blankLineBefore: false);
        Assert.True(buffer.TryBuildPatch(out var patch));
        Assert.Equal("[a]\nx = 10\ny = 2\n[renamed]\n[c]\n", TestUtil.Str(patch.NewBytes));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ReentrantMutation_IsRejectedBeforeChangingTheDocument(int operation)
    {
        const string source = "a = 1\nb = 2\n";
        using var doc = TomlDocument.Parse(source);
        int version = doc.Version;
        Assert.Throws<InvalidOperationException>(() => doc.Edit(tx =>
        {
            tx.Set(["a"], 10000L);
            switch (operation)
            {
                case 0: doc["a"] = 999L; break;
                case 1: doc.Edit(inner => inner.Set(["b"], 999L)); break;
                case 2: doc["items"].AppendTable(); break;
                case 3: doc.Dispose(); break;
            }
        }));
        Assert.Equal(source, doc.ToTomlString());
        Assert.Equal(version, doc.Version);
        doc["a"] = 3L;
        Assert.Equal(3L, doc["a"].Get<long>());
    }

    [Fact]
    public void CaughtReentrantWrite_DoesNotPreventTheOuterCommit()
    {
        using var doc = TomlDocument.Parse("a = 1\n");
        doc.Edit(tx =>
        {
            tx.Set(["a"], 10000L);
            Assert.Throws<InvalidOperationException>(() => doc["a"] = 999L);
            Assert.Equal(1L, doc["a"].Get<long>());
        });
        Assert.Equal(10000L, doc["a"].Get<long>());
    }

    [Fact]
    public void FailedCallback_ReleasesTheTransactionGuard()
    {
        using var doc = TomlDocument.Create();
        Assert.Throws<ArgumentException>(() => doc.Edit(_ => throw new ArgumentException("test")));
        doc["a"] = 1L;
        doc.Edit(tx => tx.Set(["a"], 2L));
        Assert.Equal(2L, doc["a"].Get<long>());
    }

    [Fact]
    public void Edit_CanReadAndEditAnotherDocumentAndFlushAnExistingPendingElement()
    {
        using var doc = TomlDocument.Create();
        using var other = TomlDocument.Parse("x = 0\n");
        var element = doc["items"].AppendTable();
        element["value"] = 1L;
        doc.Edit(tx =>
        {
            Assert.Equal(1L, element["value"].Get<long>());
            other["x"] = 2L;
            tx.Upsert(["a"], 3L);
        });
        Assert.Equal(2L, other["x"].Get<long>());
        Assert.Equal(3L, doc["a"].Get<long>());
    }

    [Fact]
    public void AppendedElementEquality_UsesStablePendingIdentity()
    {
        using var doc = TomlDocument.Create();
        var first = doc["s"].AppendTable();
        first["x"] = 1L;
        var firstChild = first["x"];
        int firstHash = first.GetHashCode();
        var set = new HashSet<TomlNode> { first };
        var second = doc["s"].AppendTable();
        second["x"] = 2L;
        Assert.False(first.Equals(second));
        Assert.False(firstChild.Equals(second["x"]));
        Assert.True(firstChild.Equals(first["x"]));
        Assert.Equal(firstChild.GetHashCode(), first["x"].GetHashCode());
        Assert.True(set.Add(second));
        Assert.Equal(1L, firstChild.Get<long>());
        Assert.Equal(2L, second["x"].Get<long>());
        Assert.Equal(firstHash, first.GetHashCode());
        Assert.Contains(first, set);
        Assert.Contains(second, set);
        Assert.Equal(2, set.Count);
        Assert.True(doc["s"][0].Equals(doc["s"][0]));
    }
}
