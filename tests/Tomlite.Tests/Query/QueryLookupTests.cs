using System.Text;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Regression tests for the query lookup path: keys are matched by on-demand UTF-8 encoding
/// against the interned key table (ordinal byte comparison), unpaired surrogates never
/// replacement-collide with real U+FFFD keys, and concurrent read access stays safe.
/// </summary>
public class QueryLookupTests
{
    // ------------------------------------------------------------------
    // UTF-8 / Unicode keys
    // ------------------------------------------------------------------

    [Fact]
    public void UnicodeQuotedKeysResolve()
    {
        using var doc = TomlDocument.Parse(
            "[app]\n" +
            "\"café\" = 1\n" +
            "\"日本語\" = 2\n" +
            "\"Ωμέγα\" = 3\n");

        var app = doc["app"];
        Assert.Equal(1L, app["café"].Get<long>());
        Assert.Equal(2L, app["日本語"].Get<long>());
        Assert.Equal(3L, app["Ωμέγα"].Get<long>());
        Assert.True(app.ContainsKey("café"));
        Assert.False(app.ContainsKey("cafe"));
    }

    [Fact]
    public void EmojiAndAstralKeysResolve()
    {
        // Surrogate pair in the source document and in the query segment must encode to the
        // same UTF-8 bytes (the parser interns the decoded rune, not the surrogate halves).
        using var doc = TomlDocument.Parse("\"🚀rocket\" = 1\n");

        Assert.Equal(1L, doc.Root["🚀rocket"].Get<long>());
        Assert.True(doc.Root.ContainsKey("🚀rocket"));
        Assert.False(doc.Root.ContainsKey("🚀rockets"));
    }

    [Theory]
    [InlineData(128, "")]   // 256 UTF-8 bytes
    [InlineData(512, "")]   // 1024 UTF-8 bytes
    [InlineData(512, "x")]  // 1025 UTF-8 bytes
    public void Utf8KeyLengthBoundariesResolveColdAndWarm(int eCount, string suffix)
    {
        // The two-byte scalars make the encoded length differ from the UTF-16 length:
        // 128/512/513 chars encode to exactly 256/1024/1025 bytes.
        string key = new string('é', eCount) + suffix;
        using var doc = TomlDocument.Parse($"\"{key}\" = 7\nplain = 1\n");
        var root = doc.Root;

        Assert.Equal(7L, root[key].Get<long>());   // cold
        Assert.Equal(1L, root["plain"].Get<long>());

        for (int i = 0; i < WarmupRepetitions; i++)
        {
            Assert.Equal(7L, root[key].Get<long>());
        }

        Assert.Equal(7L, root[key].Get<long>());   // warm
        Assert.True(root.ContainsKey(key));
    }

    [Fact]
    public void EscapedUnicodeKeyInDocumentMatchesDecodedQuery()
    {
        // "caf\u00E9" in the document decodes to "café"; the query segment is the decoded form.
        using var doc = TomlDocument.Parse("\"caf\\u00E9\" = 7\n\"tab\\tkey\" = 8\n");

        Assert.Equal(7L, doc.Root["café"].Get<long>());
        Assert.Equal(8L, doc.Root["tab\tkey"].Get<long>());
    }

    [Fact]
    public void KeysEnumerationReturnsDecodedUnicodeNames()
    {
        using var doc = TomlDocument.Parse("[t]\n\"café\" = 1\nplain = 2\n");

        Assert.Equal(new[] { "café", "plain" }, TestUtil.KeysOf(doc["t"]));
    }

    [Fact]
    public void MissingUnicodeKeyReturnsDefaultOrFalse()
    {
        using var doc = TomlDocument.Parse("[t]\n\"café\" = 1\n");

        var t = doc["t"];
        Assert.Equal(9L, t.GetOrDefault(9, "cafe"));
        Assert.False(t.ContainsKey("naïve"));
    }

    // ------------------------------------------------------------------
    // Unpaired surrogates vs real U+FFFD keys
    // ------------------------------------------------------------------

