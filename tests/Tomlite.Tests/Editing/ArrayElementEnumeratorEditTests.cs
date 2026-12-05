using Tomlite;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Regression tests for <see cref="ArrayElementEnumerator"/>'s sibling-cursor re-location
/// after an edit commits a new document baseline (Version bump). "Just re-located" and
/// "continuing" MoveNext calls share one cursor catch-up path: the cursor is re-derived
/// from FirstChildId on re-location and wound to the resume index inside MoveNext, so a
/// re-located cursor is never advanced twice for the same element (which would push the
/// defensive "sibling chain shorter than count" gate into a false-negative — e.g. a
/// single-element array reporting an empty enumeration after an edit).
/// </summary>
public class ArrayElementEnumeratorEditTests
{
    // ------------------------------------------------------------------
    // ① Single-element array: an edit (Version bump) followed by a fresh
    //    from-the-start enumeration must yield exactly one element.
    // ------------------------------------------------------------------

    [Fact]
    public void SingleElementArray_AfterEdit_FromStart_YieldsExactlyOneElement()
    {
        using var doc = TomlDocument.Parse("a = [7]\n");
        Assert.Equal(1, doc["a"].Count);

        int versionBefore = doc.Version;
        doc["b"] = 1L; // any edit: commits a new baseline and bumps Version
        Assert.True(doc.Version > versionBefore);

        var listed = new List<int>();
        foreach (var e in doc["a"].Elements)
        {
            listed.Add(e.Get<int>());
        }

        Assert.Equal(new[] { 7 }, listed);
    }

    [Fact]
    public void SingleElementArray_EditBetweenEnumerations_YieldsExactlyOneElementEachTime()
    {
        using var doc = TomlDocument.Parse("a = [7]\n");

        var first = new List<int>();
        foreach (var e in doc["a"].Elements)
        {
            first.Add(e.Get<int>());
        }
        Assert.Equal(new[] { 7 }, first);

        doc["b"] = 1L; // edit between two full enumerations

        var second = new List<int>();
        foreach (var e in doc["a"].Elements)
        {
            second.Add(e.Get<int>());
        }
        Assert.Equal(new[] { 7 }, second);
    }

    [Fact]
    public void SingleElementArrayOfTables_AfterEdit_FromStart_YieldsExactlyOneElement()
    {
        using var doc = TomlDocument.Parse("[[s]]\nk = 1\n");
        Assert.Equal(1, doc["s"].Count);

        doc["b"] = 1L;

        var listed = new List<int>();
        foreach (var e in doc["s"].Elements)
        {
            listed.Add(e["k"].Get<int>());
        }

        Assert.Equal(new[] { 1 }, listed);
    }

    // ------------------------------------------------------------------
    // ② Mid-enumeration edit: continuing the enumeration after the Version
    //    bump outputs the remaining elements, in order (resume-at-index
    //    semantics unchanged).
    // ------------------------------------------------------------------

    [Fact]
    public void MidEnumerationEdit_Elsewhere_ContinuesWithAllRemainingElements()
    {
        using var doc = TomlDocument.Parse("a = [1, 2, 3, 4]\n");

        var listed = new List<int>();
        foreach (var e in doc["a"].Elements)
        {
            listed.Add(e.Get<int>());
            if (listed.Count == 2)
            {
                doc["b"] = 1L; // edit mid-enumeration (array untouched)
            }
        }

        Assert.Equal(new[] { 1, 2, 3, 4 }, listed);
    }

    [Fact]
    public void MidEnumerationEdit_AoT_ContinuesWithAllRemainingElements()
    {
        using var doc = TomlDocument.Parse("[[s]]\nk = 1\n\n[[s]]\nk = 2\n\n[[s]]\nk = 3\n");

        var listed = new List<int>();
        foreach (var e in doc["s"].Elements)
        {
            listed.Add(e["k"].Get<int>());
            if (listed.Count == 1)
            {
                doc["b"] = 1L;
            }
        }

        Assert.Equal(new[] { 1, 2, 3 }, listed);
    }

    [Fact]
    public void MidEnumerationArrayReplacement_ResumesAtSameIndexInNewBaseline()
    {
        using var doc = TomlDocument.Parse("a = [1, 2]\n");

        var listed = new List<int>();
        long[] replacement = { 9L, 8L, 7L };
        foreach (var e in doc["a"].Elements)
        {
            listed.Add(e.Get<int>());
            if (listed.Count == 1)
            {
                doc["a"].SetArray(replacement);
            }
        }

        // Element 0 came from the old baseline; the continuation resumes at
        // index 1 of the new baseline and yields the rest in order.
        Assert.Equal(new[] { 1, 8, 7 }, listed);
    }

    [Fact]
    public void MidEnumerationShrink_StopsAtNewCount()
    {
        using var doc = TomlDocument.Parse("a = [1, 2, 3]\n");

        var listed = new List<int>();
        long[] replacement = { 9L };
        foreach (var e in doc["a"].Elements)
        {
            listed.Add(e.Get<int>());
            if (listed.Count == 1)
            {
                doc["a"].SetArray(replacement);
            }
        }

        // Resume index 1 is past the new count: enumeration ends.
        Assert.Equal(new[] { 1 }, listed);
    }

    // ------------------------------------------------------------------
    // ③ Unedited multi-element enumeration regression: full sequence in
    //    source order, no early exit, no duplicates.
    // ------------------------------------------------------------------

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(64)]
    [InlineData(65)]
    public void UneditedEnumeration_YieldsAllElementsInSourceOrder(int count)
    {
        string text = "a = [" + string.Join(", ", Enumerable.Range(0, count)) + "]\n";
        using var doc = TomlDocument.Parse(text);

        int versionBefore = doc.Version;
        var listed = new List<int>();
        foreach (var e in doc["a"].Elements)
        {
            listed.Add(e.Get<int>());
        }

        Assert.Equal(Enumerable.Range(0, count), listed);
        Assert.Equal(versionBefore, doc.Version); // enumeration must not commit anything
    }
}
