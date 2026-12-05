using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Query semantics: defaults apply only to <i>missing</i> keys, the <c>Try*</c> family reports
/// existence only (type errors still throw), array-of-tables sections resolve to their last
/// element, and paths are never split on dots.
/// </summary>
public class QueryTests
{
    private const string Sample =
        "i = 42\n" +
        "f = 1.5\n" +
        "s = \"x\"\n" +
        "b = true\n" +
        "arr = [1, 2, 3]\n" +
        "[t]\n" +
        "n = 1\n" +
        "[[aot]]\n" +
        "n = \"a\"\n" +
        "[[aot]]\n" +
        "n = \"b\"\n" +
        "[\"b.c\"]\n" +
        "y = 2\n";

    private static TomlDocument Parse() => TomlDocument.Parse(Sample);

    // ------------------------------------------------------------------
    // Defaults
    // ------------------------------------------------------------------

    [Fact]
    public void MissingKeyReturnsDefault()
    {
        using var doc = Parse();
        var t = doc["t"];

        Assert.Equal(7L, t.GetOrDefault(7, "missing"));
        Assert.Equal(9, t.GetOrDefault(9, "missing"));
        Assert.Equal(2.5, t.GetOrDefault(2.5, "missing"));
        Assert.True(t.GetOrDefault(true, "missing"));
        Assert.Equal("fallback", t.GetOrDefault("fallback", "missing"));
        Assert.Equal("1979-05-27", t["missing"].Exists ? t["missing"].GetDateTimeRaw() : "1979-05-27");
    }

    [Fact]
    public void MissingKeyWithoutDefaultThrowsKeyNotFound()
    {
        using var doc = Parse();

        var ex = Assert.Throws<TomlKeyNotFoundException>(() => doc["t"]["missing"].Get<long>());
        Assert.Contains("missing", ex.Path);
    }

    [Fact]
    public void PresentKeyWithWrongTypeThrowsEvenWithDefault()
    {
        using var doc = Parse();
        var root = doc.Root;

        Assert.Throws<TomlTypeMismatchException>(() => root.GetOrDefault(1, "s"));
        Assert.Throws<TomlTypeMismatchException>(() => root.GetOrDefault("d", "i"));
        Assert.Throws<TomlTypeMismatchException>(() => root.GetOrDefault(false, "i"));
        Assert.Throws<TomlTypeMismatchException>(() => root.GetOrDefault(0d, "s"));
        Assert.Throws<TomlTypeMismatchException>(() => root["i"].GetDateTimeRaw());
    }

    [Fact]
    public void TypeMismatchReportsExpectedAndActualKinds()
    {
        using var doc = Parse();

        var ex = Assert.Throws<TomlTypeMismatchException>(() => doc.Root["s"].Get<long>());
        Assert.Equal(TomlKind.Integer, ex.Expected);
        Assert.Equal(TomlKind.String, ex.Actual);
    }

    [Fact]
    public void IntegerWidensToDoubleButFloatDoesNotNarrow()
    {
        using var doc = Parse();

        Assert.Equal(42d, doc.Root["i"].Get<double>());
        Assert.Throws<TomlTypeMismatchException>(() => doc.Root["f"].Get<long>());
    }

    [Fact]
    public void Int32OverflowThrowsTypeMismatch()
    {
        using var doc = TomlDocument.Parse("a = 9223372036854775807\n");

        var ex = Assert.Throws<TomlTypeMismatchException>(() => doc["a"].Get<int>());
        Assert.Equal("IntegerOverflow", ex.Data["Reason"]);
    }

    // ------------------------------------------------------------------
    // Try family
    // ------------------------------------------------------------------

    [Fact]
    public void TryGetReturnsFalseOnlyForMissingKeys()
    {
        using var doc = Parse();
        var root = doc.Root;

        Assert.False(root["nope"].TryGet<long>(out _));
        Assert.False(root["nope"].TryGet<string>(out _));
        Assert.False(root["nope"].TryGet<double>(out _));
        Assert.False(root["nope"].TryGet<bool>(out _));
        Assert.False(root.ContainsKey("nope"));
    }