    [Fact]
    public void LoneSurrogateQueryDoesNotMatchRealUPlusFFFDKey()
    {
        // The document side can legitimately contain U+FFFD (via the \uFFFD escape; the parser
        // rejects surrogate escapes, so U+FFFD can never *be* a lone surrogate). The query side
        // must not replacement-encode a lone surrogate into U+FFFD and falsely match it.
        using var doc = TomlDocument.Parse("\"\\uFFFD\" = 1\n");

        string loneHigh = "\uD800";
        string loneLow = "\uDC00";
        string realReplacement = "\uFFFD";

        Assert.Equal(1L, doc.Root[realReplacement].Get<long>()); // real U+FFFD key resolves
        Assert.False(doc.Root.ContainsKey(loneHigh));         // no replacement-collision match
        Assert.False(doc.Root.ContainsKey(loneLow));
        Assert.Equal(7L, doc.Root.GetOrDefault(7, loneHigh));   // missing -> default, not throw
        Assert.Equal(9L, doc.Root.GetOrDefault(9, loneLow));
        Assert.False(doc[loneHigh].Exists);
        Assert.False(doc[loneLow].Exists);
    }

    [Fact]
    public void LoneSurrogateInsidePathSegmentDoesNotMatch()
    {
        using var doc = TomlDocument.Parse("[\"\\uFFFD\"]\nx = 1\n");

        var section = doc["\uFFFD"];
        Assert.Equal(1L, section["x"].Get<long>());
        Assert.False(section.ContainsKey("\uD800x"));  // surrogate + tail, still no match
        Assert.Equal(5L, section.GetOrDefault(5, "\uD800x"));  // missing -> default, not throw
        Assert.False(doc["\uD800x"].Exists);
    }

    [Fact]
    public void LongSurrogateQueryDoesNotMatchReplacementCharacterKey()
    {
        string prefix = new string('é', 512);
        string real = prefix + "\uFFFD";
        string invalid = prefix + "\uD800";
        var source = new StringBuilder($"\"{real}\" = 1\n");
        for (int i = 0; i < 40; i++) source.Append('k').Append(i).Append(" = 2\n");
        using var doc = TomlDocument.Parse(source.ToString());

        Assert.False(doc.ContainsKey(invalid));
        for (int i = 0; i < WarmupRepetitions; i++) Assert.Equal(1L, doc.Get<long>(real));
        Assert.Equal(1L, doc.Get<long>(new string(real)));
        Assert.False(doc.ContainsKey(invalid));
        Assert.False(doc[invalid].Exists);
    }

    // ------------------------------------------------------------------
    // Legacy null/binding contracts (no single-segment overload exists)
    // ------------------------------------------------------------------

    [Fact]
    public void LegacyNullArgumentContracts()
    {
        using var doc = TomlDocument.Parse("v = 1\n[t]\nn = 2\n");

        Assert.Equal(2L, doc["t"]["n"].Get<long>());
        Assert.Equal(1L, doc["v"].Get<long>());

        // Safe navigation returns Missing cursors; the strict Get throws with the path.
        Assert.False(doc["nope"].Exists);
        var keyEx = Assert.Throws<TomlKeyNotFoundException>(() => doc["nope"].Get<long>());
        Assert.Equal("nope", keyEx.Path);

        // Null key segments are rejected by both root and chained indexers.
        Assert.Throws<ArgumentNullException>(() => doc[null!]);
        Assert.Throws<ArgumentNullException>(() => doc["t"][null!]);
    }

    [Fact]
    public void LongKeyBeyondStackBufferResolves()
    {
        string longKey = new string('k', 500);
        using var doc = TomlDocument.Parse($"\"{longKey}\" = 5\n");

        Assert.Equal(5L, doc.Root[longKey].Get<long>());
    }

    [Fact]
    public void LongUnicodeKeyBeyondStackBufferResolves()
    {
        string longKey = new string('é', 300);
        using var doc = TomlDocument.Parse($"\"{longKey}\" = 6\n");

        Assert.Equal(6L, doc.Root[longKey].Get<long>());
    }

    // ------------------------------------------------------------------
    // Query before / after edit
    // ------------------------------------------------------------------

    [Fact]
    public void LookupWorksAcrossEditCommit()
    {
        using var doc = TomlDocument.Parse("[t]\n\"café\" = 1\n");

        Assert.Equal(1L, doc["t"]["café"].Get<long>());

        doc.EnsureTable("u"); doc["u"]["néu"] = 2;

        doc.Edit(tx => tx.Upsert(new[] { "t", "café" }, 11));

        // A new parse result with a fresh key table; lookups must match against it.
        Assert.Equal(2L, doc["u"]["néu"].Get<long>());
        Assert.Equal(11L, doc["t"]["café"].Get<long>());
        Assert.False(doc.Root.ContainsKey("nope"));
    }

