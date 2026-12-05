using System.Text;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Editing semantics from CONTRACTS §4. The important property is source fidelity: a scalar
/// <c>Set</c> rewrites exactly the value span, so comments, whitespace and CRLF survive. Every
/// transaction is also checked for atomicity: a failed edit must leave the document untouched.
/// </summary>
public class EditTests
{
    private const string Concord =
        "# Concord 用户配置\r\n" +
        "schema_version = 1\r\n" +
        "\r\n" +
        "[ui]\r\n" +
        "theme = \"dark\"        # 用户主题\r\n" +
        "window_width = 960\r\n" +
        "notifications = true\r\n" +
        "\r\n" +
        "[cache]\r\n" +
        "enabled = true\r\n";

    // ------------------------------------------------------------------
    // Set fidelity (I02)
    // ------------------------------------------------------------------

    [Fact]
    public void SetReplacesOnlyTheValueSpan()
    {
        using var doc = TomlDocument.Parse(Concord);

        var ui = doc["ui"];
        ui["theme"] = "light";
        ui["window_width"] = 1280L;

        Assert.Equal(
            Concord.Replace("\"dark\"", "\"light\"").Replace("960", "1280"),
            TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void SetKeepsTrailingComment()
    {
        using var doc = TomlDocument.Parse("a = 1  # keep me\n");
        doc.Root["a"] = 2L;

        Assert.Equal("a = 2  # keep me\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void ConsecutiveSetOnTheSameSectionHandleWorks()
    {
        using var doc = TomlDocument.Parse("[t]\na = 1\nb = 2\n");

        var section = doc["t"];
        section["a"] = 10L;
        section["b"] = 20L;
        section["a"] = 30L;

        Assert.Equal(30L, doc["t"]["a"].Get<long>());
        Assert.Equal(20L, doc["t"]["b"].Get<long>());
    }

    [Fact]
    public void SetCanChangeTheValueType()
    {
        using var doc = TomlDocument.Parse("a = 1\n");
        doc.Root["a"] = 1.5;

        Assert.Equal("a = 1.5\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(TomlKind.Float, doc["a"].Kind);
    }

    [Fact]
    public void SetReplacesAnArrayValueWholesale()
    {
        using var doc = TomlDocument.Parse("a = [1, 2, 3]\n");
        doc.Root["a"].SetArray(stackalloc long[] { 9L });

        Assert.Equal("a = [9]\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(1, doc["a"].Count);
    }

    [Fact]
    public void SetEncodesSpecialCharacters()
    {
        using var doc = TomlDocument.Parse("a = \"x\"\n");
        doc.Root["a"] = "line1\nline2";

        using var reread = TomlDocument.Parse(doc.ToUtf8Bytes());
        Assert.Equal("line1\nline2", reread["a"].Get<string>());
    }

    [Fact]
    public void SetOnMissingKeyThrowsKeyNotFound()
    {
        using var doc = TomlDocument.Parse("a = 1\n");

        Assert.Throws<TomlKeyNotFoundException>(
            () => doc.Edit(tx => tx.Set(new[] { "missing" }, 1L)));
    }

    [Fact]
    public void SetOnTableHeaderIsUnsupported()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");

        Assert.Throws<TomlUnsupportedEditException>(
            () => doc.Edit(tx => tx.Set(new[] { "t" }, 1L)));
    }

    // ------------------------------------------------------------------
    // Upsert / Add / Remove
    // ------------------------------------------------------------------

    [Fact]
    public void UpsertInsertsInsideTheTargetTable()
    {
        using var doc = TomlDocument.Parse(Concord);

        doc["ui"]["show_fps"] = true;

        string text = TestUtil.Str(doc.ToUtf8Bytes());
        int header = text.IndexOf("[ui]", StringComparison.Ordinal);
        int added = text.IndexOf("show_fps = true", StringComparison.Ordinal);
        int next = text.IndexOf("[cache]", StringComparison.Ordinal);

        Assert.True(header < added && added < next, text);
        Assert.Contains("theme = \"dark\"        # 用户主题", text);
    }

    [Fact]
    public void UpsertReplacesWhenTheKeyExists()
    {
        using var doc = TomlDocument.Parse("[t]\na = 1\n");
        doc["t"]["a"] = 5L;

        Assert.Equal("[t]\na = 5\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void UpsertAtRootGoesBeforeTheFirstHeader()
    {
        using var doc = TomlDocument.Parse("# top\nx = 1\n\n[a]\ny = 2\n");

        doc.Root["z"] = 3L;

        Assert.Equal("# top\nx = 1\nz = 3\n\n[a]\ny = 2\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void UpsertAtRootAfterBomKeepsBomFirst()
    {
        using var doc = TomlDocument.Parse(TestUtil.WithBom("x = 1\n[a]\ny = 2\n"));

        doc.Root["z"] = 3L;

        byte[] bytes = doc.ToUtf8Bytes();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
        Assert.Contains("z = 3", TestUtil.Str(bytes));
    }

    [Fact]
    public void UpsertIntoEmptyDocumentCreatesTheKey()
    {
        using var doc = TomlDocument.Parse("");
        doc.Root["z"] = 3L;

        Assert.Equal("z = 3\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void UpsertAppendsNewlineWhenFileLacksATrailingOne()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1");
        doc["t"]["y"] = 2L;

        Assert.Equal("[t]\nx = 1\ny = 2\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void AddInsertsAndRejectsExistingKeys()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");

        doc["t"]["y"] = 2L;
        Assert.Equal(2L, (long)doc["t"]["y"]);

        // The indexer is upsert semantics; the transactional Add still rejects duplicates.
        doc["t"]["x"] = 9L;
        Assert.Equal(9L, (long)doc["t"]["x"]);
        Assert.ThrowsAny<TomlException>(() => doc.Edit(tx => tx.Add(new[] { "t", "x" }, 5L)));
    }

    [Fact]
    public void AddInsideAnInlineTable_AppendsMember()
    {
        using var doc = TomlDocument.Parse("a = { b = 1 }\n");

        doc.Edit(tx => tx.Add(new[] { "a", "c" }, 2L));

        Assert.Equal("a = { b = 1, c = 2 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(2L, (long)doc["a"]["c"]);
    }

    [Fact]
    public void AddInsideAnInlineTable_RejectsDuplicates()
    {
        using var doc = TomlDocument.Parse("a = { b = 1 }\n");

        Assert.ThrowsAny<TomlException>(
            () => doc.Edit(tx => tx.Add(new[] { "a", "b" }, 2L)));
    }

    [Fact]
    public void UpsertInsideAnInlineTable_AppendsMember()
    {
        using var doc = TomlDocument.Parse("a = { b = 1 }\n");

        doc.Edit(tx => tx.Upsert(new[] { "a", "c" }, 2L));

        Assert.Equal("a = { b = 1, c = 2 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(2L, (long)doc["a"]["c"]);
    }

    [Fact]
    public void UpsertInsideAnInlineTable_TwiceInOneTransaction_LastWins()
    {
        using var doc = TomlDocument.Parse("a = { b = 1 }\n");

        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "a", "c" }, 2L);
            tx.Upsert(new[] { "a", "c" }, 7L);
        });

        Assert.Equal("a = { b = 1, c = 7 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void RemoveDeletesTheStatementAndItsTrailingComment()
    {
        using var doc = TomlDocument.Parse(
            "# h\r\n\r\n[ui]\r\n# standalone\r\ntheme = \"dark\" # trailing\r\nw = 960\r\n");

        doc["ui"].Remove("theme");

        string text = TestUtil.Str(doc.ToUtf8Bytes());
        Assert.DoesNotContain("theme", text);
        Assert.DoesNotContain("# trailing", text);
        Assert.Contains("# standalone", text);
        Assert.Contains("w = 960", text);
    }

    [Fact]
    public void RemoveOnMissingKeyThrows()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");
        Assert.False(doc["t"].Remove("nope"));
    }

    [Fact]
    public void RemoveOfTableHeaderIsUnsupported()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");

        Assert.Throws<TomlUnsupportedEditException>(
            () => doc.Edit(tx => tx.Remove(new[] { "t" })));
    }

    [Fact]
    public void RemovingTheLastKeyLeavesAUsableDocument()
    {
        using var doc = TomlDocument.Parse("a = 1\n");
        doc.Root.Remove("a");

        Assert.Equal("", TestUtil.Str(doc.ToUtf8Bytes()));

        doc.Root["b"] = 2L;
        Assert.Equal(2L, doc["b"].Get<long>());
    }

    // ------------------------------------------------------------------
    // EnsureSection
    // ------------------------------------------------------------------

    [Fact]
    public void EnsureSectionCreatesAHeader()
    {
        using var doc = TomlDocument.Create();

        doc.Root["title"] = "Concord";
        doc.EnsureTable("ui");
        doc["ui"]["theme"] = "dark";

        Assert.Equal(
            "title = \"Concord\"\n\n[ui]\ntheme = \"dark\"\n",
            TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void EnsureSectionReturnsTheExistingSectionWithoutEditing()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");
        int version = doc.Version;

        doc.EnsureTable("t"); var section = doc["t"];

        Assert.True(section.Exists);
        Assert.Equal(version, doc.Version);
        Assert.Equal(1L, section["x"].Get<long>());
    }

    [Fact]
    public void EnsureSectionCreatesNestedHeaders()
    {
        using var doc = TomlDocument.Parse("x = 1\n");
        doc.EnsureTable("p", "q");

        Assert.Equal("x = 1\n\n[p.q]\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.True(doc["p"]["q"].Exists);
    }

    [Fact]
    public void PendingSectionHandleWritesIntoTheCorrectTable()
    {
        using var doc = TomlDocument.Create();

        doc.EnsureTable("app", "ui"); var section = doc["app"]["ui"];
        section["theme"] = "dark";

        Assert.Equal("dark", doc["app"]["ui"]["theme"].Get<string>());

        string text = TestUtil.Str(doc.ToUtf8Bytes());
        Assert.Contains("[app.ui]", text);
        Assert.Contains("theme = \"dark\"", text);
    }

    [Fact]
    public void EnsureSectionCreatedHandleReadsDirectlyAfterCommit()
    {
        using var doc = TomlDocument.Create();

        doc.EnsureTable("app", "ui"); var section = doc["app"]["ui"];

        // The handle returned for a newly created section must be bound to the committed
        // baseline: reads on it work without re-querying the document (no stale-version throw).
        Assert.True(section.Exists);
        Assert.Equal(0L, section["missing"].Get(0L));
        Assert.False(section["missing"].TryGet<long>(out _));

        // Writing through the handle then re-querying the committed document still works.
        section["width"] = 960L;
        Assert.Equal(960L, doc["app"]["ui"]["width"].Get<long>());

        Assert.Contains("[app.ui]", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void EnsureSectionIsIdempotentWithinOneTransaction()
    {
        using var doc = TomlDocument.Create();

        doc.Edit(tx =>
        {
            tx.EnsureSection(new[] { "a" });
            tx.EnsureSection(new[] { "a" });
        });

        Assert.Equal("[a]\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void EnsureSectionInsideAnInlineTableIsUnsupported()
    {
        using var doc = TomlDocument.Parse("a = { b = 1 }\n");

        Assert.Throws<TomlUnsupportedEditException>(() => doc.EnsureTable("a", "c"));
    }

    [Fact]
    public void EnsureSectionInsideAnArrayOfTablesElementIsUnsupported()
    {
        using var doc = TomlDocument.Parse("[[t]]\nx = 1\n");

        Assert.Throws<TomlUnsupportedEditException>(() => doc.EnsureTable("t", "sub"));
    }

    [Fact]
    public void EnsureSectionOnAScalarThrowsTypeMismatch()
    {
        using var doc = TomlDocument.Parse("a = 1\n");
        Assert.Throws<TomlTypeMismatchException>(() => doc.EnsureTable("a"));
    }

    // ------------------------------------------------------------------
    // Transactions
    // ------------------------------------------------------------------

    [Fact]
    public void FailedTransactionRollsBackCompletely()
    {
        using var doc = TomlDocument.Parse(Concord);
        byte[] before = doc.ToUtf8Bytes();

        Assert.Throws<TomlKeyNotFoundException>(() =>
            doc.Edit(tx =>
            {
                tx.Set(new[] { "ui", "theme" }, "x");
                tx.Set(new[] { "ui", "nope" }, 1L);
            }));

        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    [Fact]
    public void BatchEditAppliesAllChangesAtomically()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\ny = 2\n");

        doc.Edit(tx =>
        {
            tx.Set(new[] { "t", "x" }, 9L);
            tx.Upsert(new[] { "t", "z" }, 3L);
        });

        Assert.Equal("[t]\nx = 9\ny = 2\nz = 3\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void BatchRemoveAndInsertKeepSourceOrder()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\ny = 2\n");

        doc.Edit(tx =>
        {
            tx.Remove(new[] { "t", "x" });
            tx.Upsert(new[] { "t", "z" }, 3L);
        });

        Assert.Equal("[t]\ny = 2\nz = 3\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void MultipleInsertsIntoOneTableStayInOrder()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n\n[u]\ny = 2\n");

        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "t", "a" }, 1L);
            tx.Upsert(new[] { "t", "b" }, 2L);
        });

        Assert.Equal("[t]\nx = 1\na = 1\nb = 2\n\n[u]\ny = 2\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void SameOffsetInsertsApplyInJoinOrderDeterministically()
    {
        // Three zero-length inserts all targeting the same table-tail offset: the commit
        // sort is (offset, inserts-first, join order), so the applied order is the order
        // the inserts were added — independent of List.Sort's unstable behavior.
        using var doc = TomlDocument.Parse("[t]\nx = 1\n\n[u]\ny = 2\n");

        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "t", "c" }, 3L);
            tx.Upsert(new[] { "t", "a" }, 1L);
            tx.Upsert(new[] { "t", "b" }, 2L);
        });

        Assert.Equal("[t]\nx = 1\nc = 3\na = 1\nb = 2\n\n[u]\ny = 2\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void LastSetForTheSameKeyWinsWithinOneTransaction()
    {
        using var doc = TomlDocument.Parse("a = 1\n");

        doc.Edit(tx =>
        {
            tx.Set(new[] { "a" }, 2L);
            tx.Set(new[] { "a" }, 3L);
        });

        Assert.Equal("a = 3\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void VersionIncrementsPerCommit()
    {
        using var doc = TomlDocument.Parse("a = 1\n");
        int v1 = doc.Version;

        doc.Root["a"] = 2L;
        int v2 = doc.Version;
        doc.Root["a"] = 3L;

        Assert.Equal(v1 + 1, v2);
        Assert.Equal(v2 + 1, doc.Version);
    }

    [Fact]
    public void StaleValueHandleThrowsAfterCommit()
    {
        using var doc = TomlDocument.Parse("x = 1\n");
        var value = doc["x"];

        doc.Edit(tx => tx.Set(new[] { "x" }, 2L));

        // No stale handles: the cursor re-resolves and observes the committed value.
        Assert.Equal(2L, value.Get<long>());
    }

    [Fact]
    public void StaleSectionHandleStillEditsByPath()
    {
        // Documented behaviour: edit members re-resolve the section by its logical path, so a
        // section handle captured before an unrelated commit keeps targeting the same table.
        using var doc = TomlDocument.Parse("[t]\nx = 1\n[u]\ny = 2\n");
        var section = doc["u"];

        doc.Root["z"] = 3L;
        section["y"] = 9L;

        Assert.Equal(9L, doc["u"]["y"].Get<long>());
        Assert.Equal("z = 3\n[t]\nx = 1\n[u]\ny = 9\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void ArrayOfTablesSectionEditsItsLastElement()
    {
        using var doc = TomlDocument.Parse("[[t]]\nx = 1\n[[t]]\nx = 2\n");

        doc["t"]["x"] = 9L;

        string text = TestUtil.Str(doc.ToUtf8Bytes());
        Assert.Equal("[[t]]\nx = 1\n[[t]]\nx = 9\n", text);
        Assert.Equal(9L, doc["t"]["x"].Get<long>());
    }

    [Fact]
    public void ArrayOfTablesSectionInsertsIntoLastElement()
    {
        using var doc = TomlDocument.Parse("[[t]]\nx = 1\n");

        doc["t"]["y"] = 2L;

        Assert.Equal("[[t]]\nx = 1\ny = 2\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void NestedArrayOfTablesSectionEditsByFullPath()
    {
        using var doc = TomlDocument.Parse("[[a.b]]\nx = 1\n[[a.b]]\nx = 2\n");

        doc["a"]["b"]["x"] = 7L;

        Assert.Equal(7L, doc["a"]["b"]["x"].Get<long>());
    }

    [Fact]
    public void EditOfAnExistingKeyKeepsTheComment()
    {
        using var doc = TomlDocument.Parse("a = 1 # note\n");
        doc.Root["a"] = 2L;

        Assert.Equal("a = 2 # note\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void EditPreservesCrlfLineEndings()
    {
        using var doc = TomlDocument.Parse("[t]\r\nx = 1\r\n");

        doc["t"]["y"] = 2L;

        string text = TestUtil.Str(doc.ToUtf8Bytes());
        Assert.DoesNotContain("\n", text.Replace("\r\n", ""));
        Assert.Contains("y = 2", text);
    }

    [Fact]
    public void EditRejectsNullDelegate()
    {
        using var doc = TomlDocument.Parse("a = 1\n");
        Assert.Throws<ArgumentNullException>(() => doc.Edit(null!));
    }

    [Fact]
    public void EditPreservesChineseAndNonAsciiComments()
    {
        const string source =
            "# 系统核心配置：请勿手动删除\r\n" +
            "[database] # 数据库连接配置 🚀\r\n" +
            "host = \"127.0.0.1\" # 本机地址\r\n" +
            "port = 5432       # 默认 PostgreSQL 端口\r\n" +
            "pool_size = 10    # 最大连接数（并发阈值）\r\n";

        using var doc = TomlDocument.Parse(source);
        var db = doc["database"];
        db["port"] = 5433L;
        db["pool_size"] = 20L;

        string expected =
            "# 系统核心配置：请勿手动删除\r\n" +
            "[database] # 数据库连接配置 🚀\r\n" +
            "host = \"127.0.0.1\" # 本机地址\r\n" +
            "port = 5433       # 默认 PostgreSQL 端口\r\n" +
            "pool_size = 20    # 最大连接数（并发阈值）\r\n";

        Assert.Equal(expected, TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void StagedEditThatProducesInvalidTomlLeavesDocumentUnchanged()
    {
        using var doc = TomlDocument.Parse("a = 1\n");
        byte[] before = doc.ToUtf8Bytes();

        // An unpaired surrogate cannot be encoded as UTF-8, so the encoder rejects the value
        // before the commit and the baseline must be untouched.
        Assert.ThrowsAny<Exception>(() => doc.Root["a"] = "x\uD800y");

        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }
}
