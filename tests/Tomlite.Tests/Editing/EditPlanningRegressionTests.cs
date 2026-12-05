using System.Text;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Regression tests for edit-PLANNING internals: the insertion-buffer renderer
/// (<see cref="TomlInsertBuffer.TryBuildPatch"/>), transaction-scoped insertion planning
/// caches, deep-path anchor planning (<c>UpsertAutoCreate</c>), pending-section prefix
/// probing, root-lane/header ordering and array-of-tables isolation.
/// <para>
/// These tests pin the low-intrusion performance refactor: exact-length single-buffer
/// rendering, cached per-parent insertion points and dotted-key prefixes, and one-pass
/// deep-path anchoring — without changing staged-insert semantics (immediate commit at
/// Edit return, last-write-wins, dotted-key lines, AoT last-element addressing).
/// </para>
/// </summary>
public class EditPlanningRegressionTests
{
    // ------------------------------------------------------------------
    // 1. TomlInsertBuffer renderer (direct, byte-exact)
    // ------------------------------------------------------------------

    private static TomlInsertBuffer NewBuffer(string source, int at, byte[]? newline = null)
        => new(TestUtil.Utf8(source), at, newline ?? TomlPatchBuilder.LfNewline);

    private static string Render(TomlInsertBuffer buffer)
    {
        Assert.True(buffer.TryBuildPatch(out var patch));
        Assert.Equal(0, patch.Length); // an insert patch, never a replacement
        return TestUtil.Str(patch.NewBytes);
    }

    [Fact]
    public void Buffer_SourceWithoutTrailingTerminator_GetsOne()
    {
        // "a = 1" does not end in a terminator: one is inserted before the new content
        // (the previous line must not swallow the inserted key).
        var buffer = NewBuffer("a = 1", 5);
        buffer.AppendLine(TomlPatchBuilder.EncodeKeyValueLine(new[] { "b" }, TomlValue.From(2)), blankLineBefore: false);
        Assert.Equal("\nb = 2\n", Render(buffer));
    }

    [Fact]
    public void Buffer_AtLineStart_AddsNoLeadingTerminator()
    {
        var buffer = NewBuffer("a = 1\n", 6);
        buffer.AppendLine(TomlPatchBuilder.EncodeKeyValueLine(new[] { "b" }, TomlValue.From(2)), blankLineBefore: false);
        Assert.Equal("b = 2\n", Render(buffer));
    }

    [Fact]
    public void Buffer_BlankLineBefore_WhenLastLineNotBlank()
    {
        var buffer = NewBuffer("a = 1\n", 6);
        buffer.AppendLine(TomlPatchBuilder.EncodeKeyValueLine(new[] { "b" }, TomlValue.From(2)), blankLineBefore: true);
        Assert.Equal("\nb = 2\n", Render(buffer));
    }

    [Fact]
    public void Buffer_NoBlankLine_WhenLastLineIsEmpty()
    {
        var buffer = NewBuffer("a = 1\n\n", 7);
        buffer.AppendLine(TomlPatchBuilder.EncodeKeyValueLine(new[] { "b" }, TomlValue.From(2)), blankLineBefore: true);
        Assert.Equal("b = 2\n", Render(buffer));
    }

    [Fact]
    public void Buffer_BlankLineBefore_AppliesOnlyWhereStateRequires()
    {
        // First line: separator (last line "1" is not blank). Second line: separator too
        // (the previous rendered line is never "blank"). Third line: none requested.
        var buffer = NewBuffer("a = 1\n", 6);
        buffer.AppendLine(Encoding.UTF8.GetBytes("l1"), blankLineBefore: true);
        buffer.AppendLine(Encoding.UTF8.GetBytes("l2"), blankLineBefore: true);
        buffer.AppendLine(Encoding.UTF8.GetBytes("l3"), blankLineBefore: false);
        Assert.Equal("\nl1\n\nl2\nl3\n", Render(buffer));
    }

    [Fact]
    public void Buffer_DeactivatedLines_AreSkippedAndStateIgnoresThem()
    {
        var buffer = NewBuffer("a = 1\n", 6);
        int l1 = buffer.AppendLine(Encoding.UTF8.GetBytes("l1"), blankLineBefore: true);
        int l2 = buffer.AppendLine(Encoding.UTF8.GetBytes("l2"), blankLineBefore: true);
        int l3 = buffer.AppendLine(Encoding.UTF8.GetBytes("l3"), blankLineBefore: true);
        buffer.DeactivateLine(l2);

        // l2 is gone; l3's separator is decided against l1's rendered state.
        Assert.Equal("\nl1\n\nl3\n", Render(buffer));
        Assert.Equal(0, l1);
        Assert.Equal(2, l3);
    }