    // ------------------------------------------------------------------
    // Concurrency
    // ------------------------------------------------------------------

    [Fact]
    public async Task ConcurrentIndependentParsesAreConsistent()
    {
        string sample = "[app]\nname = \"n\"\n\"café\" = 1\nworkers = 8\n";

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            using var doc = TomlDocument.Parse(sample);
            return (
                doc["app"].GetOrDefault(0, "workers"),
                doc["app"]["café"].Get<long>());
        })));

        Assert.All(results, r =>
        {
            Assert.Equal(8, r.Item1);
            Assert.Equal(1L, r.Item2);
        });
    }

    [Fact]
    public void SharedImmutableDocumentConcurrentReads()
    {
        using var doc = TomlDocument.Parse(
            "[t]\n\"café\" = 1\n\"日本語\" = 2\nplain = 3\nu = 4\n");

        // The document is never edited: concurrent read-only access is safe by contract.
        Parallel.For(0, 8, i =>
        {
            var t = doc["t"];
            Assert.Equal(1L, t["café"].Get<long>());
            Assert.Equal(2L, t["日本語"].Get<long>());
            Assert.Equal(3L, t["plain"].Get<long>());
            Assert.Equal(4L, t["u"].Get<long>());
            Assert.Equal(new[] { "café", "日本語", "plain", "u" }, TestUtil.KeysOf(t));
        });
    }

    // ------------------------------------------------------------------
    // The same lookups must behave identically before and after cache warmup.
    // ------------------------------------------------------------------

    private const int WarmupRepetitions = 64;

    [Fact]
    public void HotRepeatedQueriesBehaveLikeColdQueries()
    {
        using var doc = TomlDocument.Parse(
            "[t]\n\"café\" = 1\n\"日本語\" = 2\nplain = 3\n\"\\uFFFD\" = 4\n");

        // Cold pass: record the pre-threshold answers.
        var cold = doc["t"];
        Assert.Equal(1L, cold["café"].Get<long>());
        Assert.Equal(2L, cold["日本語"].Get<long>());
        Assert.Equal(3L, cold["plain"].Get<long>());
        Assert.Equal(4L, cold["\uFFFD"].Get<long>());
        Assert.False(cold.ContainsKey("missing"));
        Assert.False(cold.ContainsKey("\uD800"));  // lone surrogate: never matches U+FFFD

        // Drive past the internal threshold so the eager dictionary is published.
        for (int i = 0; i < WarmupRepetitions; i++)
        {
            Assert.Equal(1L, cold["café"].Get<long>());
            Assert.Equal(4L, cold["\uFFFD"].Get<long>());
        }

        // Hot pass: identical semantics through the published string dictionary.
        Assert.Equal(1L, cold["café"].Get<long>());
        Assert.Equal(2L, cold["日本語"].Get<long>());
        Assert.Equal(3L, cold["plain"].Get<long>());
        Assert.Equal(4L, cold["\uFFFD"].Get<long>());
        Assert.False(cold.ContainsKey("missing"));
        Assert.False(cold.ContainsKey("\uD800"));  // surrogate: still no replacement collision
        Assert.False(cold.ContainsKey("caf\uFFFD")); // distinct from "café"
    }

    [Fact]
    public void HotMissingKeysStillTakeDefaultPath()
    {
        using var doc = TomlDocument.Parse("[t]\nplain = 1\n");
        var t = doc["t"];

        for (int i = 0; i < WarmupRepetitions; i++)
        {
            Assert.Equal(-1L, t.GetOrDefault(-1, "missing"));
            Assert.False(t.ContainsKey("gone"));
        }

        // Missing keys still return defaults after warmup; a strict read still throws.
        Assert.Equal(-1L, t.GetOrDefault(-1, "missing"));
        Assert.Equal(1L, t["plain"].Get<long>());
        Assert.Throws<TomlKeyNotFoundException>(() => t["missing"].Get<long>());
    }

    [Fact]
    public void EditCommitInvalidatesPublishedLookup()
    {
        var text = new StringBuilder("discard = 0\ntarget = 11\nneighbor = 22\n");
        for (int i = 0; i < 40; i++) text.Append('k').Append(i).Append(" = 3\n");
        text.Append("[nested]\ntarget = 33\n");
        using var doc = TomlDocument.Parse(text.ToString());
        var target = doc["target"];
        var nestedTarget = doc["nested"]["target"];

        for (int i = 0; i < WarmupRepetitions; i++)
        {
            Assert.Equal(11L, target.Get<long>());
            Assert.Equal(33L, nestedTarget.Get<long>());
        }
        int previousId = doc.Keys.TryGetId("target"u8);
        Assert.False(doc.ContainsKey("arrived"));

        // Removing the first key renumbers names: the old target id now names neighbor.
        doc.Edit(tx =>
        {
            tx.Remove(["discard"]);
            tx.Upsert(["arrived"], 44);
        });
        Assert.Equal(previousId, doc.Keys.TryGetId("neighbor"u8));
        Assert.NotEqual(previousId, doc.Keys.TryGetId("target"u8));

        for (int i = 0; i < WarmupRepetitions; i++)
        {
            Assert.Equal(11L, target.Get<long>());
            Assert.Equal(33L, nestedTarget.Get<long>());
            Assert.Equal(22L, doc.Get<long>("neighbor"));
            Assert.Equal(44L, doc.Get<long>("arrived"));
            Assert.False(doc.ContainsKey("discard"));
        }
    }

    [Fact]
    public void ConcurrentReadersCrossThresholdTogether()
    {
        using var doc = TomlDocument.Parse(
            "[t]\n\"café\" = 1\n\"日本語\" = 2\nplain = 3\n");

        // Readers race through the threshold: some see the cold path, some the published
        // dictionary; every answer must be identical regardless of which path served it.
        Parallel.For(0, 8, i =>
        {
            var t = doc["t"];
            for (int j = 0; j < WarmupRepetitions; j++)
            {
                Assert.Equal(1L, t["café"].Get<long>());
                Assert.Equal(2L, t["日本語"].Get<long>());
                Assert.Equal(3L, t["plain"].Get<long>());
                Assert.False(t.ContainsKey("\uD800"));
                Assert.Equal(7L, t.GetOrDefault(7, "missing"));
            }
        });
    }

    [Fact]
    public void InvalidSegmentsBehaveIdenticallyAcrossThreshold()
    {
        using var doc = TomlDocument.Parse("\"\\uFFFD\" = 1\n\"café\" = 2\n");
        var root = doc.Root;

        string loneHigh = "\uD800";
        string loneLow = "\uDC00";
        string surrogateWithTail = "\uD800x";

        // Cold expectations.
        Assert.False(root.ContainsKey(loneHigh));
        Assert.False(root.ContainsKey(loneLow));
        Assert.False(root.ContainsKey(surrogateWithTail));
        Assert.Equal(5L, root.GetOrDefault(5L, loneHigh));

        // Warm past the threshold.
        for (int i = 0; i < WarmupRepetitions; i++)
        {
            Assert.Equal(1L, root["\uFFFD"].Get<long>());
            Assert.Equal(2L, root["café"].Get<long>());
        }

        // Hot expectations must match the cold ones exactly.
        Assert.False(root.ContainsKey(loneHigh));
        Assert.False(root.ContainsKey(loneLow));
        Assert.False(root.ContainsKey(surrogateWithTail));
        Assert.Equal(5L, root.GetOrDefault(5L, loneHigh));
        Assert.False(root[loneLow].Exists);
    }

    // ------------------------------------------------------------------
    // The COMPLETE name dictionary (small key tables, <= 32 keys): published on
    // one baseline, then the baseline is replaced — the old dictionary must
    // never answer a query against the new parse result.
    // ------------------------------------------------------------------

    [Fact]
    public void FullLookupMapInvalidatedByEditCommitRenumbering()
    {
        // 10 keys: the key table stays within the small-table bound, so warmup
        // publishes the complete dictionary, not the 128-slot small cache.
        var text = new StringBuilder();
        for (int i = 0; i < 10; i++) text.Append("k").Append(i).Append(" = ").Append(i).Append('\n');
        using var doc = TomlDocument.Parse(text.ToString());
        var root = doc.Root;

        // Publish the full map on the original baseline (>= 16 successful cold matches).
        for (int i = 0; i < 20; i++)
        {
            Assert.True(root.ContainsKey("k3"));
            Assert.Equal(3L, root["k3"].Get<long>());
            Assert.Equal(7L, root["k7"].Get<long>());
        }
        // One atomic commit: delete the first key (renumbering every NameId), add a
        // new key and change an existing value. The commit replaces the whole parse
        // result, so the published dictionary must become unreachable with it.
        doc.Edit(tx =>
        {
            tx.Remove(["k0"]);
            tx.UpsertAutoCreate(["fresh"], TomlValue.From(99));
            tx.Upsert(["k5"], 55);
        });
        Assert.Equal(2, doc.Version);

        // The deleted key is gone from the authoritative key table. (The value loop
        // below is the leak detector: a surviving pre-commit dictionary would answer
        // with renumbered ids, resolving every query to the wrong node.)
        Assert.Equal(-1, doc.Keys.TryGetId("k0"u8));

        // Re-warm past the threshold so the new baseline publishes its own full
        // map, then verify every answer through it.
        for (int i = 0; i < 20; i++)
        {
            Assert.False(root.ContainsKey("k0"));
            Assert.False(root["k0"].Exists);
            Assert.Equal(99L, root["fresh"].Get<long>());
            Assert.Equal(55L, root["k5"].Get<long>());
            Assert.Equal(1L, root["k1"].Get<long>());
            Assert.Equal(2L, root["k2"].Get<long>());
            Assert.Equal(3L, root["k3"].Get<long>());
            Assert.Equal(4L, root["k4"].Get<long>());
            Assert.Equal(6L, root["k6"].Get<long>());
            Assert.Equal(7L, root["k7"].Get<long>());
            Assert.Equal(8L, root["k8"].Get<long>());
            Assert.Equal(9L, root["k9"].Get<long>());
        }
        Assert.Throws<TomlKeyNotFoundException>(() => root["k0"].Get<long>());

        // Delete a key, then re-add the SAME name with a new value: two more
        // baseline replacements that a published map must never outlive.
        doc.Edit(tx => tx.Remove(["k9"]));
        Assert.Equal(3, doc.Version);
        Assert.False(root.ContainsKey("k9"));

        doc.Edit(tx => tx.Upsert(["k9"], 123));
        Assert.Equal(4, doc.Version);

        for (int i = 0; i < 20; i++)
        {
            Assert.Equal(123L, root["k9"].Get<long>());
            Assert.False(root.ContainsKey("k0"));
            Assert.Equal(99L, root["fresh"].Get<long>());
            Assert.Equal(55L, root["k5"].Get<long>());
            Assert.Equal(1L, root["k1"].Get<long>());
        }
    }

    [Fact]
    public void PendingFlushReplacesBaselineAndLookupStaysCorrect()
    {
        // 3 keys total: warmup publishes the complete dictionary on the parsed baseline.
        using var doc = TomlDocument.Parse("title = \"t\"\n\n[[servers]]\nhost = \"h0\"\n");
        var root = doc.Root;

        for (int i = 0; i < 20; i++)
        {
            Assert.Equal("t", root["title"].Get<string>());
            Assert.Equal("h0", doc["servers"][0]["host"].Get<string>());
        }

        // A staged AppendTable element: the first read flushes it, committing a whole
        // new parse result (fresh key table). Old and new keys must resolve correctly
        // through the replaced baseline; a partial swap (new nodes over a stale key
        // table) fails the "k" lookup below.
        var first = doc["servers"].AppendTable();
        first["k"] = "v";
        Assert.Equal("v", doc["servers"][^1]["k"].Get<string>());
        Assert.Equal(2, doc.Version);

        // Old keys through the replaced baseline, and a re-warm so the new baseline
        // publishes its own full map before the next flush replaces it again.
        for (int i = 0; i < 20; i++)
        {
            Assert.Equal("t", root["title"].Get<string>());
            Assert.Equal("h0", doc["servers"][0]["host"].Get<string>());
            Assert.Equal("v", doc["servers"][1]["k"].Get<string>());
        }

        var second = doc["servers"].AppendTable();
        second["k"] = "v2";
        Assert.Equal("v2", doc["servers"][^1]["k"].Get<string>());
        Assert.Equal(3, doc.Version);

        for (int i = 0; i < 20; i++)
        {
            Assert.Equal("t", root["title"].Get<string>());
            Assert.Equal("h0", doc["servers"][0]["host"].Get<string>());
            Assert.Equal("v", doc["servers"][1]["k"].Get<string>());
            Assert.Equal("v2", doc["servers"][^1]["k"].Get<string>());
            Assert.Equal(3, doc["servers"].Count);
        }
    }
}
