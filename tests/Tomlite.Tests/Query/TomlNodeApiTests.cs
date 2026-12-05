using System.Net;
using System.Numerics;
using Tomlite;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// End-to-end tests for the unified TomlNode cursor API:
/// indexers, Missing navigation, auto-vivification, implicit conversions,
/// generic reads, SetArray/AppendTable, iteration and the flat pass-through.
/// </summary>
public class TomlNodeApiTests
{
    private const string Sample = """
        title = "demo"

        [ui]
        theme = "dark"
        width = 1280
        scale = 1.25
        enabled = true

        [servers.alpha]
        ip = "10.0.0.1"
        port = 8001

        [[servers.pool]]
        name = "edge-1"
        ip = "10.0.0.2"

        [[servers.pool]]
        name = "edge-2"
        ip = "10.0.0.3"

        [ports]
        list = [8001, 8002, 8003]
        """;

    // ------------------------------------------------------------------
    // Read paths (implicit conversions + Get + TryGet)
    // ------------------------------------------------------------------

    [Fact]
    public void ImplicitReads_ReturnTypedValues()
    {
        using var doc = TomlDocument.Parse(Sample);

        string theme = doc["ui"]["theme"];
        int width = doc["ui"]["width"];
        double scale = doc["ui"]["scale"];
        bool enabled = doc["ui"]["enabled"];
        long port = doc["servers"]["alpha"]["port"];

        Assert.Equal("dark", theme);
        Assert.Equal(1280, width);
        Assert.Equal(1.25, scale);
        Assert.True(enabled);
        Assert.Equal(8001, port);
    }

    [Fact]
    public void GetWithDefault_MissingReturnsDefault_TypeErrorThrows()
    {
        using var doc = TomlDocument.Parse(Sample);

        Assert.Equal(1280, doc["ui"]["width"].Get(960));
        Assert.Equal("Concord", doc["missing"]["deep"].Get("Concord"));
        Assert.Throws<TomlTypeMismatchException>(() => doc["ui"]["theme"].Get(42));
    }

    [Fact]
    public void TryGet_NeverThrows()
    {
        using var doc = TomlDocument.Parse(Sample);

        Assert.True(doc["ui"]["width"].TryGet(out int ok));
        Assert.Equal(1280, ok);

        Assert.False(doc["nope"]["nothing"].TryGet(out int missing));
        Assert.Equal(0, missing);

        // Wrong type also returns false (standard .NET Try* semantics).
        Assert.False(doc["ui"]["theme"].TryGet(out int wrongType));
    }

    [Fact]
    public void StrictGet_ThrowsOnMissing()
    {
        using var doc = TomlDocument.Parse(Sample);
        Assert.Throws<TomlKeyNotFoundException>(() => doc["ui"]["nope"].Get<int>());
    }

    [Fact]
    public void ParsableTargets_ParseFromRawTokens()
    {
        using var doc = TomlDocument.Parse(Sample);

        IPAddress ip = doc["servers"]["alpha"]["ip"].Get<IPAddress>();
        Assert.Equal(IPAddress.Parse("10.0.0.1"), ip);
    }

    // ------------------------------------------------------------------
    // State inspection
    // ------------------------------------------------------------------

    [Fact]
    public void MissingNavigation_DoesNotThrow()
    {
        using var doc = TomlDocument.Parse(Sample);

        var missing = doc["does"]["not"]["exist"];
        Assert.False(missing.Exists);
        Assert.Equal(TomlKind.Missing, missing.Kind);
        Assert.False(missing.IsTable);
        Assert.False(missing.IsScalar);
        Assert.Equal(0, missing.Count);
    }

    [Fact]
    public void KindAndPredicates_ReportCorrectly()
    {
        using var doc = TomlDocument.Parse(Sample);

        Assert.True(doc["ui"].IsTable);
        Assert.True(doc["ports"]["list"].IsArray);
        Assert.True(doc["servers"]["pool"].IsArray); // array of tables
        Assert.True(doc["title"].IsScalar);
        Assert.Equal(TomlKind.String, doc["title"].Kind);
        Assert.Equal(TomlKind.Integer, doc["ui"]["width"].Kind);
    }

    [Fact]
    public void RawUtf8_KeepsSourceToken()
    {
        using var doc = TomlDocument.Parse(Sample);
        Assert.Equal("[8001, 8002, 8003]"u8.ToArray(), doc["ports"]["list"].RawUtf8.ToArray());
    }

    // ------------------------------------------------------------------
    // Writes (upsert + auto-vivification)
    // ------------------------------------------------------------------

    [Fact]
    public void IndexerWrite_UpdatesExistingValue_PreservingLine()
    {
        using var doc = TomlDocument.Parse(Sample);
        doc["ui"]["theme"] = "light";

        Assert.Equal("light", doc["ui"]["theme"]);
        Assert.Contains("theme = \"light\"", doc.ToTomlString());
        Assert.Contains("title = \"demo\"", doc.ToTomlString()); // document structure intact
    }

    [Fact]
    public void IndexerWrite_AutoCreatesMissingTables()
    {
        using var doc = TomlDocument.Parse(Sample);
        doc["database"]["primary"]["port"] = 5432;

        Assert.Equal(5432, (int)doc["database"]["primary"]["port"]);
        Assert.Contains("database.primary.port = 5432", doc.ToTomlString());
    }

    [Fact]
    public void ReadYourOwnWrites_AfterSet()
    {
        using var doc = TomlDocument.Parse(Sample);

        var section = doc["ui"];
        section["theme"] = "light";
        Assert.Equal("light", section["theme"]); // handle stays usable, no staleness
        Assert.Equal("light", doc["ui"]["theme"]);
    }

    [Fact]
    public void RootIndexer_WriteAndRead()
    {
        using var doc = TomlDocument.Create();
        doc["name"] = "app";
        string name = doc["name"];
        Assert.Equal("app", name);
    }

    // ------------------------------------------------------------------
    // Arrays
    // ------------------------------------------------------------------

    [Fact]
    public void SetArray_SupportsCollectionExpressions()
    {
        using var doc = TomlDocument.Parse(Sample);
        doc["ports"]["list"].SetArray([9001, 9002]);

        Assert.Equal(2, doc["ports"]["list"].Count);
        Assert.Equal(9001, (int)doc["ports"]["list"][0]);
        Assert.Equal(9002, (int)doc["ports"]["list"][^1]);
    }