    [Fact]
    public void Buffer_AllLinesDeactivated_ReturnsFalse()
    {
        var buffer = NewBuffer("a = 1\n", 6);
        int line = buffer.AppendLine(Encoding.UTF8.GetBytes("l1"), blankLineBefore: false);
        buffer.DeactivateLine(line);

        Assert.False(buffer.TryBuildPatch(out var patch));
        Assert.Equal(default, patch);
    }

    [Fact]
    public void Buffer_UpdateLine_RendersRewrittenBytes()
    {
        var buffer = NewBuffer("[t]\nx = 1\n", 10);
        int line = buffer.AppendLine(TomlPatchBuilder.EncodeKeyValueLine(new[] { "z" }, TomlValue.From(1)), blankLineBefore: false);
        buffer.UpdateLine(line, TomlPatchBuilder.EncodeKeyValueLine(new[] { "z" }, TomlValue.From("text")));
        Assert.Equal("z = \"text\"\n", Render(buffer));
    }

    [Fact]
    public void Buffer_CrlfNewlineStyle_IsPreserved()
    {
        var buffer = NewBuffer("a = 1\r\n", 7, TomlPatchBuilder.CrlfNewline);
        buffer.AppendLine(TomlPatchBuilder.EncodeKeyValueLine(new[] { "b" }, TomlValue.From(2)), blankLineBefore: false);
        Assert.True(buffer.TryBuildPatch(out var patch));
        Assert.Equal(new byte[] { (byte)'b', (byte)' ', (byte)'=', (byte)' ', (byte)'2', (byte)'\r', (byte)'\n' }, patch.NewBytes);
    }

    [Fact]
    public void Buffer_EmptyDocument_InsertsAtZeroWithoutLeadingSeparator()
    {
        var buffer = NewBuffer("", 0);
        buffer.AppendLine(TomlPatchBuilder.EncodeKeyValueLine(new[] { "b" }, TomlValue.From(2)), blankLineBefore: false);
        Assert.Equal("b = 2\n", Render(buffer));
    }

    [Fact]
    public void Buffer_BomOnlyDocument_InsertsAfterBomWithoutLeadingSeparator()
    {
        var source = TestUtil.WithBom("");
        var buffer = new TomlInsertBuffer(source, 3, TomlPatchBuilder.LfNewline);
        buffer.AppendLine(TomlPatchBuilder.EncodeKeyValueLine(new[] { "b" }, TomlValue.From(2)), blankLineBefore: false);
        Assert.True(buffer.TryBuildPatch(out var patch));
        Assert.Equal(3, patch.Start);
        Assert.Equal("b = 2\n", TestUtil.Str(patch.NewBytes));
    }