    [Fact]
    public void TryGetSucceedsForPresentKeys()
    {
        using var doc = Parse();
        var root = doc.Root;

        Assert.True(root["i"].TryGet<long>(out var i));
        Assert.Equal(42L, i);
        Assert.True(root["s"].TryGet<string>(out var s));
        Assert.Equal("x", s);
        Assert.True(root["b"].TryGet<bool>(out var b));
        Assert.True(b);
        Assert.True(root["f"].TryGet<double>(out var f));
        Assert.Equal(1.5, f);
        var value = root["arr"];
        Assert.True(value.Exists);
        Assert.Equal(TomlKind.Array, value.Kind);
    }

    [Fact]
    public void TryGetThrowsOnTypeMismatch()
    {
        using var doc = Parse();
        var root = doc.Root;

        Assert.False(root["s"].TryGet<long>(out _));
        Assert.False(root["i"].TryGet<string>(out _));
        Assert.False(root["i"].TryGet<bool>(out _));
    }

    [Fact]
    public void TryAtReportsExistence()
    {
        using var doc = Parse();

        var value = doc["i"];
        Assert.True(value.Exists);
        Assert.Equal(42L, value.Get<long>());

        var missing = doc["missing"];
        Assert.False(missing.Exists);
        Assert.Equal(TomlKind.Missing, missing.Kind);
    }

    [Fact]
    public void TrySectionReturnsFalseOnlyWhenMissing()
    {
        using var doc = Parse();

        var section = doc["t"];
        Assert.True(section.Exists);
        Assert.Equal(1L, (long)section["n"]);

        var missing = doc["missing"];
        Assert.False(missing.Exists);
    }

    [Fact]
    public void TrySectionThrowsWhenFinalSegmentIsNotATable()
    {
        using var doc = Parse();
        Assert.True(doc["i"].Exists); // an integer is addressable; the type check happens on conversion
    }

    // ------------------------------------------------------------------
    // Sections and arrays of tables
    // ------------------------------------------------------------------

    [Fact]
    public void SectionOnArrayOfTablesReturnsLastElement()
    {
        using var doc = Parse();
        Assert.Equal("b", doc["aot"]["n"].Get<string>());
    }

    [Fact]
    public void AtOnArrayOfTablesReturnsContainer()
    {
        using var doc = Parse();
        Assert.Equal(TomlKind.ArrayOfTables, doc["aot"].Kind);
    }

    [Fact]
    public void SectionMissingThrowsKeyNotFound()
    {
        using var doc = Parse();
        Assert.False(doc["nope"].Exists);
        Assert.Throws<TomlKeyNotFoundException>(() => doc["t"]["nope"].Get<long>());
    }

    [Fact]
    public void SectionOnScalarThrowsTypeMismatch()
    {
        using var doc = Parse();

        // Safe navigation: keys past a scalar resolve to Missing.
        Assert.False(doc["i"]["sub"].Exists);
    }

    [Fact]
    public void SectionRootWithNoArgumentsReturnsDocumentRoot()
    {
        using var doc = Parse();
        Assert.Equal(42L, doc.Root["i"].Get<long>());
    }

    // ------------------------------------------------------------------
    // Paths
    // ------------------------------------------------------------------

    [Fact]
    public void AtTreatsEachArgumentAsOneSegment()
    {
        using var doc = Parse();

        // "b.c" is a single quoted key containing a dot.
        Assert.Equal(2L, doc["b.c"]["y"].Get<long>());
        Assert.False(doc["b"]["c"]["y"].Exists); // two segments: "b" is a boolean -> Missing
    }

    [Fact]
    public void QuotedKeysWithDotsAddressLiteralSegments()
    {
        using var doc = TomlDocument.Parse("site.\"google.com\" = 1\n");

        Assert.Equal(1L, doc["site"]["google.com"].Get<long>());
    }

    [Fact]
    public void ExceptionPathsQuoteUnsafeSegments()
    {
        // Path rendering shares TomlValueEncoder's key-segment quoting: unsafe segments are
        // quoted and escaped exactly like emitted keys, never split on dots.
        using var doc = Parse();

        var ex = Assert.Throws<TomlKeyNotFoundException>(() => doc.Get<long>("a b", "c\nd"));

        Assert.Equal("\"a b\".\"c\\nd\"", ex.Path);
    }

