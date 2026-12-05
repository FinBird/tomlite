using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Pins the trusted-decode contract after edits (R4). Editing is a full re-parse
/// (Edit → TomlPatchWriter.Apply → TomlParser.TryParse → CommitNewBaseline), so a
/// post-edit baseline is validated exactly like the initial one: string reads may take
/// the trusted (validation-skipping) decode path via
/// <c>TomlDocument.IsBaselineValidated</c>. Before the fix, reads fell back to the
/// fully-validating decode whenever <c>Version != 1</c>; these tests prove that every
/// string shape decodes correctly through a re-parsed baseline, including stale
/// cursors captured before the edit and the <c>TomlDocument.Create()</c> (Version 2)
/// path.
/// </summary>
public class TrustedDecodeAfterEditTests
{
    // ------------------------------------------------------------------
    // ① Get<string> after an edit, across every string token shape
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("\"plain\"", "plain")]                    // basic, escape-free
    [InlineData("\"\"", "")]                              // empty string
    [InlineData("\"with\\\"quote\\ttab\"", "with\"quote\ttab")] // escaped basic
    [InlineData("\"\"\"line1\nline2\\u0041\"\"\"", "line1\nline2A")] // multiline basic with \n + \u escapes
    [InlineData("'''multi\nline '''", "multi\nline ")]    // multiline literal
    [InlineData("'''\\raw\\ '''", "\\raw\\ ")]            // literal keeps backslashes verbatim
    public void GetString_AfterEdit_DecodesEveryStringShape(string token, string expected)
    {
        using var doc = TomlDocument.Parse("a = 0\nb = " + token + "\n");
        Assert.Equal(1, doc.Version);

        doc["a"] = 1L; // edit → new baseline, Version 2
        Assert.Equal(2, doc.Version);

        Assert.Equal(expected, doc["b"].Get<string>());
    }

    [Fact]
    public void GetString_AfterEdit_ReadsThroughFreshAndStaleCursors()
    {
        using var doc = TomlDocument.Parse("s = '''old\nmultiline'''\n");
        var staleCursor = doc["s"]; // captured before the edit

        doc["n"] = 1L;

        Assert.Equal("old\nmultiline", staleCursor.Get<string>());
        Assert.Equal("old\nmultiline", doc["s"].Get<string>());
    }

    // ------------------------------------------------------------------
    // ② TomlDocument.Create() → EnsureSection → assign string → Get:
    //    the committed baseline comes from a full re-parse at Version 2.
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("basic", "basic")]
    [InlineData("", "")]
    [InlineData("esc\tq\"ute", "esc\tq\"ute")]
    public void CreateEnsureSectionAssignString_GetDecodesViaReparsedBaseline(string assigned, string expected)
    {
        using var doc = TomlDocument.Create();
        Assert.Equal(1, doc.Version);

        doc.EnsureTable("app"); var section = doc["app"];
        section["name"] = assigned;

        // EnsureTable commits once (Version 2), the assignment commits again (Version 3):
        // every baseline past the initial Create() one is a full re-parse.
        Assert.True(doc.Version >= 2, $"expected a re-parsed baseline, got Version {doc.Version}");
        Assert.Equal(expected, doc["app"]["name"].Get<string>());
        Assert.Equal(expected, section["name"].Get<string>());
    }

    // ------------------------------------------------------------------
    // ③ Old cursor + edit: string reads re-resolve onto the new baseline.
    // ------------------------------------------------------------------

    [Fact]
    public void OldCursorStringReads_AfterReplaceEdit_ReflectNewValue()
    {
        using var doc = TomlDocument.Parse("m = '''keep\nme'''\nv = \"old\"\n");
        var keepCursor = doc["m"];
        var replaceCursor = doc["v"];

        doc["v"] = "new"; // edit commits a new baseline

        Assert.Equal("keep\nme", keepCursor.Get<string>());
        Assert.Equal("new", replaceCursor.Get<string>());
        Assert.Equal("new", doc["v"].Get<string>());
    }

    [Fact]
    public void MultipleEditsInSequence_KeepDecodingStrings()
    {
        using var doc = TomlDocument.Parse("s = \"v1\"\n");
        var cursor = doc["s"];

        doc["s"] = "v2";
        Assert.Equal("v2", cursor.Get<string>());

        doc["other"] = 1L;
        Assert.Equal("v2", doc["s"].Get<string>());

        doc["s"] = "v3";
        Assert.Equal("v3", doc["s"].Get<string>());
    }

    // ------------------------------------------------------------------
    // A3 guard tests: run/override derivation after edit commits
    // (R3 A3 — editing = full re-parse is the prerequisite contract for the
    // PureScalarRun "consecutive handle = same run" derivation).
    // ------------------------------------------------------------------

    /// <summary>
    /// ① Mixed array (scalar elements interleaved with structural nodes) after an edit
    /// commit: every element reads and enumerates correctly through the sparse
    /// ScalarSiblingOverrides path.
    /// </summary>
    [Fact]
    public void MixedArray_AfterEdit_FullReadAndEnumerationViaOverrides()
    {
        using var doc = TomlDocument.Parse("a = [1, {v = 2}, \"x\", true, [3], 5]\n");
        Assert.True((doc.ParseResult.ScalarSiblingOverrides?.Count ?? 0) > 0,
            "precondition: the source array uses the sibling-override path");

        doc["note"] = "edited"; // any edit → full re-parse
        Assert.Equal(2, doc.Version);

        var array = doc["a"];
        Assert.True((doc.ParseResult.ScalarSiblingOverrides?.Count ?? 0) > 0,
            "re-parsed baseline must still populate sibling overrides");
        Assert.Equal(6, array.Count);
        Assert.Equal(1, array[0].Get<long>());
        Assert.Equal(2, array[1]["v"].Get<long>());
        Assert.Equal("x", array[2].Get<string>());
        Assert.True(array[3].Get<bool>());
        Assert.Equal(3, array[4][0].Get<long>());
        Assert.Equal(5, array[5].Get<long>());

        var enumerated = new List<string>();
        foreach (var e in array.Elements)
        {
            enumerated.Add(e.Kind switch
            {
                TomlKind.Integer => e.Get<long>().ToString(),
                TomlKind.String => e.Get<string>(),
                TomlKind.Boolean => e.Get<bool>().ToString(),
                TomlKind.InlineTable => e["v"].Get<long>().ToString(),
                TomlKind.Array => e[0].Get<long>().ToString(),
                _ => throw new InvalidOperationException($"unexpected kind {e.Kind}"),
            });
        }
        Assert.Equal(new[] { "1", "2", "x", "True", "3", "5" }, enumerated);
    }

    /// <summary>①b Replacing a middle array element with a string keeps the rest intact.</summary>
    [Fact]
    public void ReplaceMiddleElementWithString_AfterEdit_AllValuesCorrect()
    {
        using var doc = TomlDocument.Parse("a = [1, 2, 3, 4, 5]\n");

        doc["a"][2] = "middle";

        Assert.Equal(5, doc["a"].Count);
        Assert.Equal(1, doc["a"][0].Get<long>());
        Assert.Equal(2, doc["a"][1].Get<long>());
        Assert.Equal("middle", doc["a"][2].Get<string>());
        Assert.Equal(4, doc["a"][3].Get<long>());
        Assert.Equal(5, doc["a"][4].Get<long>());

        var enumerated = new List<string>();
        foreach (var e in doc["a"].Elements)
        {
            enumerated.Add(e.Kind switch
            {
                TomlKind.Integer => e.Get<long>().ToString(),
                TomlKind.String => e.Get<string>(),
                _ => throw new InvalidOperationException($"unexpected kind {e.Kind}"),
            });
        }
        Assert.Equal(new[] { "1", "2", "middle", "4", "5" }, enumerated);
    }

    /// <summary>
    /// ② A >64-element non-contiguous array after an edit: checkpoint-backed ElementAt
    /// (indexer) and Elements enumeration agree over the whole range.
    /// </summary>
    [Fact]
    public void LargeNonContiguousArray_AfterEdit_CheckpointedAccessAndEnumerationAllCorrect()
    {
        const int count = 100;
        string text = "a = [" + string.Join(',', Enumerable.Range(0, count)
            .Select(i => i % 3 == 0 ? $"{{v={i}}}" : i.ToString())) + "]\n";
        using var doc = TomlDocument.Parse(text);

        var array = doc["a"];
        var index = doc.ParseResult.Arrays![array.ResolveNodeId()];
        Assert.True(index.Checkpoints is not null, "precondition: checkpoints required for >64 non-contiguous");

        doc["b"] = 1L; // edit → full re-parse

        var indexAfter = doc.ParseResult.Arrays![doc["a"].ResolveNodeId()];
        Assert.True(indexAfter.Checkpoints is not null);
        Assert.Equal(count, indexAfter.Count);

        for (int i = 0; i < count; i++)
        {
            long expected = i % 3 == 0 ? doc["a"][i]["v"].Get<long>() : doc["a"][i].Get<long>();
            Assert.Equal(i, expected);
        }

        int enumerated = 0;
        foreach (var e in doc["a"].Elements)
        {
            long value = enumerated % 3 == 0 ? e["v"].Get<long>() : e.Get<long>();
            Assert.Equal(enumerated, value);
            enumerated++;
        }
        Assert.Equal(count, enumerated);
    }

    /// <summary>
    /// ③ After an edit commit, untouched neighbor elements keep their values and every
    /// scalar element still reports the owning array via ScalarParentId.
    /// </summary>
    [Fact]
    public void AfterEdit_NeighborValuesUnchanged_AndScalarParentIdPointsAtArray()
    {
        using var doc = TomlDocument.Parse("a = [10, 20, 30, 40, 50]\n");
        int arrayId = doc["a"].ResolveNodeId();

        doc["a"][2] = "replaced";

        Assert.Equal(arrayId, doc["a"].ResolveNodeId());
        Assert.Equal(10, doc["a"][0].Get<long>());
        Assert.Equal(20, doc["a"][1].Get<long>());
        Assert.Equal(40, doc["a"][3].Get<long>());
        Assert.Equal(50, doc["a"][4].Get<long>());

        for (int i = 0; i < 5; i++)
        {
            int id = doc["a"][i].ResolveNodeId();
            Assert.True(id >= ScalarArrayEntry.HandleFlag, $"element {i} must be a compact scalar handle");
            Assert.Equal(arrayId, doc.ParseResult.ScalarParentId(id - ScalarArrayEntry.HandleFlag));
        }
    }
}
