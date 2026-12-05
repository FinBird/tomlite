using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Write-value carriage and transaction identity/semantics regressions.
/// <para>
/// Part 1: a write-side <see cref="TomlNode"/> carries its own value. No thread-static slot
/// exists any more, so creating one value cannot clobber another, navigation cursors cannot
/// silently write a leftover value, and a value created on one thread can be consumed on
/// another.
/// </para>
/// <para>
/// Part 2: transaction targets are identified structurally (baseline node id, absolute span,
/// or segment-wise logical path). Keys that contain control characters (<c>\u0001</c>,
/// <c>\u0002</c>) cannot collide with each other, with multi-segment paths, or with the
/// synthetic node/span patch identities.
/// </para>
/// <para>
/// Part 3: staged new-key semantics. A key inserted earlier in the same transaction can be
/// rewritten by a later Upsert (last write wins, one line), a repeated Add throws, and a
/// Remove cancels the buffered line. Existing keys are last-operation-wins (Set after Remove
/// replaces, Remove after Set deletes).
/// </para>
/// </summary>
public class EditIdentityAndStagedWriteTests
{
    // ------------------------------------------------------------------
    // 1. Value attached to the write cursor (no ambient slot)
    // ------------------------------------------------------------------

    [Fact]
    public void WriteCursors_CarryIndependentValues()
    {
        using var doc = TomlDocument.Parse("a = 0\nb = 0\n");

        // The second implicit conversion must not clobber the first cursor's value.
        TomlNode first = 5;
        TomlNode second = 7;

        doc["a"] = first;
        doc["b"] = second;

        Assert.Equal(5L, doc["a"].Get<long>());
        Assert.Equal(7L, doc["b"].Get<long>());
    }

