using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Inline-table editing surface: member insertion inside the braces (TOML 1.1
/// self-contained syntax), direct-member removal via brace-interior intervals, and
/// whole-value replacement via <c>SetInlineTable</c>.
/// </summary>
public class InlineTableEditTests
{
    // ------------------------------------------------------------------
    // Member insertion (append inside the braces)
    // ------------------------------------------------------------------

    [Fact]
    public void AppendToEmptyBraces()
    {
        using var doc = TomlDocument.Parse("a = {}\n");

        doc["a"]["k"] = 1L;

        Assert.Equal("a = {k = 1}\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(1L, (long)doc["a"]["k"]);
    }

    [Fact]
    public void AppendToSpacedEmptyBraces_AddsOneLeadingSpace()
    {
        using var doc = TomlDocument.Parse("a = { }\n");

        doc["a"]["k"] = 1L;

        Assert.Equal("a = { k = 1 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(1L, (long)doc["a"]["k"]);
    }

    [Fact]
    public void AppendToWideSpacedEmptyBraces_KeepsOriginalGapBytes()
    {
        // Lossless: the two original spaces stay in place as trailing whitespace;
        // the fix contributes only the single leading space before the new member.
        using var doc = TomlDocument.Parse("a = {  }\n");

        doc["a"]["k"] = 1L;

        Assert.Equal("a = { k = 1  }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(1L, (long)doc["a"]["k"]);
    }

    [Fact]
    public void AppendToCommentOnlyEmptyBraces_StaysBare()
    {
        // A gap holding a comment is ambiguous styling: keep the bare insert. The
        // member lands before the comment, which stays trailing on its line.
        using var doc = TomlDocument.Parse("a = { # note\n}\n");

        doc["a"]["k"] = 1L;

        Assert.Equal("a = {k = 1 # note\n}\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(1L, (long)doc["a"]["k"]);
    }

    [Fact]
    public void AppendMultipleEntriesToEmptyBraces_InOneTransaction()
    {
        // "{}" stays bare — no prefix for a whitespace-free gap; the comma join is
        // the only addition. The single-entry form is locked by AppendToEmptyBraces.
        using var doc = TomlDocument.Parse("a = {}\n");

        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "a", "k" }, 1L);
            tx.Upsert(new[] { "a", "m" }, 2L);
        });

        Assert.Equal("a = {k = 1, m = 2}\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(1L, (long)doc["a"]["k"]);
        Assert.Equal(2L, (long)doc["a"]["m"]);
    }

    [Fact]
    public void AppendAfterLastMember_PreservesSurroundingComment()
    {
        using var doc = TomlDocument.Parse("a = { b = 1 } # keep\n");

        doc["a"]["c"] = 2L;

        Assert.Equal("a = { b = 1, c = 2 } # keep\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(2L, (long)doc["a"]["c"]);
    }

    [Fact]
    public void AppendToCompactBraces()
    {
        using var doc = TomlDocument.Parse("a = {b = 1}\n");

        doc["a"]["c"] = 2L;

        Assert.Equal("a = {b = 1, c = 2}\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void AppendToTrailingComma()
    {
        // TOML 1.1 trailing comma: the new member joins after it, keeping one comma.
        using var doc = TomlDocument.Parse("a = { b = 1, }\n");

        doc["a"]["c"] = 2L;

        Assert.Equal("a = { b = 1, c = 2 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void AppendToMultiLineInlineTable()
    {
        using var doc = TomlDocument.Parse("a = {\n  b = 1,\n}\n");

        doc["a"]["c"] = 2L;

        Assert.Equal("a = {\n  b = 1, c = 2\n}\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void AppendNestedInlineTableValue()
    {
        using var doc = TomlDocument.Parse("a = { b = 1 }\n");

        doc["a"]["inner"].SetInlineTable(new Dictionary<string, object?> { ["x"] = true });

        Assert.Equal("a = { b = 1, inner = { x = true } }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.True((bool)doc["a"]["inner"]["x"]);
    }

    [Fact]
    public void AppendIntoArrayElementInlineTable()
    {
        using var doc = TomlDocument.Parse("items = [{ a = 1 }, { a = 2 }]\n");

        doc["items"][1]["b"] = 5L;

        Assert.Equal("items = [{ a = 1 }, { a = 2, b = 5 }]\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(5L, (long)doc["items"][1]["b"]);
        Assert.Equal(1L, (long)doc["items"][0]["a"]);
    }

    [Fact]
    public void AppendDottedLeafUnderInlineTable_StillRejectedForMissingMiddleLevel()
    {
        // One missing level INSIDE an inline table cannot be created (the member insert
        // appends flat entries only); this stays an unsupported edit.
        using var doc = TomlDocument.Parse("a = { x = 1 }\n");
        byte[] before = doc.ToUtf8Bytes();

        Assert.Throws<TomlUnsupportedEditException>(() => doc["a"]["deep"]["leaf"] = 1L);
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    [Fact]
    public void TransactionalSetOnInlineMember_ExistingKey_ReplacesInPlace()
    {
        using var doc = TomlDocument.Parse("a = { b = 1 }\n");

        doc["a"]["b"] = 9L;

        Assert.Equal("a = { b = 9 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    // ------------------------------------------------------------------
    // Whole-value replacement (SetInlineTable)
    // ------------------------------------------------------------------

    [Fact]
    public void SetInlineTable_ReplacesWholeValue_KeepsTrailingComment()
    {
        using var doc = TomlDocument.Parse("a = { b = 1 } # keep\n");

        doc["a"].SetInlineTable(new Dictionary<string, object?> { ["x"] = 1, ["y"] = "s" });

        Assert.Equal("a = { x = 1, y = \"s\" } # keep\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal("s", (string)doc["a"]["y"]);
    }

    [Fact]
    public void SetInlineTable_CreatesMissingRootKey()
    {
        using var doc = TomlDocument.Parse("t = 0\n");

        doc["point"].SetInlineTable(new Dictionary<string, object?> { ["x"] = 1L });

        Assert.Equal("t = 0\npoint = { x = 1 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void SetInlineTable_WithArrayValue()
    {
        using var doc = TomlDocument.Parse("a = { b = 1 }\n");

        doc["a"].SetInlineTable(new Dictionary<string, object?>
        {
            ["list"] = new object[] { 1, 2, 3 },
        });

        Assert.Equal("a = { list = [1, 2, 3] }\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void SetInlineTable_OnHeaderTable_UpsertsEntries()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");

        doc["t"].SetInlineTable(new Dictionary<string, object?> { ["x"] = 5L, ["y"] = 2L });

        Assert.Equal("[t]\nx = 5\ny = 2\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void SetInlineTable_OnArrayOfTablesContainer_UpsertsOnlyTheLastElement()
    {
        using var doc = TomlDocument.Parse("[[t]]\nx = 1\n\n[[t]]\nx = 2 # keep\n");

        doc["t"].SetInlineTable(new Dictionary<string, object?> { ["x"] = 5L, ["y"] = 3L });

        Assert.Equal("[[t]]\nx = 1\n\n[[t]]\nx = 5 # keep\ny = 3\n", doc.ToTomlString());
        Assert.Equal(1L, doc["t"][0]["x"].Get<long>());
        Assert.Equal(5L, doc["t"][1]["x"].Get<long>());
        Assert.Equal(2, doc.Version);
    }

    [Fact]
    public void SetInlineTable_OnIndexedNestedArrayOfTables_UpsertsTheAnchoredContainer()
    {
        using var doc = TomlDocument.Parse("[[t]]\n[[t.inner]]\nx = 1\n[[t.inner]]\nx = 2\n[[t]]\n[[t.inner]]\nx = 3\n");

        doc["t"][0]["inner"].SetInlineTable(new Dictionary<string, object?> { ["x"] = 5L });

        Assert.Equal(1L, doc["t"][0]["inner"][0]["x"].Get<long>());
        Assert.Equal(5L, doc["t"][0]["inner"][1]["x"].Get<long>());
        Assert.Equal(3L, doc["t"][1]["inner"][0]["x"].Get<long>());
    }

    [Fact]
    public void SetInlineTable_OnContainerWithPendingElement_UsesTheNewLastElement()
    {
        using var doc = TomlDocument.Parse("[[t]]\nx = 1\n");
        var pending = doc["t"].AppendTable();
        pending["x"] = 2;

        doc["t"].SetInlineTable(new Dictionary<string, object?> { ["x"] = 5L });

        Assert.Equal(1L, doc["t"][0]["x"].Get<long>());
        Assert.Equal(5L, doc["t"][1]["x"].Get<long>());
    }

    [Fact]
    public void SetInlineTable_NullEntry_ThrowsUnsupported()
    {
        using var doc = TomlDocument.Parse("a = { b = 1 }\n");
        byte[] before = doc.ToUtf8Bytes();

        Assert.Throws<TomlUnsupportedEditException>(
            () => doc["a"].SetInlineTable(new Dictionary<string, object?> { ["x"] = null! }));
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    [Fact]
    public void SetInlineTable_UnsupportedEntryType_ThrowsUnsupported()
    {
        using var doc = TomlDocument.Parse("a = { b = 1 }\n");
        byte[] before = doc.ToUtf8Bytes();

        Assert.Throws<TomlUnsupportedEditException>(
            () => doc["a"].SetInlineTable(new Dictionary<string, object?> { ["x"] = new Version("1.2.3") }));
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    [Fact]
    public void SetInlineTable_OnHeaderTable_IsAtomic_FailFastBeforeAnyWrite()
    {
        // One unsupported entry in the graph must abort the WHOLE upsert before any key
        // is committed (no partial writes).
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");
        byte[] before = doc.ToUtf8Bytes();

        Assert.Throws<TomlUnsupportedEditException>(
            () => doc["t"].SetInlineTable(new Dictionary<string, object?> { ["y"] = 2L, ["bad"] = new Version("1.0") }));
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
        Assert.False(doc["t"].ContainsKey("y"));
    }

    [Fact]
    public void SetInlineTable_AcceptsWidenedNumericTypes()
    {
        using var doc = TomlDocument.Parse("a = { }\n");

        doc["a"].SetInlineTable(new Dictionary<string, object?>
        {
            ["b"] = (byte)1,
            ["s"] = (short)2,
            ["u"] = 3u,
            ["ul"] = 4ul,
        });

        Assert.Equal("a = { b = 1, s = 2, u = 3, ul = 4 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void SetInlineTable_UulongOverflow_ThrowsUnsupported()
    {
        using var doc = TomlDocument.Parse("a = { }\n");
        byte[] before = doc.ToUtf8Bytes();

        Assert.Throws<TomlUnsupportedEditException>(
            () => doc["a"].SetInlineTable(new Dictionary<string, object?> { ["x"] = ulong.MaxValue }));
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    // ------------------------------------------------------------------
    // Guard rails (still unsupported by design)
    // ------------------------------------------------------------------

    [Fact]
    public void MemberInsertAndWholeReplaceInOneTransaction_Throws()
    {
        using var doc = TomlDocument.Parse("a = { b = 1 }\n");
        byte[] before = doc.ToUtf8Bytes();

        Assert.Throws<TomlUnsupportedEditException>(() => doc.Edit(tx =>
        {
            tx.Set(new[] { "a" }, 5L);                       // whole inline-table value replaced
            tx.Upsert(new[] { "a", "c" }, 2L);               // member insert on the same table
        }));
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    [Fact]
    public void RemoveInsideInlineTable_RemovesTheOnlyMember()
    {
        // ROADMAP P2 contract: a DIRECT member of an inline-table value removes its
        // whole entry span. The only member deletes just the span; BOTH brace-interior
        // gaps (before and after the member) stay untouched (lossless philosophy).
        using var doc = TomlDocument.Parse("a = { b = 1 }\n");
        int version = doc.Version;

        Assert.True(doc["a"].Remove("b"));

        Assert.Equal("a = {  }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.False(doc["a"].ContainsKey("b"));
        Assert.Equal(version + 1, doc.Version);
    }

    [Fact]
    public void RemoveWholeInlineTableLine_Succeeds()
    {
        // The whole inline-table VALUE line is a standalone statement and removes cleanly.
        using var doc = TomlDocument.Parse("kept = 0\na = { b = 1 } # note\n");

        Assert.True(doc.Root.Remove("a"));

        Assert.Equal("kept = 0\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.False(doc.Root.ContainsKey("a"));
    }

    [Fact]
    public void RemoveMemberInsideArrayElementInlineTable_ElementCursor_Succeeds()
    {
        // The element cursor anchors to THIS array element; its inline member removes
        // through the brace-interior interval (the same rule the path API applies).
        using var doc = TomlDocument.Parse("items = [{ a = 1 }]\n");
        int version = doc.Version;

        Assert.True(doc["items"][0].Remove("a"));

        Assert.Equal("items = [{  }]\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.False(doc["items"][0].ContainsKey("a"));
        Assert.Equal(version + 1, doc.Version);
    }

    [Fact]
    public void RemoveDottedMemberInsideArrayElementInlineTable_ElementCursor_StillRejected()
    {
        // Dotted-key leaves (and their intermediates) inside an inline table own no
        // direct member span of the inline table itself; removing them stays unsupported.
        using var doc = TomlDocument.Parse("items = [{ nested.a = 1 }]\n");
        byte[] before = doc.ToUtf8Bytes();
        int version = doc.Version;

        var ex = Assert.Throws<TomlUnsupportedEditException>(() => doc["items"][0]["nested"].Remove("a"));

        Assert.Contains("inline table", ex.Message);
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
        Assert.Equal(version, doc.Version);
    }

    [Fact]
    public void TransactionRemoveCancelsStagedInlineMember()
    {
        // Remove of a member inserted earlier in the SAME transaction cancels the staged
        // entry (mirrors the staged-line cancellation contract for path keys).
        using var doc = TomlDocument.Parse("a = { b = 1 }\n");

        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "a", "c" }, 2L);
            tx.Remove(new[] { "a", "c" });
        });

        Assert.Equal("a = { b = 1 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void TransactionAddInsideInlineTable_DuplicateThrows()
    {
        // Add semantics: a duplicate Add of the same inline member throws, exactly like
        // a duplicate Add of a path-staged key.
        using var doc = TomlDocument.Parse("a = { b = 1 }\n");

        Assert.ThrowsAny<TomlException>(
            () => doc.Edit(tx =>
            {
                tx.Add(new[] { "a", "c" }, 2L);
                tx.Add(new[] { "a", "c" }, 3L);
            }));
    }

    [Fact]
    public void RemoveDottedIntermediateInsideInlineTable_PathApi_ReportsInlineMessage()
    {
        // A dotted-key intermediate inside an inline table is Kind=Table, but the accurate
        // rejection reason is the inline one (matching RemoveNode), not the "table headers"
        // message its kind used to select on the path API.
        using var doc = TomlDocument.Parse("a = { b.c = 1 }\n");
        byte[] before = doc.ToUtf8Bytes();
        int version = doc.Version;

        var ex = Assert.Throws<TomlUnsupportedEditException>(() => doc["a"].Remove("b"));

        Assert.Contains(
            "removing keys inside an inline table is not supported; " +
            "replace the whole inline-table value instead.",
            ex.Message);
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
        Assert.Equal(version, doc.Version);
    }

    [Fact]
    public void RemoveDottedIntermediateInsideInlineTable_ElementCursorAndPathApi_Agree()
    {
        // The same node reached through an element cursor (RemoveNode) and through a key
        // path (Remove) must report the same inline reason.
        using var doc = TomlDocument.Parse("[[t]]\nx = { b.c = 1 }\n");
        byte[] before = doc.ToUtf8Bytes();
        int version = doc.Version;

        var pathEx = Assert.Throws<TomlUnsupportedEditException>(() => doc["t"]["x"].Remove("b"));
        var cursorEx = Assert.Throws<TomlUnsupportedEditException>(() => doc["t"][0]["x"].Remove("b"));

        const string phrase = "removing keys inside an inline table is not supported; " +
            "replace the whole inline-table value instead.";
        Assert.Contains(phrase, pathEx.Message);
        Assert.Contains(phrase, cursorEx.Message);
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
        Assert.Equal(version, doc.Version);
    }

    [Fact]
    public void RemoveWholeInlineTableValueLine_TransactionApi_StillSucceeds()
    {
        // Reorder guard: the inline rejection looks at the node's PARENT, so the whole
        // inline-table value line itself (parent = root) still removes cleanly through
        // the direct transaction API. The cursor-based lock is
        // RemoveWholeInlineTableLine_Succeeds above.
        using var doc = TomlDocument.Parse("kept = 0\na = { b = 1 }\n");

        doc.Edit(tx => tx.Remove(new[] { "a" }));

        Assert.Equal("kept = 0\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.False(doc.Root.ContainsKey("a"));
    }

    [Fact]
    public void RemovePlainTableHeader_StillReportsHeaderMessage()
    {
        // Reorder guard: a plain header table has no inline ancestor and must keep the
        // header rejection message.
        using var doc = TomlDocument.Parse("[sect]\nx = 1\n");
        byte[] before = doc.ToUtf8Bytes();

        var ex = Assert.Throws<TomlUnsupportedEditException>(() => doc.Root.Remove("sect"));

        Assert.Contains("removing table headers is not supported", ex.Message);
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    // ------------------------------------------------------------------
    // Member removal: brace-interior intervals (ROADMAP P2)
    // ------------------------------------------------------------------

    [Fact]
    public void RemoveFirstMember_ClaimsCommaAndGapUpToSuccessor()
    {
        // First member: the entry span, its comma and the gap up to the successor's key
        // start go together; the space after '{' is leading trivia and stays.
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2 }\n");

        Assert.True(doc["a"].Remove("b"));

        Assert.Equal("a = { c = 2 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.False(doc["a"].ContainsKey("b"));
        Assert.Equal(2L, (long)doc["a"]["c"]);
    }

    [Fact]
    public void RemoveMiddleMember_ClaimsBothSidesOfItsSeparator()
    {
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2, d = 3 }\n");

        Assert.True(doc["a"].Remove("c"));

        Assert.Equal("a = { b = 1, d = 3 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.False(doc["a"].ContainsKey("c"));
        Assert.Equal(1L, (long)doc["a"]["b"]);
        Assert.Equal(3L, (long)doc["a"]["d"]);
    }

    [Fact]
    public void RemoveLastMember_DeletesBackwardFromPreviousComma()
    {
        // Last member: the PREVIOUS comma and the gap after it go with the member, so
        // no comma dangles before '}' (valid under TOML 1.0 as well).
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2 }\n");

        Assert.True(doc["a"].Remove("c"));

        Assert.Equal("a = { b = 1 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.False(doc["a"].ContainsKey("c"));
        Assert.Equal(1L, (long)doc["a"]["b"]);
    }

    [Fact]
    public void RemoveOnlyMember_KeepsBraceInteriorBytes()
    {
        // The one-member interval is the member span alone; both original gaps stay.
        using var doc = TomlDocument.Parse("a = {   b = 1   }\n");

        Assert.True(doc["a"].Remove("b"));

        Assert.Equal("a = {      }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.False(doc["a"].ContainsKey("b"));
    }

    [Theory]
    [InlineData("a = {b = 1, c = 2}\n", "b", "a = {c = 2}\n")]
    [InlineData("a = {b = 1, c = 2}\n", "c", "a = {b = 1}\n")]
    public void RemoveMemberInCompactTable_UsesSameIntervalRules(string text, string key, string expected)
    {
        using var doc = TomlDocument.Parse(text);

        Assert.True(doc["a"].Remove(key));

        Assert.Equal(expected, TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.False(doc["a"].ContainsKey(key));
    }

    [Fact]
    public void RemoveMemberWithWideGaps_BytesAroundRemainingMembersPreserved()
    {
        using var doc = TomlDocument.Parse("a = { b = 1,   c = 2 }\n");

        Assert.True(doc["a"].Remove("b"));

        // The wide gap lives inside the deleted interval (member + comma + gap to the
        // successor); only the single space after '{' survives as leading trivia.
        Assert.Equal("a = { c = 2 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void RemoveLastMemberWithWideGap_BackwardIntervalCoversTheGap()
    {
        using var doc = TomlDocument.Parse("a = { b = 1,   c = 2 }\n");

        Assert.True(doc["a"].Remove("c"));

        Assert.Equal("a = { b = 1 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void RemoveLastMember_Toml10Document_IntroducesNoTrailingComma()
    {
        var options = new TomlParseOptions { Version = TomlVersion.V1_0 };
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2 }\n", options);

        Assert.True(doc["a"].Remove("c"));

        // The commit-time reparse runs under the document's own 1.0 options, so the
        // result must stay valid TOML 1.0: no dangling comma before '}'.
        Assert.Equal("a = { b = 1 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.False(doc["a"].ContainsKey("c"));
    }

    [Fact]
    public void RemoveTrailingCommaMember_Toml11_DeletesThroughTheTrailingComma()
    {
        // TOML 1.1 trailing comma: the member span, ITS trailing comma and the gap to
        // '}' go together FORWARD. The table keeps its trailing-comma style with one
        // comma total ("b = 1," becomes the trailing comma). TOML 1.0 baselines never
        // reach this branch (their parser rejects trailing commas), so no 1.0
        // document can gain a residual trailing comma.
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2, }\n");

        Assert.True(doc["a"].Remove("c"));

        Assert.Equal("a = { b = 1, }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.False(doc["a"].ContainsKey("c"));
    }

    [Fact]
    public void RemoveMemberBeforeTrailingComma_KeepsTheTrailingComma()
    {
        // Removing a NON-last member of a trailing-comma table claims only the gap up
        // to the successor's key; the trailing comma belongs to the successor.
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2, }\n");

        Assert.True(doc["a"].Remove("b"));

        Assert.Equal("a = { c = 2, }\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void RemoveLastMember_TrailingCommentInsideBraces_StaysAsResidualTrivia()
    {
        // A comment between the last member and '}' belongs to neither member; it
        // stays in the brace interior and still parses as TOML 1.1.
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2 # note\n }\n");

        Assert.True(doc["a"].Remove("c"));

        Assert.Equal("a = { b = 1 # note\n }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(1L, (long)doc["a"]["b"]);
    }

    [Fact]
    public void RemoveMember_LeadingCommentInsideBraces_GoesWithTheMember()
    {
        // A comment in the gap BETWEEN the member and its comma is member trivia; it
        // is deleted with the member (the successor keeps its own separator).
        using var doc = TomlDocument.Parse("a = { b = 1 # mid\n, c = 2 }\n");

        Assert.True(doc["a"].Remove("b"));

        Assert.Equal("a = { c = 2 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(2L, (long)doc["a"]["c"]);
    }

    [Fact]
    public void RemoveMemberWithStringSeparatorsInsideLiteral_Succeeds()
    {
        // ',', '}' and '#' inside the member's string literal never masquerade as
        // structure: the entry span already ends past the closing quote.
        using var doc = TomlDocument.Parse("a = { b = \"x, } # y\", c = 2 }\n");

        Assert.True(doc["a"].Remove("b"));

        Assert.Equal("a = { c = 2 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(2L, (long)doc["a"]["c"]);
    }

    [Fact]
    public void RemoveLastMemberAfterStringPredecessor_UsesTheRecordedEntryEnd()
    {
        // The backward interval needs the predecessor's ENTRY end (past the closing
        // quote), never a naive scan that could stop inside the literal.
        using var doc = TomlDocument.Parse("a = { b = \"x, } # y\", c = 2 }\n");

        Assert.True(doc["a"].Remove("c"));

        Assert.Equal("a = { b = \"x, } # y\" }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal("x, } # y", (string)doc["a"]["b"]);
    }

    [Fact]
    public void RemoveMemberWithArrayValue_SpanCoversTheWholeArray()
    {
        using var doc = TomlDocument.Parse("a = { b = [1, 2, 3], c = 4 }\n");

        Assert.True(doc["a"].Remove("b"));

        Assert.Equal("a = { c = 4 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(4L, (long)doc["a"]["c"]);
    }

    [Fact]
    public void RemoveLastMemberAfterArrayPredecessor_BackwardFromItsComma()
    {
        using var doc = TomlDocument.Parse("a = { b = [1, 2, 3], c = 4 }\n");

        Assert.True(doc["a"].Remove("c"));

        Assert.Equal("a = { b = [1, 2, 3] }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(3, doc["a"]["b"].Count);
    }

    [Fact]
    public void RemoveNestedInlineMember_ViaPath()
    {
        // Nested inline layers follow the same rule: the direct member of the INNER
        // inline table removes inside that table's braces.
        using var doc = TomlDocument.Parse("a = { b = { c = 1, d = 2 } }\n");

        Assert.True(doc["a"]["b"].Remove("c"));

        Assert.Equal("a = { b = { d = 2 } }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(2L, (long)doc["a"]["b"]["d"]);
    }

    [Fact]
    public void RemoveNestedInlineTableValue_AsLastOuterMember()
    {
        using var doc = TomlDocument.Parse("a = { x = 0, b = { c = 1 } }\n");

        Assert.True(doc["a"].Remove("b"));

        Assert.Equal("a = { x = 0 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.False(doc["a"].ContainsKey("b"));
    }

    [Fact]
    public void RemoveLastMemberAfterDottedEntries_UsesTheImmediatePredecessor()
    {
        // The dotted-key intermediate 'b' keeps its FIRST entry's span ("b.c = 1"),
        // while the later leaf 'd' carries "b.d = 2". The backward walk must descend
        // into the intermediate, or it would delete from the FIRST entry's comma and
        // silently drop "b.d = 2" while still reparsing clean.
        using var doc = TomlDocument.Parse("a = { b.c = 1, b.d = 2, x = 3 }\n");

        Assert.True(doc["a"].Remove("x"));

        Assert.Equal("a = { b.c = 1, b.d = 2 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(1L, (long)doc["a"]["b"]["c"]);
        Assert.Equal(2L, (long)doc["a"]["b"]["d"]);
    }

    [Fact]
    public void RemoveMemberFromMultiLineInlineTable_Toml11()
    {
        using var doc = TomlDocument.Parse("a = {\n  b = 1,\n  c = 2\n}\n");

        Assert.True(doc["a"].Remove("c"));

        Assert.Equal("a = {\n  b = 1\n}\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void RemoveFirstMemberFromMultiLineInlineTable_Toml11()
    {
        using var doc = TomlDocument.Parse("a = {\n  b = 1,\n  c = 2\n}\n");

        Assert.True(doc["a"].Remove("b"));

        Assert.Equal("a = {\n  c = 2\n}\n", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void RemoveMemberInsideAoTElementInline_AnchorsToThatElement()
    {
        // Anchored element write: the cursor addresses t[0], not the container's last
        // element, so only element 0's inline member is removed.
        using var doc = TomlDocument.Parse("[[t]]\nx = { b = 1, c = 2 }\n\n[[t]]\nx = { b = 9 }\n");

        Assert.True(doc["t"][0]["x"].Remove("b"));

        Assert.Equal(
            "[[t]]\nx = { c = 2 }\n\n[[t]]\nx = { b = 9 }\n",
            TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.False(doc["t"][0]["x"].ContainsKey("b"));
        Assert.Equal(9L, (long)doc["t"][1]["x"]["b"]);
    }

    [Fact]
    public void RemoveMemberInsideInline_PathApiAndElementCursorAgree()
    {
        // The path API (TomlEdit.Remove) and the anchored cursor (TomlEdit.RemoveNode)
        // share one patch core: identical bytes for the same node.
        using var pathDoc = TomlDocument.Parse("[[t]]\nx = { b = 1, c = 2 }\n");
        using var cursorDoc = TomlDocument.Parse("[[t]]\nx = { b = 1, c = 2 }\n");

        pathDoc.Edit(tx => tx.Remove(new[] { "t", "x", "b" }));
        Assert.True(cursorDoc["t"][0]["x"].Remove("b"));

        TestUtil.AssertBytesEqual(pathDoc.ToUtf8Bytes(), cursorDoc.ToUtf8Bytes());
        Assert.Equal("[[t]]\nx = { c = 2 }\n", TestUtil.Str(cursorDoc.ToUtf8Bytes()));
    }

    [Fact]
    public void MemberRemoveThenAppendInsideSameTable_SameTransaction_Throws()
    {
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2 }\n");
        byte[] before = doc.ToUtf8Bytes();

        var ex = Assert.Throws<TomlUnsupportedEditException>(() => doc.Edit(tx =>
        {
            tx.Remove(new[] { "a", "b" });
            tx.Upsert(new[] { "a", "d" }, 9L);
        }));

        Assert.Contains("being removed in the same transaction", ex.Message);
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    [Fact]
    public void AppendThenMemberRemoveInsideSameTable_SameTransaction_Throws()
    {
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2 }\n");
        byte[] before = doc.ToUtf8Bytes();

        var ex = Assert.Throws<TomlUnsupportedEditException>(() => doc.Edit(tx =>
        {
            tx.Upsert(new[] { "a", "d" }, 9L);
            tx.Remove(new[] { "a", "b" });
        }));

        Assert.Contains("being appended in the same transaction", ex.Message);
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    [Fact]
    public void MemberRemoveThenWholeValueReplace_SameTransaction_Throws()
    {
        // The whole-value replace is staged AFTER the member removal; the commit-time
        // guard rejects the mixing with the intent message, not a raw overlap error.
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2 }\n");
        byte[] before = doc.ToUtf8Bytes();

        var ex = Assert.Throws<TomlUnsupportedEditException>(() => doc.Edit(tx =>
        {
            tx.Remove(new[] { "a", "b" });
            tx.Set(new[] { "a" }, 5L);
        }));

        Assert.Contains(
            "the whole inline table is being replaced or removed in the same transaction",
            ex.Message);
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    [Fact]
    public void WholeValueReplaceThenMemberRemove_SameTransaction_Throws()
    {
        // Staging order reversed: the eager guard catches it before commit.
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2 }\n");
        byte[] before = doc.ToUtf8Bytes();

        var ex = Assert.Throws<TomlUnsupportedEditException>(() => doc.Edit(tx =>
        {
            tx.Set(new[] { "a" }, 5L);
            tx.Remove(new[] { "a", "b" });
        }));

        Assert.Contains(
            "the whole inline table is being replaced or removed in the same transaction",
            ex.Message);
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    [Fact]
    public void MemberRemoveThenRemoveWholeLine_SameTransaction_Throws()
    {
        using var doc = TomlDocument.Parse("kept = 0\na = { b = 1, c = 2 }\n");
        byte[] before = doc.ToUtf8Bytes();

        var ex = Assert.Throws<TomlUnsupportedEditException>(() => doc.Edit(tx =>
        {
            tx.Remove(new[] { "a", "b" });
            tx.Remove(new[] { "a" });
        }));

        Assert.Contains(
            "the whole inline table is being replaced or removed in the same transaction",
            ex.Message);
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    [Fact]
    public void SameMemberRemovedTwiceInOneTransaction_Coalesces()
    {
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2 }\n");
        int version = doc.Version;

        doc.Edit(tx =>
        {
            tx.Remove(new[] { "a", "b" });
            tx.Remove(new[] { "a", "b" });
        });

        Assert.Equal("a = { c = 2 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(version + 1, doc.Version);
    }

    [Fact]
    public void NonAdjacentMembersRemovedInOneTransaction_BothApply()
    {
        // b's interval ends exactly where the successor's key starts, so it only
        // touches the LAST member's backward interval when the two are adjacent —
        // here d's interval starts after c's comma, disjoint from b's.
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2, d = 3 }\n");

        doc.Edit(tx =>
        {
            tx.Remove(new[] { "a", "b" });
            tx.Remove(new[] { "a", "d" });
        });

        Assert.Equal("a = { c = 2 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(2L, (long)doc["a"]["c"]);
    }

    [Fact]
    public void AdjacentMembersRemovedInOneTransaction_FailsSafely()
    {
        // Boundary: removing the immediate predecessor of the LAST member claims the
        // same comma from both sides. The patch engine rejects the overlap at commit
        // and the document stays untouched — the safe failure channel.
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2 }\n");
        byte[] before = doc.ToUtf8Bytes();
        int version = doc.Version;

        var ex = Assert.Throws<TomlUnsupportedEditException>(() => doc.Edit(tx =>
        {
            tx.Remove(new[] { "a", "b" });
            tx.Remove(new[] { "a", "c" });
        }));

        Assert.Contains("overlap", ex.Message);
        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
        Assert.Equal(version, doc.Version);
    }

    [Fact]
    public void MemberRemoveAndSetOnAnotherMember_SameTransaction_BothApply()
    {
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2 }\n");

        doc.Edit(tx =>
        {
            tx.Remove(new[] { "a", "b" });
            tx.Set(new[] { "a", "c" }, 9L);
        });

        Assert.Equal("a = { c = 9 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(9L, (long)doc["a"]["c"]);
    }

    [Fact]
    public void MemberRemoveThenSetSameMember_SameTransaction_LastWriteWins()
    {
        // A later Set on the removed member replaces the deletion patch (the same
        // last-write-wins rule the whole-key contract pins).
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2 }\n");

        doc.Edit(tx =>
        {
            tx.Remove(new[] { "a", "b" });
            tx.Set(new[] { "a", "b" }, 7L);
        });

        Assert.Equal("a = { b = 7, c = 2 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(7L, (long)doc["a"]["b"]);
    }

    [Fact]
    public void ReAddRemovedMember_NextTransaction_AppendsAfterTheRemainder()
    {
        using var doc = TomlDocument.Parse("a = { b = 1, c = 2 }\n");

        Assert.True(doc["a"].Remove("b"));
        doc["a"]["b"] = 9L;

        Assert.Equal("a = { c = 2, b = 9 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(9L, (long)doc["a"]["b"]);
    }

    [Fact]
    public void RemoveOnlyMemberThenAppend_ReusesTheResidualBraceGap()
    {
        // The removal leaves "a = {  }" (both original gaps); a LATER transaction's
        // append adds one leading space and keeps the residual bytes trailing.
        using var doc = TomlDocument.Parse("a = { b = 1 }\n");

        Assert.True(doc["a"].Remove("b"));
        doc["a"]["k"] = 1L;

        Assert.Equal("a = { k = 1  }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(1L, (long)doc["a"]["k"]);
    }

    [Fact]
    public void AppendAfterTrailingCommentLine_GoesBeforeComment()
    {
        // TOML 1.1 multi-line inline table with a standalone comment: the new member must
        // land before the comment text, not inside it.
        using var doc = TomlDocument.Parse("a = { b = 1 # note\n}\n");

        doc["a"]["c"] = 2L;

        Assert.Equal("a = { b = 1, c = 2 # note\n}\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(2L, (long)doc["a"]["c"]);
    }

    [Fact]
    public void AppendToStringMember_CommaInsideLiteralDoesNotConfusePlacement()
    {
        using var doc = TomlDocument.Parse("a = { b = \"x, }\" }\n");

        doc["a"]["c"] = 2L;

        Assert.Equal("a = { b = \"x, }\", c = 2 }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(2L, (long)doc["a"]["c"]);
    }

    [Fact]
    public void SetFloat_AcceptsFloatWithDoubleSemantics()
    {
        using var doc = TomlDocument.Parse("a = 0\n");

        doc.Set(1.5f, "a");
        doc["f"] = 2.5f;
        doc["arr"].SetArray(1.5f, 2.5f);

        Assert.Equal(1.5, doc.Get<double>("a"), 5);
        Assert.Equal(2.5, doc.Get<double>("f"), 5);
        Assert.Equal(1.5, doc["arr"][0].Get<double>(), 5);
    }

    [Fact]
    public void RemoveLastMemberAfterDeepDottedPrefix_MaxDepthBeyondDefault_UsesTheImmediatePredecessor()
    {
        // C-review F-2 nail: with MaxDepth raised past the default, a 65-segment shared
        // dotted prefix puts the true predecessor's leaf span at walk depth 65 — one
        // past the old hard cap of 64. The truncated walk fell back to the FIRST
        // entry's comma, so deleting "k" silently swallowed the whole v2 entry and the
        // candidate still reparsed clean. The walk now descends as deep as any parsed
        // document can be, so v2 must survive byte-for-byte.
        var prefix = Enumerable.Range(1, 65).Select(i => $"p{i}").ToArray();
        string dotted = string.Join(".", prefix);
        using var doc = TomlDocument.Parse(
            $"a = {{ {dotted}.v1 = 1, {dotted}.v2 = 2, k = 3 }}\n",
            new TomlParseOptions { MaxDepth = 80 });

        Assert.True(doc["a"].Remove("k"));

        Assert.Equal($"a = {{ {dotted}.v1 = 1, {dotted}.v2 = 2 }}\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.False(doc["a"].ContainsKey("k"));

        var leafTable = doc["a"];
        foreach (string segment in prefix)
        {
            leafTable = leafTable[segment];
        }
        Assert.True(leafTable.ContainsKey("v1"));
        Assert.True(leafTable.ContainsKey("v2"));
        Assert.Equal(1L, (long)leafTable["v1"]);
        Assert.Equal(2L, (long)leafTable["v2"]);
    }

    [Fact]
    public void RemoveOnlyMemberInsideNestedInlineTable_LeavesEmptyInnerBraces()
    {
        // F-5: the sole member of a NESTED inline table removes through the inner
        // brace-interior interval, so both inner gaps stay and the emptied braces
        // remain as residual trivia (the same only-member rule as the top level).
        using var doc = TomlDocument.Parse("a = { b = { c = 1 } }\n");
        int version = doc.Version;

        Assert.True(doc["a"]["b"].Remove("c"));

        Assert.Equal("a = { b = {  } }\n", TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.False(doc["a"]["b"].ContainsKey("c"));
        Assert.Equal(version + 1, doc.Version);
    }
}
