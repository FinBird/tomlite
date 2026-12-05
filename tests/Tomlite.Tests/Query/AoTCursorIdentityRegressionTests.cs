using Tomlite;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Array-of-tables cursor identity regressions.
///
/// AppendTable placement: the emitted [[header]] follows flat dotted-key semantics and
/// can only land in the container's newest element. A cursor with internal index steps
/// (<c>doc["outer"][0]["inner"]</c>) addressing a different element must be rejected
/// instead of silently appending into (or creating the container inside) the newest
/// element; when the indexed element IS the newest one the append proceeds.
///
/// Pending identity under ancestor growth: after a pending AppendTable commits, a later
/// append to an ANCESTOR array of tables changes which element the flat key walk
/// descends into. The old cursor (and child cursors captured from it) keep reading the
/// element they committed — even when the new element grows a same-named container whose
/// elements sit at the same indexes with the same keys (no cross-read, no Missing).
/// </summary>
public class AoTCursorIdentityRegressionTests
{
    // ==================================================================
    // AppendTable on indexed cursors: reject mismatch, allow exact-last
    // ==================================================================

    [Fact]
    public void AppendTable_IndexedCursorToNonLastElement_Throws()
    {
        const string input = "[[outer]]\n[[outer.inner]]\nv = 1\n[[outer]]\n[[outer.inner]]\nv = 2\n";
        using var doc = TomlDocument.Parse(input);

        // The header append would land in outer[1].inner while the cursor addresses
        // outer[0].inner: reject instead of silently misplacing the element.
        var ex = Assert.Throws<TomlUnsupportedEditException>(
            () => doc["outer"][0]["inner"].AppendTable());

        Assert.Contains("outer[0].inner", ex.Message);

        // No partial state: nothing staged, nothing committed.
        Assert.Equal(input, TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(1, doc.Version);
    }

    [Fact]
    public void AppendTable_IndexedCursorCreationSiteMismatch_Throws()
    {
        // inner exists only under element 0; inner2 is missing everywhere. The flat
        // semantics would CREATE [[outer.inner2]] inside element 1 — a different
        // creation site than the cursor's element 0.
        const string input = "[[outer]]\n[[outer.inner]]\nv = 1\n[[outer]]\nname = \"second\"\n";
        using var doc = TomlDocument.Parse(input);

        Assert.Throws<TomlUnsupportedEditException>(() => doc["outer"][0]["inner2"].AppendTable());

        Assert.Equal(input, TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void AppendTable_IndexedCursorToLastElement_AppendsThere()
    {
        using var doc = TomlDocument.Parse(
            "[[outer]]\n[[outer.inner]]\nv = 1\n[[outer]]\n[[outer.inner]]\nv = 2\n");

        var appended = doc["outer"][1]["inner"].AppendTable();
        appended["k"] = "added";
        _ = doc.Root.Count; // flush

        // The indexed target IS the newest element: the two semantics agree, the
        // append proceeds and lands in outer[1].inner.
        Assert.Equal(2, doc["outer"][1]["inner"].Count);
        Assert.Equal("added", doc["outer"][1]["inner"][^1]["k"].Get<string>());
        Assert.Equal("added", appended["k"].Get<string>());

        // Element 0's inner is untouched (still exactly its original element).
        Assert.Equal(1, doc["outer"][0]["inner"].Count);
        Assert.Equal(1L, doc["outer"][0]["inner"][0]["v"].Get<long>());
    }

    [Fact]
    public void AppendTable_TrailingIndexCursor_AppendsToTheContainer()
    {
        using var doc = TomlDocument.Parse("[[outer]]\nv = 1\n[[outer]]\nv = 2\n");

        // A trailing index step means "the container itself": the append goes to
        // [[outer]] regardless of which element the cursor points at.
        var appended = doc["outer"][0].AppendTable();
        appended["v"] = 3L;
        _ = doc.Root.Count;

        Assert.Equal(3, doc["outer"].Count);
        Assert.Equal(3L, doc["outer"][2]["v"].Get<long>());
        Assert.Equal(1L, doc["outer"][0]["v"].Get<long>());
        Assert.Equal(2L, doc["outer"][1]["v"].Get<long>());
    }

    [Fact]
    public void AppendTable_KeyPathDescendsIntoNewestElement_TomlSemantics()
    {
        // Pure key path: dotted-key semantics address the newest element. The fix
        // must not change this landing (the container is CREATED inside element 1,
        // which has no inner of its own).
        using var doc = TomlDocument.Parse(
            "[[outer]]\n[[outer.inner]]\nv = 1\n[[outer]]\nname = \"second\"\n");

        var appended = doc["outer"]["inner"].AppendTable();
        appended["v"] = 5L;
        _ = doc.Root.Count;

        Assert.Equal(1, doc["outer"][1]["inner"].Count);
        Assert.Equal(5L, doc["outer"][1]["inner"][0]["v"].Get<long>());
        Assert.Equal(5L, appended["v"].Get<long>());

        Assert.Equal(1, doc["outer"][0]["inner"].Count);
        Assert.Equal(1L, doc["outer"][0]["inner"][0]["v"].Get<long>());
    }

    [Fact]
    public void AppendTable_PlainNestedKeyPath_Unaffected()
    {
        // No arrays of tables anywhere: the indexed-cursor check never fires and the
        // append keeps auto-creating the missing nested container.
        using var doc = TomlDocument.Parse("[a]\nx = 1\n");

        var element = doc["a"]["b"]["c"].AppendTable();
        element["k"] = "v";
        _ = doc.Root.Count;

        Assert.Equal(1, doc["a"]["b"]["c"].Count);
        Assert.Equal("v", doc["a"]["b"]["c"][0]["k"].Get<string>());
        Assert.Equal(1L, doc["a"]["x"].Get<long>());
    }

    // ==================================================================
    // Pending identity: ancestor arrays of tables grow after the commit
    // ==================================================================

    [Fact]
    public void PendingElement_KeepsIdentity_AfterAncestorAppendWithSameIndexTraps()
    {
        // The trap: after the old cursor commits, the ANCESTOR (outer) grows a new
        // element, and that element's inner receives elements at the SAME indexes
        // with the SAME key ("k") but different values. The flat container walk
        // would descend into the new element and cross-read its "trap2".
        using var doc = TomlDocument.Parse("[[outer]]\n[[outer.inner]]\nx = 1\n");

        var committed = doc["outer"]["inner"].AppendTable();
        var captured = committed["k"]; // child cursor captured before the flush
        committed["k"] = "v";
        _ = doc.Root.Count; // outer[0].inner gains the committed element (index 1)

        // Ancestor growth: outer's newest element becomes the flat landing.
        doc["outer"].AppendTable();
        _ = doc.Root.Count;

        var trap1 = doc["outer"]["inner"].AppendTable();
        trap1["k"] = "trap1";
        _ = doc.Root.Count;
        var trap2 = doc["outer"]["inner"].AppendTable();
        trap2["k"] = "trap2";
        _ = doc.Root.Count;

        // The old cursor reads ITS element (outer[0].inner[1]), not the trap element
        // at the same index of the drifted container (outer[1].inner[1]).
        Assert.True(committed.Exists);
        Assert.Equal("v", committed["k"].Get<string>());
        Assert.Equal("v", captured.Get<string>());
        Assert.Equal(1, committed.Count);
        Assert.Equal(2, doc["outer"][0]["inner"].Count);

        // The traps exist exactly where the flat semantics put them, and the newer
        // pending cursors address their own elements too.
        Assert.Equal(2, doc["outer"].Count);
        Assert.Equal(2, doc["outer"][1]["inner"].Count);
        Assert.Equal("trap1", trap1["k"].Get<string>());
        Assert.Equal("trap2", trap2["k"].Get<string>());
        Assert.Equal("trap2", doc["outer"][1]["inner"][1]["k"].Get<string>());
    }

    [Fact]
    public void PendingElement_KeepsIdentity_WhenNewAncestorElementLacksTheContainer()
    {
        // The new ancestor element has NO inner at all: the flat walk dies at the
        // "inner" step, which must not turn the old cursor into Missing.
        using var doc = TomlDocument.Parse("[[outer]]\n[[outer.inner]]\nx = 1\n");

        var committed = doc["outer"]["inner"].AppendTable();
        committed["k"] = "v";
        _ = doc.Root.Count;

        doc["outer"].AppendTable();
        _ = doc.Root.Count;

        Assert.True(committed.Exists);
        Assert.Equal(TomlKind.Table, committed.Kind);
        Assert.Equal("v", committed["k"].Get<string>());
        Assert.Equal(2, doc["outer"].Count);
        Assert.False(doc["outer"][1].ContainsKey("inner"));
    }

    // ==================================================================
    // Derived cursors: enumerators and index steps must carry the pending
    // element, or the marker in their path degrades to an out-of-range
    // index lookup and the cursor resolves as Missing.
    // ==================================================================

    [Fact]
    public void CommittedPending_EntriesChildrenResolveTheElement()
    {
        using var doc = TomlDocument.Parse("[[outer]]\n[[outer.inner]]\nx = 1\n");

        var element = doc["outer"]["inner"].AppendTable();
        element["k"] = "v";
        _ = doc.Root.Count; // commit

        int seen = 0;
        foreach (var property in element.Entries)
        {
            Assert.Equal("k", property.Key);
            Assert.True(property.Value.Exists);
            Assert.Equal("v", property.Value.Get<string>());
            seen++;
        }
        Assert.Equal(1, seen);
    }

    [Fact]
    public void CommittedPending_IndexedArrayElementsResolveTheElement()
    {
        using var doc = TomlDocument.Parse("[[outer]]\n[[outer.inner]]\nx = 1\n");

        var element = doc["outer"]["inner"].AppendTable();
        element["ports"].SetArray(1L, 2L);
        _ = doc.Root.Count; // commit

        // "ports" resolves through the marker; the [0]/[1] index steps and the
        // element enumerator must keep carrying the pending element instead of
        // resolving the -1 marker out of range.
        Assert.True(element["ports"][0].Exists);
        Assert.True(element["ports"][1].Exists);
        Assert.Equal(1L, element["ports"][0].Get<long>());
        Assert.Equal(2L, element["ports"][1].Get<long>());

        long sum = 0;
        int count = 0;
        foreach (var port in element["ports"].Elements)
        {
            sum += port.Get<long>();
            count++;
        }
        Assert.Equal(3L, sum);
        Assert.Equal(2, count);
    }

    // ==================================================================
    // Element-cursor Remove boundaries: a header target throws without a
    // partial commit, and missing keys (or keyed removes on scalar element
    // cursors) return false — never an exception, never a version bump.
    // ==================================================================

    [Fact]
    public void Remove_SubTableHeaderOnElementCursor_ThrowsWithoutPartialCommit()
    {
        // [servers.sub] is a header-defined table inside element 0. The element cursor
        // anchors the removal there and rejects the header. The second element makes
        // the anchoring observable: a regression that degrades to the flat key path
        // would descend into the NEWEST element (1), find no "sub" there and return
        // false instead of throwing.
        const string input = "[[servers]]\nhost = \"a\"\n\n[servers.sub]\nflag = true\n\n[[servers]]\nhost = \"b\"\n";
        using var doc = TomlDocument.Parse(input);

        var ex = Assert.Throws<TomlUnsupportedEditException>(() => doc["servers"][0].Remove("sub"));
        Assert.Contains("removing table headers is not supported", ex.Message);

        Assert.Equal(input, TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(1, doc.Version);
    }

    [Fact]
    public void Remove_MissingKeyOnElementCursor_ReturnsFalseWithoutCommit()
    {
        const string input = "[[servers]]\nhost = \"a\"\n";
        using var doc = TomlDocument.Parse(input);

        Assert.True(doc["servers"][0].ContainsKey("host"));  // the cursor resolves the element
        Assert.False(doc["servers"][0].Remove("nope"));      // missing key: false, not a throw

        Assert.Equal(input, TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(1, doc.Version);
    }

    [Fact]
    public void Remove_KeyOnSubSpanScalarElementCursor_ReturnsFalseWithoutException()
    {
        // arr[0][0] resolves to a scalar inside a nested array — a value location
        // with no keyed children. A keyed remove on that cursor must fail the child
        // lookup and return false rather than throwing.
        const string input = "arr = [[1, 2], [3, 4]]\n";
        using var doc = TomlDocument.Parse(input);

        Assert.Equal(1L, doc["arr"][0][0].Get<long>());      // the cursor resolves the scalar
        Assert.False(doc["arr"][0][0].Remove("k"));

        Assert.Equal(input, TestUtil.Str(doc.ToUtf8Bytes()));
        Assert.Equal(1, doc.Version);
    }
}