    [Fact]
    public void Buffer_RendersIntoExactSizeSingleAllocation()
    {
        // The renderer must allocate exactly one array of the final patch size: no
        // List<byte> capacity doubling and no ToArray copy. The old implementation
        // allocated roughly 3x the patch size (list growth ~2x + ToArray copy 1x).
        const int lineCount = 1000;
        var buffer = NewBuffer("a = 1\n", 6);
        var line = Encoding.UTF8.GetBytes("key0000 = 12345");
        for (int i = 0; i < lineCount; i++)
        {
            buffer.AppendLine(line, blankLineBefore: false);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(buffer.TryBuildPatch(out var patch));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        long exact = (long)lineCount * (line.Length + 1);
        Assert.Equal(exact, (long)patch.NewBytes.Length); // 1000 lines, terminator included
        // One exact allocation (plus small runtime overhead). The pre-refactor renderer
        // would have allocated at least ~3x `exact` for this line count (List<byte>
        // capacity doubling ~2x, plus the final ToArray copy 1x).
        Assert.InRange(allocated, exact, 2 * exact + 256);
    }

    // ------------------------------------------------------------------
    // 2. Transaction-scoped planning caches (batch inserts)
    // ------------------------------------------------------------------

    [Fact]
    public void BatchUpsert_SameTable_AllKeysInOrder()
    {
        using var doc = TomlDocument.Parse("[srv]\nhost = \"h\"\nport = 1\n");

        const int count = 200;
        doc.Edit(tx =>
        {
            for (int i = 0; i < count; i++)
            {
                tx.Upsert(new[] { "srv", $"k{i}" }, (long)i);
            }
        });

        var expected = new StringBuilder("[srv]\nhost = \"h\"\nport = 1\n");
        for (int i = 0; i < count; i++)
        {
            expected.Append("k").Append(i).Append(" = ").Append(i).Append('\n');
        }
        Assert.Equal(expected.ToString(), TestUtil.Str(doc.ToUtf8Bytes()));

        // Every value addressable, existing keys intact.
        for (int i = 0; i < count; i += 37)
        {
            Assert.Equal((long)i, doc["srv"][$"k{i}"].Get<long>());
        }
        Assert.Equal("h", doc["srv"]["host"].Get<string>());
    }

    [Fact]
    public void BatchUpsert_RootLane_AllBeforeFirstHeader()
    {
        using var doc = TomlDocument.Parse("keep = 0\n[t]\nx = 1\n");

        const int count = 50;
        doc.Edit(tx =>
        {
            for (int i = 0; i < count; i++)
            {
                tx.Upsert(new[] { $"r{i}" }, (long)i);
            }
        });

        var expected = new StringBuilder("keep = 0\n");
        for (int i = 0; i < count; i++)
        {
            expected.Append("r").Append(i).Append(" = ").Append(i).Append('\n');
        }
        expected.Append("[t]\nx = 1\n");
        Assert.Equal(expected.ToString(), TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void BatchUpsert_RepeatHalfTheKeys_LastWriteWinsOneLineEach()
    {
        using var doc = TomlDocument.Parse("[srv]\n");

        var txKeys = new string[100][];
        doc.Edit(tx =>
        {
            for (int i = 0; i < 100; i++)
            {
                txKeys[i] = new[] { "srv", $"k{i}" };
                tx.Upsert(txKeys[i], (long)i);
            }
            for (int i = 0; i < 100; i += 2)
            {
                tx.Upsert(txKeys[i], $"v{i}"); // rewrite every even key
            }
        });

        Assert.Equal(100, doc["srv"].Count);
        for (int i = 0; i < 100; i++)
        {
            var node = doc["srv"][$"k{i}"];
            if (i % 2 == 0)
            {
                Assert.Equal($"v{i}", node.Get<string>());
            }
            else
            {
                Assert.Equal((long)i, node.Get<long>());
            }
        }
        // 100 lines exactly (last-write-wins, one line per key).
        Assert.Equal(101, TestUtil.Str(doc.ToUtf8Bytes()).Count(c => c == '\n'));
    }

    [Fact]
    public void SequentialTransactions_SecondBatchAppendsAfterFirst()
    {
        // The planning caches die with each TomlEdit; a new transaction must plan against
        // the COMMITTED baseline (the first batch), not reuse stale offsets.
        using var doc = TomlDocument.Parse("[srv]\n");

        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "srv", "a" }, 1L);
            tx.Upsert(new[] { "srv", "b" }, 2L);
            tx.Upsert(new[] { "srv", "c" }, 3L);
        });
        Assert.Equal("[srv]\na = 1\nb = 2\nc = 3\n", TestUtil.Str(doc.ToUtf8Bytes()));

        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "srv", "d" }, 4L);
            tx.Upsert(new[] { "srv", "e" }, 5L);
        });
        Assert.Equal("[srv]\na = 1\nb = 2\nc = 3\nd = 4\ne = 5\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void BatchAddThenRemoveAll_DocumentUnchanged()
    {
        using var doc = TomlDocument.Parse("[srv]\nhost = 0\n");
        byte[] before = doc.ToUtf8Bytes();

        doc.Edit(tx =>
        {
            for (int i = 0; i < 50; i++)
            {
                tx.Add(new[] { "srv", $"k{i}" }, (long)i);
            }
            for (int i = 0; i < 50; i++)
            {
                tx.Remove(new[] { "srv", $"k{i}" });
            }
        });

        // Every buffered line cancelled: the buffer renders no patch at all.
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    [Fact]
    public void BatchInsert_DottedKeyTable_PrefixCachedPerParent()
    {
        // a and b are dotted-key tables (no header): new keys re-emit the "a.b." prefix.
        using var doc = TomlDocument.Parse("a.b.c = 1\n");

        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "a", "b", "x" }, 2L);
            tx.Upsert(new[] { "a", "b", "y" }, 3L);
            tx.Upsert(new[] { "a", "b", "z" }, 4L);
        });

        Assert.Equal("a.b.c = 1\na.b.x = 2\na.b.y = 3\na.b.z = 4\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void BatchInsert_InterleavedTables_EachLandsInItsOwnTable()
    {
        using var doc = TomlDocument.Parse("[a]\nk = 0\n[b]\nk = 0\n");

        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "a", "x1" }, 1L);
            tx.Upsert(new[] { "b", "y1" }, 1L);
            tx.Upsert(new[] { "a", "x2" }, 2L);
            tx.Upsert(new[] { "b", "y2" }, 2L);
        });

        Assert.Equal("[a]\nk = 0\nx1 = 1\nx2 = 2\n[b]\nk = 0\ny1 = 1\ny2 = 2\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    // ------------------------------------------------------------------
    // 3. Deep-path anchor planning (UpsertAutoCreate)
    // ------------------------------------------------------------------

    private static void DeepUpsert(TomlEdit tx, string[] path, long value) => tx.UpsertAutoCreate(path, value);

    [Fact]
    public void DeepPath_AllMissing_EmitsOneDottedLineAtRoot()
    {
        using var doc = TomlDocument.Parse("top = 0\n");

        const int depth = 24;
        var path = Enumerable.Range(0, depth).Select(i => $"d{i}").ToArray();
        doc.Edit(tx => DeepUpsert(tx, path, 42));

        var expected = new StringBuilder("top = 0\n");
        expected.Append(string.Join(".", path)).Append(" = 42\n");
        Assert.Equal(expected.ToString(), TestUtil.Str(doc.ToUtf8Bytes()));

        // Navigates as nested tables, and the committed document parses (depth <= 64).
        TomlNode node = doc[$"d0"];
        for (int i = 1; i < depth; i++)
        {
            node = node[$"d{i}"];
        }
        Assert.Equal(42L, node.Get<long>());
    }

    [Fact]
    public void DeepPath_ExistingHeaderAnchor_LandsBeforeNextHeader()
    {
        using var doc = TomlDocument.Parse("[a]\nx = 1\n[b]\ny = 1\n");

        doc.Edit(tx => DeepUpsert(tx, new[] { "a", "m1", "m2", "leaf" }, 5));

        // The missing middle levels are re-emitted as one dotted key anchored at the last
        // statement of [a]; the [b] header stays after the inserted line.
        Assert.Equal("[a]\nx = 1\nm1.m2.leaf = 5\n[b]\ny = 1\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(5L, doc["a"]["m1"]["m2"]["leaf"].Get<long>());
    }

    [Fact]
    public void DeepPath_IntoArrayOfTables_LandsInLastElement()
    {
        using var doc = TomlDocument.Parse("[[t]]\nk = 0\n[[t]]\nk = 1\n");

        doc.Edit(tx => DeepUpsert(tx, new[] { "t", "deep", "leaf" }, 7));

        Assert.Equal("[[t]]\nk = 0\n[[t]]\nk = 1\ndeep.leaf = 7\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(7L, doc["t"]["deep"]["leaf"].Get<long>());
        Assert.False(doc["t"][0].ContainsKey("deep"));  // earlier element untouched
        Assert.True(doc["t"][1].ContainsKey("deep"));
    }

    [Fact]
    public void DeepPath_RepeatSameKey_LastWinsOneLine()
    {
        using var doc = TomlDocument.Parse("top = 0\n");

        doc.Edit(tx =>
        {
            DeepUpsert(tx, new[] { "a", "b", "c" }, 1L);
            DeepUpsert(tx, new[] { "a", "b", "c" }, 2L);
            DeepUpsert(tx, new[] { "a", "b", "c" }, 3L);
        });

        Assert.Equal("top = 0\na.b.c = 3\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void DeepPath_ExistingScalar_IsReplaced()
    {
        using var doc = TomlDocument.Parse("a = 1\n[t]\nx = 0\n");

        doc.Edit(tx => DeepUpsert(tx, new[] { "a" }, 2));

        Assert.Equal("a = 2\n[t]\nx = 0\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void DeepPath_ExistingTable_ThrowsUnsupportedEdit()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");
        byte[] before = doc.ToUtf8Bytes();

        Assert.Throws<TomlUnsupportedEditException>(
            () => doc.Edit(tx => DeepUpsert(tx, new[] { "t" }, 1)));

        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    [Fact]
    public void DeepPath_ScalarInMiddle_ThrowsTypeMismatchWithMinusLeafPath()
    {
        using var doc = TomlDocument.Parse("a = 5\n");
        byte[] before = doc.ToUtf8Bytes();

        var ex = Assert.Throws<TomlTypeMismatchException>(
            () => doc.Edit(tx => DeepUpsert(tx, new[] { "a", "b", "c" }, 1)));

        // The anchor planning fails on the longest (minus-leaf) prefix.
        Assert.Equal("a.b", ex.Path);
        Assert.Equal(TomlKind.Table, ex.Expected);
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    [Fact]
    public void DeepPath_InlineAncestorLeafMissing_AppendsInsideBraces()
    {
        // a is inline and only the leaf is missing: the new member lands inside the braces.
        using var doc = TomlDocument.Parse("a = { x = 1 }\n");

        doc.Edit(tx => DeepUpsert(tx, new[] { "a", "fresh" }, 1));

        Assert.Equal("a = { x = 1, fresh = 1 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(1L, (long)doc["a"]["fresh"]);
    }

    [Fact]
    public void DeepPath_InlineTableLeafMissingMiddle_ThrowsUnsupportedEdit()
    {
        // a is inline; the missing "b" level below it would need a nested structure, which
        // inline-table member insertion does not create.
        using var doc = TomlDocument.Parse("a = { x = 1 }\n");
        byte[] before = doc.ToUtf8Bytes();

        Assert.Throws<TomlUnsupportedEditException>(
            () => doc.Edit(tx => DeepUpsert(tx, new[] { "a", "b", "c" }, 1)));

        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    [Fact]
    public void DeepPath_BeyondParseMaxDepth_CommitFailsAndDocumentUnchanged()
    {
        using var doc = TomlDocument.Parse("top = 0\n");
        byte[] before = doc.ToUtf8Bytes();

        // 100 dotted segments create 100 nested tables on commit — beyond the default
        // MaxDepth of 64, so the mandatory re-parse rejects the candidate document.
        var path = Enumerable.Range(0, 100).Select(i => $"d{i}").ToArray();
        Assert.Throws<TomlResourceLimitException>(() => doc.Edit(tx => DeepUpsert(tx, path, 1L)));

        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    // ------------------------------------------------------------------
    // 4. Pending-section prefix probing (FindPendingAncestor)
    // ------------------------------------------------------------------

    [Fact]
    public void EnsureSection_ThenInsertIntoIt_LandsInsideTheNewSection()
    {
        using var doc = TomlDocument.Parse("[x]\nk = 0\n");

        doc.Edit(tx =>
        {
            tx.EnsureSection(new[] { "new" });
            tx.Upsert(new[] { "new", "a" }, 1L);
            tx.Upsert(new[] { "new", "b", "c" }, 2L);
        });

        // Appended headers get one blank separator line after the non-empty baseline.
        Assert.Equal("[x]\nk = 0\n\n[new]\na = 1\nb.c = 2\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void EnsureSection_LongestPendingPrefixWins()
    {
        using var doc = TomlDocument.Parse("");

        doc.Edit(tx =>
        {
            tx.EnsureSection(new[] { "a" });
            tx.EnsureSection(new[] { "a", "b" });
            tx.Upsert(new[] { "a", "b", "c" }, 1L);
        });

        // "a.b.c" must anchor at the pending [a.b] header (longest prefix), not emit a
        // dotted "b.c = 1" between [a] and [a.b].
        Assert.Equal("[a]\n[a.b]\nc = 1\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void EnsureSection_ControlCharSegment_DoesNotCollideWithRealPrefixes()
    {
        // Pending sections [a] and [a.b] exist; a key whose first segment contains a
        // separator-ish control character must not match either pending prefix.
        using var doc = TomlDocument.Parse("z = 0\n");
        byte[] before = doc.ToUtf8Bytes();

        Assert.Throws<TomlKeyNotFoundException>(() => doc.Edit(tx =>
        {
            tx.EnsureSection(new[] { "a" });
            tx.EnsureSection(new[] { "a", "b" });
            tx.Upsert(new[] { "a\u0001b", "k" }, 1L);
        }));

        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());

        // The same segment as its OWN pending section does match and hosts the key (the
        // encoder quotes the control-character segment).
        using var doc2 = TomlDocument.Parse("z = 0\n");
        doc2.Edit(tx =>
        {
            tx.EnsureSection(new[] { "a\u0001b" });
            tx.Upsert(new[] { "a\u0001b", "k" }, 1L);
        });
        Assert.Equal("z = 0\n\n[\"a\\u0001b\"]\nk = 1\n", TestUtil.Str(doc2.ToUtf8Bytes()));
    }

    // ------------------------------------------------------------------
    // 5. Root-lane / header ordering (merge path)
    // ------------------------------------------------------------------

    [Fact]
    public void RootKeys_AndAppendedHeader_NoHeaderBaseline_MergeInOrder()
    {
        using var doc = TomlDocument.Parse("");

        doc.Edit(tx =>
        {
            tx.EnsureSection(new[] { "t" });
            tx.Upsert(new[] { "r1" }, 1L);
            tx.Upsert(new[] { "r2" }, 2L);
        });

        // Root keys precede the appended header (TOML: root keys before the first header),
        // with one blank separator line between the root block and the header.
        Assert.Equal("r1 = 1\nr2 = 2\n\n[t]\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void RootKeys_BeforeExistingHeader_SectionAppendedAtEof()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");

        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "r" }, 1L);
            tx.EnsureSection(new[] { "u" });
            tx.EnsureSection(new[] { "u2" });
        });

        Assert.Equal("r = 1\n[t]\nx = 1\n\n[u]\n\n[u2]\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void RootKeys_CrlfDocument_KeepsNewlineStyle()
    {
        using var doc = TomlDocument.Parse("[t]\r\nx = 1\r\n");

        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "r" }, 1L);
            tx.EnsureSection(new[] { "u" });
        });

        Assert.Equal("r = 1\r\n[t]\r\nx = 1\r\n\r\n[u]\r\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    // ------------------------------------------------------------------
    // 6. Array-of-tables isolation
    // ------------------------------------------------------------------

    [Fact]
    public void AoT_BatchInsert_LandsInLastElementOnly()
    {
        using var doc = TomlDocument.Parse("[[t]]\nk = 0\n[[t]]\nk = 1\n[[t]]\nk = 2\n");

        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "t", "x" }, 1L);
            tx.Upsert(new[] { "t", "y" }, 2L);
        });

        Assert.Equal("[[t]]\nk = 0\n[[t]]\nk = 1\n[[t]]\nk = 2\nx = 1\ny = 2\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void AoT_SequentialTransactions_NewElementReceivesNextBatch()
    {
        using var doc = TomlDocument.Parse("[[t]]\nk = 0\n");

        doc.Edit(tx => tx.AppendArrayTableHeader(new[] { "t" }));
        Assert.Equal("[[t]]\nk = 0\n\n[[t]]\n", TestUtil.Str(doc.ToUtf8Bytes()));

        // A NEW transaction must resolve the appended element as the last element and plan
        // against the committed baseline (no stale cached offsets).
        doc.Edit(tx => tx.Upsert(new[] { "t", "z" }, 3L));
        Assert.Equal("[[t]]\nk = 0\n\n[[t]]\nz = 3\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(3L, doc["t"][1]["z"].Get<long>());
    }

    [Fact]
    public void AoT_AppendedHeaderAndItsKeyLine_ShareOneOrderedInsert()
    {
        using var doc = TomlDocument.Parse("[[t]]\nk = 0\n");

        doc.Edit(tx =>
        {
            tx.AppendArrayTableHeader(new[] { "t" });
            tx.AppendLastHeaderKeyValue(new[] { "k" }, TomlValue.From(9));
        });

        Assert.Equal("[[t]]\nk = 0\n\n[[t]]\nk = 9\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void AoT_NestedContainer_TailWalkStopsAtTheNestedHeader()
    {
        // Alternating headers: element 0 of [[a]] owns the nested [[a.b]] container and
        // element 1 follows it. A new key for element 0 must anchor to that element's own
        // last statement — the tail walk stops at the nested container header instead of
        // descending into the nested element's statements.
        using var doc = TomlDocument.Parse(
            "[[a]]\nx = 1\n\n[[a.b]]\ny = 2\n\n[[a]]\nz = 3\n");

        doc["a"][0]["w"] = 9L;

        Assert.Equal(
            "[[a]]\nx = 1\nw = 9\n\n[[a.b]]\ny = 2\n\n[[a]]\nz = 3\n",
            TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(9L, doc["a"][0]["w"].Get<long>());
        Assert.True(doc["a"][0].ContainsKey("b"));   // the nested container survives untouched
        Assert.False(doc["a"][1].ContainsKey("w"));  // later element untouched
    }
}