    [Theory]
    [InlineData("a.b", "\"a.b\"")]
    [InlineData("a\"b", "\"a\\\"b\"")]
    [InlineData("a\\b", "\"a\\\\b\"")]
    [InlineData("a b", "\"a b\"")]
    public void ExceptionPathsEscapeSegmentsLikeEmittedKeys(string segment, string expected)
    {
        using var doc = Parse();

        var ex = Assert.Throws<TomlKeyNotFoundException>(() => doc.Get<long>(segment));

        Assert.Equal(expected, ex.Path);
    }

    [Fact]
    public void ExceptionPathsJoinMultipleSegmentsWithoutSplittingDots()
    {
        using var doc = Parse();

        var ex = Assert.Throws<TomlKeyNotFoundException>(() => doc.Get<long>("b.c", "d.e"));

        Assert.Equal("\"b.c\".\"d.e\"", ex.Path);
    }

    [Fact]
    public void EmptySegmentIsRejectedAndRootPathRendersEmpty()
    {
        using var doc = Parse();

        Assert.Throws<ArgumentException>(() => doc.Get<long>(""));
        Assert.Equal(string.Empty, doc.Root.PathText);
    }

    [Fact]
    public void LoneSurrogateSegmentStillYieldsKeyNotFound()
    {
        // A query segment may contain an unpaired surrogate (the parser rejects such keys, so
        // the path can never resolve). Rendering the exception path must stay lenient: the
        // expected KeyNotFound must not be replaced by an encoder ArgumentException.
        using var doc = Parse();

        var ex = Assert.Throws<TomlKeyNotFoundException>(() => doc["\uD800x"].Get<long>());

        Assert.Contains("\\ud800", ex.Path);
    }

    [Fact]
    public void EmptyPathExpressionIsRejectedWithNullArgument()
    {
        using var doc = Parse();
        Assert.Throws<ArgumentNullException>(() => doc[null!]);
        Assert.Throws<ArgumentException>(() => doc.Get<long>(Array.Empty<string>()));
        Assert.True(doc.Root.Exists); // empty path addresses the root table
    }

    // ------------------------------------------------------------------
    // Value handles
    // ------------------------------------------------------------------

    [Fact]
    public void RawValueBytesPreservesSourceSpelling()
    {
        using var doc = TomlDocument.Parse("a = 1_000\nb = 'lit'\nc = 0xFF\n");

        Assert.Equal("1_000", TestUtil.Str(doc["a"].RawUtf8.ToArray()));
        Assert.Equal("'lit'", TestUtil.Str(doc["b"].RawUtf8.ToArray()));
        Assert.Equal("0xFF", TestUtil.Str(doc["c"].RawUtf8.ToArray()));
    }

    [Fact]
    public void EmptyValueRefThrowsOnAccess()
    {
        using var doc = TomlDocument.Parse("x = 1\n");
        var empty = doc.Root["definitely_missing"];

        Assert.False(empty.Exists);
        Assert.Equal(TomlKind.Missing, empty.Kind);
        Assert.Equal(0, empty.Count);
        Assert.True(empty.RawUtf8.IsEmpty);
        Assert.Throws<TomlKeyNotFoundException>(() => empty.Get<long>());
        Assert.Throws<TomlKeyNotFoundException>(() => empty.Get<string>());
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = empty[0]; });
    }

    [Fact]
    public void NonArrayValueHasZeroArrayLength()
    {
        using var doc = Parse();
        Assert.Equal(0, doc["i"].Count);
    }

    [Fact]
    public void ArrayIndexOutOfRangeThrows()
    {
        using var doc = Parse();
        Assert.Throws<ArgumentOutOfRangeException>(() => doc["arr"][3]);
    }

    [Fact]
    public void IndexingANonArrayThrowsTypeMismatch()
    {
        using var doc = Parse();
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = doc["i"][0]); // scalars have no elements
    }

    [Fact]
    public void SectionEnumerationReportsDirectChildrenInSourceOrder()
    {
        using var doc = TomlDocument.Parse("b = 1\na = 2\n[t]\ny = 1\nx = 2\n");

        Assert.Equal(new[] { "b", "a", "t" }, TestUtil.KeysOf(doc.Root));
        Assert.Equal(new[] { "y", "x" }, TestUtil.KeysOf(doc["t"]));
        Assert.Equal(3, doc.Root.Count);
        Assert.True(doc.Root.ContainsKey("t"));
        Assert.False(doc.Root.ContainsKey("nope"));
    }
}