    [Fact]
    public void SetArray_CreatesMissingPath()
    {
        using var doc = TomlDocument.Create();
        doc["net"]["retry"]["delays"].SetArray([100, 200, 400]);

        Assert.Equal(3, doc["net"]["retry"]["delays"].Count);
        Assert.Equal(400, (int)doc["net"]["retry"]["delays"][2]);
    }

    [Fact]
    public void ArrayIndexing_AndBackwardIndex()
    {
        using var doc = TomlDocument.Parse(Sample);

        Assert.Equal(8001, (int)doc["ports"]["list"][0]);
        Assert.Equal(8003, (int)doc["ports"]["list"][^1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => doc["ports"]["list"][99]);
    }

    [Fact]
    public void ArrayOfTables_IndexAndElementNavigation()
    {
        using var doc = TomlDocument.Parse(Sample);

        Assert.Equal(2, doc["servers"]["pool"].Count);
        Assert.Equal("edge-1", doc["servers"]["pool"][0]["name"]);
        Assert.Equal("edge-2", doc["servers"]["pool"][^1]["name"]);
        Assert.Equal("10.0.0.3", doc["servers"]["pool"][1]["ip"]);
    }

    [Fact]
    public void AppendTable_GrowsArrayOfTables()
    {
        using var doc = TomlDocument.Parse(Sample);

        var srv = doc["servers"]["pool"].AppendTable();
        srv["name"] = "edge-3";
        srv["ip"] = "10.0.0.99";

        Assert.Equal(3, doc["servers"]["pool"].Count);
        Assert.Equal("edge-3", doc["servers"]["pool"][^1]["name"]);
        Assert.Equal("edge-3", doc["servers"]["pool"][2]["name"]);
    }

    [Fact]
    public void AppendTable_CreatesContainerWhenMissing()
    {
        using var doc = TomlDocument.Create();
        doc["workers"].AppendTable()["id"] = 1;

        Assert.Equal(1, doc["workers"].Count);
        Assert.Equal(1, (int)doc["workers"][0]["id"]);
    }

    // ------------------------------------------------------------------
    // Tables: contains/remove/iteration
    // ------------------------------------------------------------------

    [Fact]
    public void ContainsKey_AndRemove()
    {
        using var doc = TomlDocument.Parse(Sample);

        Assert.True(doc["ui"].ContainsKey("theme"));
        Assert.False(doc["ui"].ContainsKey("nope"));

        Assert.True(doc["ui"].Remove("theme"));
        Assert.False(doc["ui"].ContainsKey("theme"));
        Assert.False(doc["ui"].Remove("theme")); // second remove: false
    }

    [Fact]
    public void FlatRemove_ByPath()
    {
        using var doc = TomlDocument.Parse(Sample);
        Assert.True(doc.Remove("ui", "theme"));
        Assert.False(doc.ContainsKey("ui", "theme"));
    }

    [Fact]
    public void IterateTable_WithTupleDeconstruction()
    {
        using var doc = TomlDocument.Parse(Sample);

        var keys = new List<string>();
        foreach (var (key, val) in doc["ui"])
        {
            keys.Add(key);
            Assert.True(val.Exists);
        }

        Assert.Equal(new[] { "theme", "width", "scale", "enabled" }, keys);
    }

    [Fact]
    public void IterateKeys_AndElements()
    {
        using var doc = TomlDocument.Parse(Sample);

        var portKeys = new List<string>(); foreach (var k in doc["ports"].Keys) portKeys.Add(k);
        Assert.Equal(new[] { "list" }, portKeys);
        var portVals = new List<int>(); foreach (var e in doc["ports"]["list"].Elements) portVals.Add(e);
        Assert.Equal(new[] { 8001, 8002, 8003 }, portVals);
        var names = new List<string>(); foreach (var e in doc["servers"]["pool"].Elements) names.Add(e["name"]);
        Assert.Equal(new[] { "edge-1", "edge-2" }, names);
    }

    [Fact]
    public void IterateUtf8Keys_ReturnsKeysWithoutStrings()
    {
        using var doc = TomlDocument.Parse(Sample);

        var keys = new List<string>();
        foreach (ReadOnlySpan<byte> utf8Key in doc["ui"].Utf8Keys)
        {
            keys.Add(System.Text.Encoding.UTF8.GetString(utf8Key));
        }
        Assert.Contains("theme", keys);
    }

    // ------------------------------------------------------------------
    // Flat pass-through API
    // ------------------------------------------------------------------

    [Fact]
    public void FlatGetSet_TryGet_AndContains()
    {
        using var doc = TomlDocument.Parse(Sample);

        Assert.Equal(1280, doc.Get<int>("ui", "width"));
        Assert.Equal(1280, doc.GetOrDefault(0, "ui", "width"));
        Assert.Equal(0, doc.GetOrDefault(0, "ui", "missing"));
        Assert.True(doc.TryGet(out int w, "ui", "width"));
        Assert.Equal(1280, w);
        Assert.False(doc.TryGet(out int _, "ui", "missing"));

        doc.Set(1920, "ui", "width");
        Assert.Equal(1920, doc.Get<int>("ui", "width"));

        Assert.True(doc.ContainsKey("servers", "alpha"));
        Assert.True(doc.ContainsKey("servers", "pool"));
    }

    [Fact]
    public void FlatSet_AutoCreatesTables()
    {
        using var doc = TomlDocument.Create();
        doc.Set(true, "cache", "redis", "enabled");
        Assert.True(doc.Get<bool>("cache", "redis", "enabled"));
    }

    [Fact]
    public void GetRawUtf8_Flat()
    {
        using var doc = TomlDocument.Parse(Sample);
        Assert.Equal("[8001, 8002, 8003]"u8.ToArray(), doc.GetRawUtf8("ports", "list").ToArray());
    }

    // ------------------------------------------------------------------
    // Dynamic path (injection-safe)
    // ------------------------------------------------------------------

    [Fact]
    public void DynamicPathsWithDots_AddressLiteralKeys()
    {
        using var doc = TomlDocument.Parse("""
            [site]
            "google.com" = true
            """);

        Assert.True(doc.Get<bool>("site", "google.com"));
        Assert.True(doc["site"]["google.com"]);
    }

    // ------------------------------------------------------------------
    // Save / Edit integration
    // ------------------------------------------------------------------

    [Fact]
    public void BatchEdit_AppliesAllWrites()
    {
        using var doc = TomlDocument.Parse(Sample);
        doc.Batch(d =>
        {
            d["ui"]["theme"] = "light";
            d["cache"]["redis"]["enabled"] = true;
            d["ports"]["list"].SetArray([6379, 6380]);
        });

        Assert.Equal("light", doc["ui"]["theme"]);
        Assert.True(doc["cache"]["redis"]["enabled"]);
        Assert.Equal(6379, (int)doc["ports"]["list"][0]);
    }

    [Fact]
    public void PreserveMode_KeepsCommentsAndLayout()
    {
        const string text = """
            # app configuration
            [ui]
            # the theme
            theme = "dark" # trailing
            """;

        using var doc = TomlDocument.Parse(text);
        doc["ui"]["theme"] = "light";

        var output = doc.ToTomlString();
        Assert.Contains("# app configuration", output);
        Assert.Contains("# the theme", output);
        Assert.Contains("theme = \"light\" # trailing", output);
    }

    // ------------------------------------------------------------------
    // Pending AppendTable elements: flush, nesting, staleness, dedup
    // ------------------------------------------------------------------

    [Fact]
    public void AppendTable_FlushesOnRenderWithoutAnyRead()
    {
        using var doc = TomlDocument.Create();
        var e = doc["servers"].AppendTable();
        e["name"] = "e1";

        // No read between AppendTable and rendering: the save path must flush.
        var output = doc.ToTomlString();
        Assert.Contains("[[servers]]", output);
        Assert.Contains("name = \"e1\"", output);
    }

    [Fact]
    public void AppendTable_NestedKeysKeepDottedStructure()
    {
        using var doc = TomlDocument.Create();
        var e = doc["servers"].AppendTable();
        e["name"] = "e1";
        e["tls"]["enabled"] = true;
        e["tls"]["cert"] = "/c.pem";
        e["ports"].SetArray([8001]);

        var output = doc.ToTomlString();
        Assert.Contains("tls.enabled = true", output);
        Assert.Contains("tls.cert = \"/c.pem\"", output);
        Assert.Contains("ports = [8001]", output);
        Assert.DoesNotContain("\nenabled = true", output);
    }

    [Fact]
    public void FlatReads_FlushPendingElement()
    {
        using var doc = TomlDocument.Create();
        doc["servers"].AppendTable()["name"] = "e1";

        Assert.True(doc.ContainsKey("servers"));
        Assert.Equal("e1", doc.Get<string>("servers", "name"));
    }

    [Fact]
    public void StalePendingCursor_WriteThrows()
    {
        using var doc = TomlDocument.Create();
        var e = doc["servers"].AppendTable();
        e["name"] = "e1";

        int count = doc["servers"].Count; // flush

        Assert.Throws<InvalidOperationException>(() => e["port"] = 8080);
        var output = doc.ToTomlString();
        Assert.Contains("name = \"e1\"", output);
        Assert.DoesNotContain("port", output);
    }

    [Fact]
    public void PendingElement_DuplicateKey_LastWriteWins()
    {
        using var doc = TomlDocument.Create();
        var e = doc["x"].AppendTable();
        e["a"] = 1;
        e["a"] = 2;

        var output = doc.ToTomlString();
        Assert.Contains("a = 2", output);
        Assert.DoesNotContain("a = 1", output);
    }

    [Fact]
    public void AppendTable_OnExistingPlainTable_ThrowsEarly()
    {
        using var doc = TomlDocument.Parse("[t]\nk = 1\n");
        Assert.Throws<TomlUnsupportedEditException>(() => doc["t"].AppendTable());
    }

    [Fact]
    public void AppendTable_OnRoot_Throws()
    {
        using var doc = TomlDocument.Create();
        Assert.Throws<TomlUnsupportedEditException>(() => doc.Root.AppendTable());
    }

    [Fact]
    public void AppendTable_AfterDispose_Throws()
    {
        var doc = TomlDocument.Create();
        doc.Dispose();
        Assert.Throws<ObjectDisposedException>(() => doc.Root["x"].AppendTable());
    }

    // ------------------------------------------------------------------
    // UpsertAutoCreate: dotted keys preserve intermediate segments
    // ------------------------------------------------------------------

    [Fact]
    public void UpsertAutoCreate_KeepsMissingMiddleSegments()
    {
        using var doc = TomlDocument.Parse("[database]\nname = \"db\"\n");
        doc["database"]["primary"]["port"] = 5432;

        var output = doc.ToTomlString();
        Assert.Contains("primary.port = 5432", output);
        Assert.True(doc.ContainsKey("database", "primary", "port"));
    }

    [Fact]
    public void UpsertAutoCreate_NestedKeyInLastArrayElement_KeepsStructure()
    {
        using var doc = TomlDocument.Parse("[[t]]\nid = 1\n");
        doc["t"]["tls"]["enabled"] = true;

        var output = doc.ToTomlString();
        Assert.Contains("tls.enabled = true", output);
        Assert.DoesNotContain("\nenabled = true", output);
        Assert.True(doc.ContainsKey("t", "tls", "enabled"));
    }

    // ------------------------------------------------------------------
    // TryGet overflow contract (never throws)
    // ------------------------------------------------------------------

    [Fact]
    public void TryGetInt_OnInt64Overflow_ReturnsFalse()
    {
        using var doc = TomlDocument.Parse("v = 9223372036854775807\n");
        Assert.False(doc["v"].TryGet(out int _));
        Assert.Throws<TomlTypeMismatchException>(() => doc["v"].Get<int>());
    }

    [Fact]
    public void GetInt_Overflow_CarriesRealPath()
    {
        using var doc = TomlDocument.Parse("[sec]\nv = 9223372036854775807\n");
        try
        {
            doc["sec"]["v"].Get<int>();
            Assert.Fail("expected TomlTypeMismatchException");
        }
        catch (TomlTypeMismatchException ex)
        {
            Assert.Equal("sec.v", ex.Path);
            Assert.Equal("IntegerOverflow", ex.Data["Reason"]);
        }
    }

    [Fact]
    public void GetInt_OnInt32Overflow_DataCarriesOriginalLongValue()
    {
        // docs/API.md Get<T> contract: an Int32 overflow on an in-range long throws
        // a mismatch annotated with the original long value, not just a failure.
        using var doc = TomlDocument.Parse("x = 9223372036854775807\n");

        var ex = Assert.Throws<TomlTypeMismatchException>(() => doc["x"].Get<int>());
        Assert.Equal("IntegerOverflow", ex.Data["Reason"]);
        Assert.Equal(9223372036854775807L, ex.Data["Value"]);
        Assert.IsType<long>(ex.Data["Value"]);
    }

    // ------------------------------------------------------------------
    // Transactions: EnsureSection + Upsert, Batch non-atomicity, Root
    // ------------------------------------------------------------------

    [Fact]
    public void Edit_EnsureSectionThenUpsertChild_InOneTransaction()
    {
        using var doc = TomlDocument.Create();

        doc.Edit(tx =>
        {
            tx.EnsureSection(new[] { "logging" });
            tx.Upsert(new[] { "logging", "level" }, "debug");
        });

        var output = doc.ToTomlString();
        Assert.Contains("[logging]", output);
        Assert.Contains("level = \"debug\"", output);
        Assert.Equal("debug", doc["logging"]["level"]);
    }

    [Fact]
    public void Batch_IsNotAtomic_EarlierWritesStayCommittedOnException()
    {
        using var doc = TomlDocument.Parse("theme = \"dark\"\n");

        Assert.Throws<InvalidOperationException>(() =>
        {
            doc.Batch(d =>
            {
                d["theme"] = "light";
                throw new InvalidOperationException("boom");
            });
        });

        // Batch commits incrementally: the earlier write survives (unlike Edit).
        Assert.Equal("light", doc["theme"]);
    }

    [Fact]
    public void Batch_AfterDispose_Throws()
    {
        var doc = TomlDocument.Create();
        doc.Dispose();
        Assert.Throws<ObjectDisposedException>(() => doc.Batch(_ => { }));
    }

    [Fact]
    public void Root_EnumeratesTopLevelKeys()
    {
        using var doc = TomlDocument.Parse("a = 1\n[b]\nc = 2\n");

        var keys = new List<string>();
        foreach (var (key, _) in doc.Root)
        {
            keys.Add(key);
        }
        Assert.Equal(new[] { "a", "b" }, keys);
    }

    // ------------------------------------------------------------------
    // Remove through element cursors (exact-element addressing)
    // ------------------------------------------------------------------

    [Fact]
    public void Remove_OnIndexedArrayTableElement_RemovesFromThatElement()
    {
        using var doc = TomlDocument.Parse("[[t]]\nx = 1\ny = 10\n\n[[t]]\nx = 2\ny = 20\n");

        Assert.True(doc["t"][0].Remove("x"));

        var output = doc.ToTomlString();
        Assert.DoesNotContain("x = 1", output);
        Assert.Contains("x = 2", output);
        Assert.Contains("y = 10", output);
    }

    // ------------------------------------------------------------------
    // Inline-table member remove (direct members; separator-aware interval)
    // ------------------------------------------------------------------

    [Fact]
    public void Remove_InsideInlineTable_RemovesTheMemberWithItsSeparator()
    {
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2 }\n");
        int version = doc.Version;

        Assert.True(doc["a"].Remove("b"));

        Assert.Equal("a = { c = 2 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.False(doc["a"].ContainsKey("b"));
        Assert.Equal(2L, (long)doc["a"]["c"]);
        Assert.Equal(version + 1, doc.Version);
    }

    // ------------------------------------------------------------------
    // Scalar assignment to an array-of-tables element is rejected
    // ------------------------------------------------------------------

    [Fact]
    public void AssignScalar_ToArrayTableElement_Throws()
    {
        using var doc = TomlDocument.Parse("[[t]]\nx = 1\n");
        Assert.Throws<TomlUnsupportedEditException>(() => doc["t"][0] = 5);
    }

    [Fact]
    public void ContainsKey_OnArrayOfTables_UsesOnlyTheLastElement()
    {
        using var doc = TomlDocument.Parse("[[t]]\nfirst = 1\n[[t]]\nlast = 2\n");

        Assert.True(doc["t"].ContainsKey("last"));
        Assert.False(doc["t"].ContainsKey("first"));
        Assert.False(doc["t"].ContainsKey("t"));
    }

    [Fact]
    public void FailedPendingFlush_KeepsStagedValuesForRetry()
    {
        using var doc = TomlDocument.Parse("keep = 1\n", new TomlParseOptions { MaxTokenLength = 12 });
        var pending = doc["items"].AppendTable();
        pending["name"] = "longer than the token limit";
        pending["count"] = 2;

        Assert.Throws<TomlResourceLimitException>(() => doc.ToUtf8Bytes());
        Assert.Equal(1, doc.Version);

        pending["name"] = "short";
        Assert.Equal(2L, doc["items"][0]["count"].Get<long>());
        Assert.Equal("short", pending["name"].Get<string>());
        Assert.Equal(2, doc.Version);
    }

    // ------------------------------------------------------------------
    // Discarding an unrecoverable pending flush
    // ------------------------------------------------------------------

    [Fact]
    public void DiscardPendingElement_AfterUnrecoverableFlushFailure_RestoresDocument()
    {
        using var doc = TomlDocument.Parse("keep = 1\n", new TomlParseOptions { MaxTokenLength = 12 });
        var pending = doc["items"].AppendTable();
        pending["name"] = "longer than the token limit";
        pending["count"] = 2;

        // The staged token exceeds the document's resource limit: every read retries
        // the flush and throws the same exception (unfixable through the staged values).
        Assert.Throws<TomlResourceLimitException>(() => doc.Get<long>("keep"));
        Assert.Equal(1, doc.Version);

        doc.DiscardPendingElement();

        // Back on the committed baseline: readable, original bytes, version unchanged,
        // and the staged entries (including the whole [[items]] container) never landed.
        Assert.Equal(1L, doc.Get<long>("keep"));
        Assert.Equal("keep = 1\n", doc.ToTomlString());
        Assert.Equal(1, doc.Version);
        Assert.False(doc.ContainsKey("items"));

        // The document is not wedged: a fresh AppendTable works normally.
        var retry = doc["items"].AppendTable();
        retry["name"] = "short";
        Assert.Equal("short", doc["items"][0]["name"].Get<string>());
        Assert.Equal(2, doc.Version);
    }

    [Fact]
    public void DiscardPendingElement_WithoutPendingElement_IsNoOp()
    {
        using var doc = TomlDocument.Parse("keep = 1\n");
        byte[] before = doc.ToUtf8Bytes();

        doc.DiscardPendingElement();
        doc.DiscardPendingElement();

        Assert.Equal(1, doc.Version);
        Assert.Equal(before, doc.ToUtf8Bytes());
        Assert.Equal(1L, doc.Get<long>("keep"));
    }

    [Fact]
    public void DiscardPendingElement_AfterDispose_Throws()
    {
        var doc = TomlDocument.Create();
        doc.Dispose();
        Assert.Throws<ObjectDisposedException>(() => doc.DiscardPendingElement());
    }

    [Fact]
    public void DiscardPendingElement_DiscardedCursorReadsMissingAndRejectsWrites()
    {
        // After a discard the staged element never existed: the old cursor and its
        // children resolve as Missing for reads, while writes reject the stale
        // staging cursor outright — a re-created container must never silently
        // receive them.
        using var doc = TomlDocument.Parse("keep = 1\n", new TomlParseOptions { MaxTokenLength = 12 });
        var pending = doc["items"].AppendTable();
        pending["name"] = "longer than the token limit";
        var child = pending["count"];
        Assert.Throws<TomlResourceLimitException>(() => doc.Get<long>("keep"));

        doc.DiscardPendingElement();

        // Reads: Missing (the element never committed).
        Assert.False(pending.Exists);
        Assert.False(pending["name"].Exists);
        Assert.False(child.Exists);

        // Writes: the stale staging cursor is rejected, not silently re-routed.
        Assert.Throws<InvalidOperationException>(() => pending["name"] = "x");
        Assert.Throws<InvalidOperationException>(() => child["k"] = "x");

        // Still on the committed baseline.
        Assert.Equal(1L, doc.Get<long>("keep"));
        Assert.Equal(1, doc.Version);
    }

    [Fact]
    public void StaleStagingCursorWrite_AfterCommit_ExplainsAlreadyCommitted()
    {
        using var doc = TomlDocument.Parse("");
        var pending = doc["servers"].AppendTable();
        pending["name"] = "alpha";
        _ = doc.Root.Count; // any read commits the element

        // Indexer staging guard: keep the committed diagnosis and the [^1] re-query hint.
        var ex = Assert.Throws<InvalidOperationException>(() => pending["extra"] = 1);
        Assert.Contains("already committed", ex.Message);
        Assert.Contains("[^1]", ex.Message);

        // SetArray staging guard: same committed diagnosis.
        var arrayEx = Assert.Throws<InvalidOperationException>(() => pending["tags"].SetArray(1L, 2L));
        Assert.Contains("already committed", arrayEx.Message);
        Assert.Contains("[^1]", arrayEx.Message);

        // SetInlineTable staging guard: same committed diagnosis.
        var inlineEx = Assert.Throws<InvalidOperationException>(
            () => pending["point"].SetInlineTable(new Dictionary<string, object?> { ["x"] = 1 }));
        Assert.Contains("already committed", inlineEx.Message);
        Assert.Contains("[^1]", inlineEx.Message);
    }

    [Fact]
    public void StaleStagingCursorWrite_AfterDiscard_ExplainsDiscard()
    {
        using var doc = TomlDocument.Parse("keep = 1\n", new TomlParseOptions { MaxTokenLength = 12 });
        var pending = doc["items"].AppendTable();
        pending["name"] = "longer than the token limit";
        Assert.Throws<TomlResourceLimitException>(() => doc.Get<long>("keep"));

        doc.DiscardPendingElement();

        // Indexer staging guard: the element was discarded, never committed — the
        // message must not claim "already committed" nor point at [^1].
        var ex = Assert.Throws<InvalidOperationException>(() => pending["name"] = "x");
        Assert.Contains("discarded via DiscardPendingElement", ex.Message);
        Assert.DoesNotContain("already committed", ex.Message);

        // SetArray staging guard.
        var arrayEx = Assert.Throws<InvalidOperationException>(() => pending["tags"].SetArray(1L, 2L));
        Assert.Contains("discarded via DiscardPendingElement", arrayEx.Message);
        Assert.DoesNotContain("already committed", arrayEx.Message);

        // SetInlineTable staging guard.
        var inlineEx = Assert.Throws<InvalidOperationException>(
            () => pending["point"].SetInlineTable(new Dictionary<string, object?> { ["x"] = 1 }));
        Assert.Contains("discarded via DiscardPendingElement", inlineEx.Message);
        Assert.DoesNotContain("already committed", inlineEx.Message);
    }

    [Theory]
    [InlineData("entries")]
    [InlineData("keys")]
    [InlineData("utf8")]
    public void PendingElement_FirstEnumerationDoesNotRepeatTheFirstKey(string view)
    {
        using var doc = TomlDocument.Create();
        var pending = doc["items"].AppendTable();
        pending["name"] = "ready";
        pending["count"] = 2;
        var keys = new List<string>();

        switch (view)
        {
            case "entries":
                foreach (var (key, _) in pending.Entries) keys.Add(key);
                break;
            case "keys":
                foreach (var key in pending.Keys) keys.Add(key);
                break;
            case "utf8":
                foreach (var key in pending.Utf8Keys) keys.Add(System.Text.Encoding.UTF8.GetString(key));
                break;
        }

        Assert.Equal(new[] { "name", "count" }, keys);
        Assert.Equal(2, doc.Version);
    }

    [Fact]
    public void PendingElement_FirstElementEnumerationDoesNotRepeatOrDropElements()
    {
        using var doc = TomlDocument.Create();
        var pending = doc["items"].AppendTable();
        pending["arr"].SetArray(1L, 2L, 3L);

        // The first MoveNext resolves the owner, which commits the pending element;
        // the owner count, host node and sibling cursor must come from the
        // post-commit baseline — a pre-commit count yields an empty enumeration and
        // a wrong version. (Unlike the table enumerators, the element enumerator
        // relocates position-preserving on a version change, so the version-capture
        // order alone is not observable here.)
        var values = new List<long>();
        foreach (var element in pending["arr"].Elements)
        {
            values.Add(element.Get<long>());
        }

        Assert.Equal(new[] { 1L, 2L, 3L }, values);
        // The committed baseline itself holds the array (fresh navigation from root).
        Assert.Equal(2L, doc["items"][0]["arr"][1].Get<long>());
        Assert.Equal(2, doc.Version);
    }

    [Fact]
    public void Remove_ResolvesKeysInPendingArrayTableElement()
    {
        using var doc = TomlDocument.Parse("[[t]]\nkeep = 1\n");
        var pending = doc["t"].AppendTable();
        pending["remove"] = 2;

        Assert.True(doc.Remove("t", "remove"));
        Assert.Equal(1L, doc["t"][0]["keep"].Get<long>());
        Assert.False(doc["t"][1]["remove"].Exists);
    }

    [Fact]
    public void Remove_OnIndexedNestedArrayTable_TargetsTheLocalLastElement()
    {
        using var doc = TomlDocument.Parse("[[outer]]\n[[outer.inner]]\nx = 1\n[[outer.inner]]\nx = 2\n[[outer]]\n[[outer.inner]]\nx = 3\n");
        var inner = doc["outer"][0]["inner"];

        Assert.True(inner.Remove("x"));
        Assert.False(inner.ContainsKey("x"));
        Assert.Equal(1L, inner[0]["x"].Get<long>());
        Assert.Equal(3L, doc["outer"][1]["inner"][0]["x"].Get<long>());
    }

    [Theory]
    [InlineData("[[items]]\nkeep = 1\n[[items]]\nkeep = 2\n")]
    [InlineData("items = [{ keep = 1 }, { keep = 2 }]\n")]
    public void ContainerSetters_CreateMissingKeysOnAnIndexedElement(string input)
    {
        using var doc = TomlDocument.Parse(input);
        var first = doc["items"][0];

        first["list"].SetArray(1, 2);
        first["nested"].SetInlineTable(new Dictionary<string, object?> { ["name"] = "first" });

        using var re = TomlDocument.Parse(doc.ToUtf8Bytes());
        Assert.Equal(2L, re["items"][0]["list"][1].Get<long>());
        Assert.Equal("first", re["items"][0]["nested"]["name"].Get<string>());
        Assert.False(re["items"][1]["nested"].Exists);
        Assert.Equal(2L, re["items"][1]["keep"].Get<long>());
    }

    [Fact]
    public void AssignTable_ToArrayTableElement_UpsertsDirectValuesAtomically()
    {
        using var source = TomlDocument.Parse("[template]\nx = 0x2A\nlabel = 'from template'\nvalues = [2, 3]\n");
        using var doc = TomlDocument.Parse("[[t]]\nx = 1 # keep\n\n[[t]]\nx = 2\n");

        doc["t"][0] = source["template"];

        Assert.Equal("[[t]]\nx = 0x2A # keep\nlabel = 'from template'\nvalues = [2, 3]\n\n[[t]]\nx = 2\n", doc.ToTomlString());
        Assert.Equal(2, doc.Version);
    }

    [Fact]
    public void AssignTable_ToArrayTableElement_RejectsSubheadersWithoutPartialWrites()
    {
        using var doc = TomlDocument.Parse("[template]\nx = 3\n[template.child]\ny = 4\n[[t]]\nx = 1\n");
        byte[] before = doc.ToUtf8Bytes();

        Assert.Throws<TomlUnsupportedEditException>(() => doc["t"][0] = doc["template"]);

        Assert.Equal(before, doc.ToUtf8Bytes());
        Assert.Equal(1, doc.Version);
    }

    [Fact]
    public void LeapSeconds_ArePreservedInTomlButNotConvertedToBclTypes()
    {
        using var doc = TomlDocument.Parse("time = 12:00:60\nlocal = 2024-01-01T12:00:60\noffset = 2024-01-01T12:00:60Z\n");

        Assert.Equal(60, doc.Get<TomlLocalTime>("time").Second);
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.Get<TimeOnly>("time"));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc["local"].Get<DateTime>());
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.Get<DateTimeOffset>("offset"));
        Assert.False(doc.TryGet<TimeOnly>(out _, "time"));
        Assert.False(doc["local"].TryGet<DateTime>(out _));
        Assert.False(doc.TryGet<DateTimeOffset>(out _, "offset"));
    }

    [Fact]
    public void TryGet_ReportsUnrepresentableBclDatesAndOffsetsAsFalse()
    {
        using var doc = TomlDocument.Parse("date = 0000-01-01\noffset = 2024-01-01T12:00:00+20:00\n");

        Assert.Equal(0, doc.Get<TomlLocalDate>("date").Year);
        Assert.Equal(1200, doc.Get<TomlOffsetDateTime>("offset").OffsetMinutes);
        Assert.False(doc.TryGet<DateOnly>(out _, "date"));
        Assert.False(doc["offset"].TryGet<DateTimeOffset>(out _));
    }

    // ------------------------------------------------------------------
    // Overflow errors report the token's real line
    // ------------------------------------------------------------------

    [Fact]
    public void IntegerOverflow_ReportsTokenLine()
    {
        const string text = "\n\n\nv = 99999999999999999999999999\n";

        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(text));
        Assert.Equal(TomlErrorCode.NumericOverflow, ex.Code);
        Assert.Equal(4, ex.Line);
    }

    [Fact]
    public void FloatOverflow_ReportsTokenLine()
    {
        const string text = "\n\nv = 1e999\n";

        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(text));
        Assert.Equal(TomlErrorCode.NumericOverflow, ex.Code);
        Assert.Equal(3, ex.Line);
    }

    // ------------------------------------------------------------------
    // Parsable numeric token normalization (hex/underscore)
    // ------------------------------------------------------------------

    [Fact]
    public void ParsableReads_AcceptHexAndUnderscoreTokens()
    {
        using var doc = TomlDocument.Parse("h = 0xFF\nu = 1_000\n");

        Assert.Equal(255, (int)doc["h"].Get<Int128>());
        Assert.Equal(1000, (long)doc["u"].Get<BigInteger>());
        Assert.Equal(1000m, doc["u"].Get<decimal>());
        Assert.Equal(1000f, doc["u"].Get<float>());
    }

    // ------------------------------------------------------------------
    // Non-finite float lexemes: the writer emits inf/-inf/nan, so reads
    // must accept every lexeme the parser validates (inf, +inf, -inf,
    // nan, +nan, -nan — lowercase per spec) for both float and double.
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("inf", "+Inf")]
    [InlineData("+inf", "+Inf")]
    [InlineData("-inf", "-Inf")]
    [InlineData("nan", "NaN")]
    [InlineData("+nan", "NaN")]
    [InlineData("-nan", "NaN")]
    public void HandwrittenNonFiniteLexemes_ReadAsFloatAndDouble(string lexeme, string expected)
    {
        using var doc = TomlDocument.Parse($"x = {lexeme}\n");

        if (expected == "NaN")
        {
            Assert.True(float.IsNaN(doc.Get<float>("x")));
            Assert.True(double.IsNaN(doc.Get<double>("x")));
            Assert.True(float.IsNaN(doc["x"].Get<float>()));
            Assert.True(doc.TryGet<float>(out var f, "x"));
            Assert.True(float.IsNaN(f));
            Assert.True(doc.TryGet<double>(out var d, "x"));
            Assert.True(double.IsNaN(d));
        }
        else
        {
            var expectedFloat = expected == "+Inf" ? float.PositiveInfinity : float.NegativeInfinity;
            var expectedDouble = expected == "+Inf" ? double.PositiveInfinity : double.NegativeInfinity;
            Assert.Equal(expectedFloat, doc.Get<float>("x"));
            Assert.Equal(expectedDouble, doc.Get<double>("x"));
            Assert.Equal(expectedFloat, doc["x"].Get<float>());
            Assert.True(doc.TryGet<float>(out var f, "x"));
            Assert.Equal(expectedFloat, f);
            Assert.True(doc.TryGet<double>(out var d, "x"));
            Assert.Equal(expectedDouble, d);
        }
    }

    [Theory]
    [InlineData(float.PositiveInfinity, "inf")]
    [InlineData(float.NegativeInfinity, "-inf")]
    [InlineData(float.NaN, "nan")]
    public void FloatNonFiniteValues_RoundTripThroughEmittedLexemes(float value, string lexeme)
    {
        using var doc = TomlDocument.Parse("x = 0.0\n");
        doc.Set(value, "x");

        string emitted = System.Text.Encoding.UTF8.GetString(doc.ToUtf8Bytes());
        Assert.Equal("x = " + lexeme + "\n", emitted);

        using var reparsed = TomlDocument.Parse(emitted);
        var back = reparsed.Get<float>("x");
        if (float.IsNaN(value))
        {
            Assert.True(float.IsNaN(back));
            Assert.True(double.IsNaN(reparsed.Get<double>("x")));
        }
        else
        {
            Assert.Equal(value, back);
            Assert.Equal((double)value, reparsed.Get<double>("x"));
        }
        Assert.True(reparsed.TryGet<float>(out var f, "x"));
        if (float.IsNaN(value)) Assert.True(float.IsNaN(f)); else Assert.Equal(value, f);
    }

    [Theory]
    [InlineData(double.PositiveInfinity, "inf")]
    [InlineData(double.NegativeInfinity, "-inf")]
    [InlineData(double.NaN, "nan")]
    public void DoubleNonFiniteValues_RoundTripThroughEmittedLexemes(double value, string lexeme)
    {
        using var doc = TomlDocument.Parse("x = 0.0\n");
        doc.Set(value, "x");

        string emitted = System.Text.Encoding.UTF8.GetString(doc.ToUtf8Bytes());
        Assert.Equal("x = " + lexeme + "\n", emitted);

        using var reparsed = TomlDocument.Parse(emitted);
        var back = reparsed.Get<double>("x");
        var asFloat = reparsed.Get<float>("x");
        if (double.IsNaN(value))
        {
            Assert.True(double.IsNaN(back));
            Assert.True(float.IsNaN(asFloat));
        }
        else
        {
            Assert.Equal(value, back);
            Assert.Equal((float)value, asFloat);
        }
        Assert.True(reparsed.TryGet<double>(out var d, "x"));
        if (double.IsNaN(value)) Assert.True(double.IsNaN(d)); else Assert.Equal(value, d);
    }

    [Fact]
    public void NonFiniteFloat_WrongKindContractsStayUnchanged()
    {
        using var doc = TomlDocument.Parse("x = inf\ns = \"inf\"\n");

        // A Float node is still not a string, whatever its lexeme.
        var mismatch = Assert.Throws<TomlTypeMismatchException>(() => doc.Get<string>("x"));
        Assert.Equal(TomlKind.Float, mismatch.Actual);
        Assert.Equal(TomlKind.String, mismatch.Expected);
        Assert.False(doc.TryGet<string>(out _, "x"));

        // A string value still reads as a string, never as a non-finite number,
        // and the mismatch now names Float as the requested kind.
        Assert.Equal("inf", doc.Get<string>("s"));
        var floatMismatch = Assert.Throws<TomlTypeMismatchException>(() => doc.Get<float>("s"));
        Assert.Equal(TomlKind.String, floatMismatch.Actual);
        Assert.Equal(TomlKind.Float, floatMismatch.Expected);
        Assert.False(doc.TryGet<float>(out _, "s"));
        Assert.False(doc.TryGet<double>(out _, "s"));
    }

    [Fact]
    public void NonFiniteFloatLexemes_ReadFromArrayElements()
    {
        using var doc = TomlDocument.Parse("a = [inf, -inf, nan, +inf]\n");

        Assert.Equal(float.PositiveInfinity, doc["a"][0].Get<float>());
        Assert.Equal(float.NegativeInfinity, doc["a"][1].Get<float>());
        Assert.True(float.IsNaN(doc["a"][2].Get<float>()));
        Assert.Equal(float.PositiveInfinity, doc["a"][3].Get<float>());
        Assert.Equal(double.NegativeInfinity, doc["a"][1].Get<double>());
        Assert.True(doc["a"][2].TryGet<float>(out var f));
        Assert.True(float.IsNaN(f));
    }

    [Theory]
    [InlineData("inf", "+Inf")]
    [InlineData("+inf", "+Inf")]
    [InlineData("-inf", "-Inf")]
    [InlineData("nan", "NaN")]
    [InlineData("+nan", "NaN")]
    [InlineData("-nan", "NaN")]
    public void HandwrittenNonFiniteLexemes_ReadAsHalf(string lexeme, string expected)
    {
        using var doc = TomlDocument.Parse($"x = {lexeme}\n");

        if (expected == "NaN")
        {
            Assert.True(Half.IsNaN(doc.Get<Half>("x")));
            Assert.True(Half.IsNaN(doc["x"].Get<Half>()));
            Assert.True(doc.TryGet<Half>(out var h, "x"));
            Assert.True(Half.IsNaN(h));
        }
        else
        {
            var expectedHalf = expected == "+Inf" ? Half.PositiveInfinity : Half.NegativeInfinity;
            Assert.Equal(expectedHalf, doc.Get<Half>("x"));
            Assert.Equal(expectedHalf, doc["x"].Get<Half>());
            Assert.True(doc.TryGet<Half>(out var h, "x"));
            Assert.Equal(expectedHalf, h);
        }
    }

    [Fact]
    public void NonFiniteHalf_WrongKindContractsStayUnchanged()
    {
        using var doc = TomlDocument.Parse("x = inf\ns = \"inf\"\ni = 7\n");

        // A string value still reads as a string, never as a non-finite Half; the
        // mismatch now names Float (the Half channel's canonical kind) instead of
        // the old misleading String default from TypeToKind.
        Assert.Equal("inf", doc.Get<string>("s"));
        var mismatch = Assert.Throws<TomlTypeMismatchException>(() => doc.Get<Half>("s"));
        Assert.Equal(TomlKind.String, mismatch.Actual);
        Assert.Equal(TomlKind.Float, mismatch.Expected);
        Assert.False(doc.TryGet<Half>(out _, "s"));

        // A Float node is still not a string.
        var floatMismatch = Assert.Throws<TomlTypeMismatchException>(() => doc.Get<string>("x"));
        Assert.Equal(TomlKind.Float, floatMismatch.Actual);
        Assert.Equal(TomlKind.String, floatMismatch.Expected);

        // Half keeps its ordinary parsable reads: integer and string tokens parse
        // through BCL semantics, exactly as before the lexeme fix.
        Assert.Equal((Half)7f, doc.Get<Half>("i"));
        using var doc2 = TomlDocument.Parse("n = \"1.5\"\n");
        Assert.Equal((Half)1.5f, doc2.Get<Half>("n"));
    }

    // ------------------------------------------------------------------
    // Underscored float tokens: Get<double> strips digit separators via
    // DecodeFloat, so the float-family channels (float/Half) must accept
    // the same literals — stripping happens only on the rare '_' path;
    // plain tokens keep the raw-text BCL parse, string values never strip.
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("1_000.5")]
    [InlineData("1_0e1_0")]
    [InlineData("3.141_592_653")]
    [InlineData("6.022_140_76e23")]
    [InlineData("-1_000.5")]
    [InlineData("+1_000.5")]
    [InlineData("0.000_1")]
    public void UnderscoredFloatTokens_ReadThroughBothFloatChannels(string literal)
    {
        using var doc = TomlDocument.Parse($"x = {literal}\n");

        double viaDouble = doc.Get<double>("x");
        float viaFloat = doc.Get<float>("x");

        // Same-literal consistency across the two channels is the contract: the
        // float channel accepts exactly what the (normalizing) double channel does.
        Assert.Equal((float)viaDouble, viaFloat);
        Assert.Equal(viaFloat, doc["x"].Get<float>());
        Assert.True(doc.TryGet<float>(out var f, "x"));
        Assert.Equal(viaFloat, f);
        Assert.True(doc.TryGet<double>(out var d, "x"));
        Assert.Equal(viaDouble, d);
    }

    [Fact]
    public void UnderscoredFloatTokens_ReadExactValuesOnBothChannels()
    {
        using var doc = TomlDocument.Parse("x = 1_000.5\ny = -0.5_0\n");

        Assert.Equal(1000.5f, doc.Get<float>("x"));
        Assert.Equal(1000.5, doc.Get<double>("x"));
        Assert.Equal((Half)1000.5f, doc.Get<Half>("x")); // exactly representable in Half
        Assert.Equal(-0.5f, doc.Get<float>("y"));
        Assert.Equal(-0.5, doc.Get<double>("y"));
    }

    [Fact]
    public void UnderscoredFloatTokens_ReadFromArrayElements()
    {
        using var doc = TomlDocument.Parse("a = [1_000.5, -1_000.5, 1_0e1_0]\n");

        Assert.Equal(1000.5f, doc["a"][0].Get<float>());
        Assert.Equal(-1000.5f, doc["a"][1].Get<float>());
        Assert.Equal(1000.5, doc["a"][0].Get<double>());
        Assert.Equal((float)doc["a"][2].Get<double>(), doc["a"][2].Get<float>());
        Assert.True(doc["a"][0].TryGet<Half>(out var h));
        Assert.Equal((Half)1000.5f, h);
    }

    [Fact]
    public void UnderscoredFloatTokens_DoNotHijackNonFiniteLexemes()
    {
        // The lexeme branch is an exact byte comparison; underscored finite tokens
        // must fall through to the stripping path and read as finite numbers. The
        // documented float-channel saturation for out-of-float-range values keeps
        // the BCL raw-text behavior with separators present.
        using var doc = TomlDocument.Parse("x = 1_000.5\nbig = 1_0e38\n");

        Assert.False(float.IsInfinity(doc.Get<float>("x")));
        Assert.Equal(1000.5f, doc.Get<float>("x"));
        Assert.False(Half.IsInfinity(doc.Get<Half>("x")));

        Assert.Equal(1e39, doc.Get<double>("big"));                 // double fits
        Assert.Equal(float.PositiveInfinity, doc.Get<float>("big")); // BCL saturation, as without '_'
        Assert.True(doc.TryGet<float>(out var f, "big"));
        Assert.Equal(float.PositiveInfinity, f);
    }

    [Fact]
    public void UnderscoreStripping_IsScopedToFloatKind_StringValuesKeepBclSemantics()
    {
        using var doc = TomlDocument.Parse("s = \"1_000.5\"\n");

        // String values keep pure BCL parse semantics: no separator stripping.
        Assert.False(doc.TryGet<float>(out _, "s"));
        Assert.False(doc.TryGet<Half>(out _, "s"));
        Assert.Throws<TomlTypeMismatchException>(() => doc.Get<float>("s"));
        Assert.Throws<TomlTypeMismatchException>(() => doc.Get<Half>("s"));
    }
}