    [Fact]
    public void NavigationCursor_IsNotAWriteValue()
    {
        using var doc = TomlDocument.Parse("a = 1\nb = 2\n");

        // An unconsumed write cursor exists; it must not be picked up by an unrelated
        // assignment that only passes a navigation cursor.
        _ = (TomlNode)99;

        Assert.Throws<InvalidOperationException>(() => doc["b"] = doc["a"]);
        Assert.Equal("a = 1\nb = 2\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void WriteCursor_ValueIsSingleUse()
    {
        using var doc = TomlDocument.Parse("a = 0\nb = 0\n");

        TomlNode value = 5;
        doc["a"] = value;

        Assert.Throws<InvalidOperationException>(() => doc["b"] = value);
        Assert.Equal(5L, doc["a"].Get<long>());
        Assert.Equal(0L, doc["b"].Get<long>());
    }

    [Fact]
    public async Task WriteCursor_ValueCanBeConsumedOnAnotherThread()
    {
        using var doc = TomlDocument.Parse("a = 0\n");

        TomlNode value = 42;
        await Task.Run(() => doc["a"] = value);

        Assert.Equal(42L, doc["a"].Get<long>());
    }
    [Fact]
    public void FailedWrite_LeavesNoAmbientValueBehind()
    {
        using var doc = TomlDocument.Parse("a = 1\n");

        // The value is consumed (and discarded) by the failed Set; it must not resurface.
        Assert.Throws<TomlKeyNotFoundException>(
            () => doc.Edit(tx => tx.Set(new[] { "missing" }, 5L)));

        Assert.Throws<InvalidOperationException>(() => doc["a"] = doc["a"]);
        Assert.Equal(1L, doc["a"].Get<long>());
    }

    [Fact]
    public void PendingElement_EachStagedWriteUsesItsOwnValue()
    {
        using var doc = TomlDocument.Create();

        var element = doc["servers"].AppendTable();
        TomlNode name = "edge-1";
        TomlNode port = 8001;

        element["name"] = name;
        element["port"] = port;

        var output = doc.ToTomlString();
        Assert.Contains("name = \"edge-1\"", output);
        Assert.Contains("port = 8001", output);
    }

    // ------------------------------------------------------------------
    // 2. Collision-free patch target identity
    // ------------------------------------------------------------------

    [Fact]
    public void ControlCharacterKey_DoesNotCollideWithMultiSegmentPath()
    {
        // "\u0001"-joined normalization would map ["a\u0001b"] and ["a","b"] to the same
        // string; both writes must reach their own node.
        using var doc = TomlDocument.Parse("\"a\\u0001b\" = 1\n[a]\nb = 2\n");

        doc.Edit(tx =>
        {
            tx.Set(new[] { "a\u0001b" }, 10L);
            tx.Set(new[] { "a", "b" }, 20L);
        });

        Assert.Equal(10L, doc["a\u0001b"].Get<long>());
        Assert.Equal(20L, doc["a"]["b"].Get<long>());
    }

    [Fact]
    public void UserKeyShapedLikeNodePatch_DoesNotCollideWithRemoveNode()
    {
        // The old synthetic key "\u0002node:<id>" could be produced by a user key of the
        // same text. Node-id identity keeps the two operations independent.
        int xId;
        using (var probe = TomlDocument.Parse("x = 1\n"))
        {
            xId = TomlNode.ResolveNodeBySteps(probe, new[] { "x" });
        }
        Assert.True(xId >= 0);

        string keyName = "\u0002node:" + xId;
        string text = "x = 1\n" + TomlValueEncoder.EncodeKeySegment(keyName) + " = 2\n";
        using var doc = TomlDocument.Parse(text);
        Assert.Equal(xId, TomlNode.ResolveNodeBySteps(doc, new[] { "x" }));

        doc.Edit(tx =>
        {
            tx.Set(new[] { keyName }, 20L);
            tx.RemoveNode(xId);
        });

        Assert.False(doc.ContainsKey("x"));
        Assert.Equal(20L, doc[keyName].Get<long>());
    }

    [Fact]
    public void UserKeyShapedLikeSpanPatch_DoesNotCollideWithReplaceValueSpan()
    {
        // The old synthetic key "\u0002span:<start>:<length>" could be produced by a user
        // key of the same text. Structured span identity keeps the two operations apart.
        // "x = 1" starts at offset 0, so its value token is [4, +1) no matter what follows.
        const int start = 4;
        const int length = 1;
        string keyName = $"\u0002span:{start}:{length}";
        string text = "x = 1\n" + TomlValueEncoder.EncodeKeySegment(keyName) + " = 0\n";

        using var doc = TomlDocument.Parse(text);
        var xNode = doc.GetNode(TomlNode.ResolveNodeBySteps(doc, new[] { "x" }));
        Assert.Equal(start, xNode.ValueStart);
        Assert.Equal(length, xNode.ValueLength);

        doc.Edit(tx =>
        {
            tx.Set(new[] { keyName }, 9L);
            tx.ReplaceValueSpan(start, length, TomlValue.From(5L));
        });

        Assert.Equal(9L, doc[keyName].Get<long>());
        Assert.Equal(5L, doc["x"].Get<long>());
    }

    [Fact]
    public void PendingSectionPaths_DoNotCollideOnControlCharacterSegments()
    {
        // Old normalized keys ("\u0001"-joined) made the second EnsureSection a silent
        // no-op; both sections must exist after the commit.
        using var doc = TomlDocument.Create();

        doc.Edit(tx =>
        {
            tx.EnsureSection(new[] { "a", "b" });
            tx.EnsureSection(new[] { "a\u0001b" });
        });

        Assert.True(doc.ContainsKey("a", "b"));
        Assert.True(doc.ContainsKey("a\u0001b"));
    }

    // ------------------------------------------------------------------
    // 3. Staged new-key semantics (documented behavior)
    // ------------------------------------------------------------------

    [Fact]
    public void RepeatedUpsert_OnNewKey_LastWriteWinsWithOneLine()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");

        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "t", "z" }, 1L);
            tx.Upsert(new[] { "t", "z" }, 2L);
            tx.Upsert(new[] { "t", "z" }, 3L);
        });

        Assert.Equal("[t]\nx = 1\nz = 3\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(3L, doc["t"]["z"].Get<long>());
    }

    [Fact]
    public void RepeatedUpsert_OnNewKey_LastValueTypeWins()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");

        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "t", "z" }, 1L);
            tx.Upsert(new[] { "t", "z" }, "text");
        });

        Assert.Equal("[t]\nx = 1\nz = \"text\"\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void RepeatedAdd_OnNewKey_ThrowsAndRollsBack()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");
        byte[] before = doc.ToUtf8Bytes();

        Assert.Throws<TomlException>(() => doc.Edit(tx =>
        {
            tx.Add(new[] { "t", "z" }, 1L);
            tx.Add(new[] { "t", "z" }, 2L);
        }));

        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    [Fact]
    public void AddThenRemove_OnNewKey_CancelsTheLine()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");
        int version = doc.Version;

        doc.Edit(tx =>
        {
            tx.Add(new[] { "t", "z" }, 1L);
            tx.Remove(new[] { "t", "z" });
        });

        Assert.Equal("[t]\nx = 1\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(version, doc.Version); // the transaction ended up empty: no commit
    }

    [Fact]
    public void UpsertThenRemove_OnNewKey_CancelsTheLine()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");

        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "t", "z" }, 1L);
            tx.Remove(new[] { "t", "z" });
        });

        Assert.Equal("[t]\nx = 1\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void UpsertThenAdd_OnNewKey_AddSeesTheStagedKey()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");

        Assert.Throws<TomlException>(() => doc.Edit(tx =>
        {
            tx.Upsert(new[] { "t", "z" }, 1L);
            tx.Add(new[] { "t", "z" }, 2L);
        }));

        Assert.Equal("[t]\nx = 1\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void AddThenUpsert_OnNewKey_LastWriteWins()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");

        doc.Edit(tx =>
        {
            tx.Add(new[] { "t", "z" }, 1L);
            tx.Upsert(new[] { "t", "z" }, 2L);
        });

        Assert.Equal("[t]\nx = 1\nz = 2\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void SetAfterUpsertOnNewKey_StillRequiresBaselineExistence()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");

        // Set is baseline-only by contract; Upsert is the set-or-insert operation.
        Assert.Throws<TomlKeyNotFoundException>(() => doc.Edit(tx =>
        {
            tx.Upsert(new[] { "t", "z" }, 1L);
            tx.Set(new[] { "t", "z" }, 2L);
        }));
    }

    [Fact]
    public void RemoveThenAddOnExistingKey_AddStillSeesTheBaselineKey()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");

        // Add validates against the baseline plus staged inserts, not against staged
        // removals; a same-transaction remove does not make the key "new".
        Assert.Throws<TomlException>(() => doc.Edit(tx =>
        {
            tx.Remove(new[] { "t", "x" });
            tx.Add(new[] { "t", "x" }, 2L);
        }));

        Assert.Equal("[t]\nx = 1\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void ExistingKey_LastOperationWins()
    {
        using var doc = TomlDocument.Parse("a = 1\nb = 2\n");

        doc.Edit(tx =>
        {
            tx.Remove(new[] { "a" });
            tx.Set(new[] { "a" }, 9L);   // last op for "a": replace
            tx.Set(new[] { "b" }, 8L);
            tx.Remove(new[] { "b" });    // last op for "b": delete
        });

        Assert.Equal("a = 9\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void RepeatedRemoveOfExistingKey_IsIdempotent()
    {
        using var doc = TomlDocument.Parse("a = 1\nb = 2\n");

        doc.Edit(tx =>
        {
            tx.Remove(new[] { "a" });
            tx.Remove(new[] { "a" });
        });

        Assert.Equal("b = 2\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void RepeatedUpsert_OnNewKeyInsidePendingSection_LastWriteWins()
    {
        using var doc = TomlDocument.Create();

        doc.Edit(tx =>
        {
            tx.EnsureSection(new[] { "logging" });
            tx.Upsert(new[] { "logging", "level" }, "debug");
            tx.Upsert(new[] { "logging", "level" }, "trace");
        });

        Assert.Equal("[logging]\nlevel = \"trace\"\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void AddThenRemove_OnNewKeyInsidePendingSection_KeepsTheHeader()
    {
        using var doc = TomlDocument.Create();

        doc.Edit(tx =>
        {
            tx.EnsureSection(new[] { "logging" });
            tx.Add(new[] { "logging", "level" }, "debug");
            tx.Remove(new[] { "logging", "level" });
        });

        Assert.Equal("[logging]\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.True(doc.ContainsKey("logging"));
    }

    [Fact]
    public void RemoveThenUpsert_OnStagedKey_StagesTheKeyAgain()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");

        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "t", "z" }, 1L);
            tx.Remove(new[] { "t", "z" });
            tx.Upsert(new[] { "t", "z" }, 2L);
        });

        Assert.Equal("[t]\nx = 1\nz = 2\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void RootKeyStagedWithASection_StaysBeforeTheFirstHeader()
    {
        // Both lines land at the document end in an empty document; TOML requires the root
        // key before the header, whatever the staging order inside the transaction.
        using var doc = TomlDocument.Create();

        doc.Edit(tx =>
        {
            tx.EnsureSection(new[] { "logging" });
            tx.Upsert(new[] { "title" }, "demo");
        });

        Assert.Equal("title = \"demo\"\n\n[logging]\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal("demo", doc["title"].Get<string>());
    }

    [Fact]
    public void RootAutoCreatedKeyAndSection_StayBeforeTheFirstHeader()
    {
        using var doc = TomlDocument.Create();

        doc.Edit(tx =>
        {
            tx.EnsureSection(new[] { "logging" });
            tx.UpsertAutoCreate(new[] { "a", "b" }, TomlValue.From(1L)); // dotted root key
        });

        string text = TestUtil.Str(doc.ToUtf8Bytes());
        Assert.Equal("a.b = 1\n\n[logging]\n", text);
        Assert.Equal(1L, doc["a"]["b"].Get<long>());
    }

    [Fact]
    public void AutoCreatedKey_UsesTheSameStagedIdentityAsOtherWrites()
    {
        using var doc = TomlDocument.Create();

        doc.Edit(tx =>
        {
            tx.UpsertAutoCreate(new[] { "a", "b" }, TomlValue.From(1L));
            tx.UpsertAutoCreate(new[] { "a", "b" }, TomlValue.From(2L));
            tx.Upsert(new[] { "a", "b" }, 3L);
        });

        Assert.Equal("a.b = 3\n", TestUtil.Str(doc.ToUtf8Bytes()));

        doc.Edit(tx =>
        {
            tx.UpsertAutoCreate(new[] { "c", "d" }, TomlValue.From(4L));
            tx.Remove(new[] { "c", "d" });
        });

        Assert.Equal("a.b = 3\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void RootKeyStagedAfterHeaderInsertion_LandsBeforeTheHeader()
    {
        using var doc = TomlDocument.Create();

        doc.Edit(tx =>
        {
            tx.EnsureSection(new[] { "z" });
            tx.Upsert(new[] { "k" }, 1L);
            tx.Upsert(new[] { "k2" }, 2L);
        });

        Assert.Equal("k = 1\nk2 = 2\n\n[z]\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }
}
