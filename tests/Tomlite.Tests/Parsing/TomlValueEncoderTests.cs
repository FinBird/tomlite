using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Value encoding (CONTRACTS §5) exercised through the real write/render entry points:
/// <c>TomlDocument.Set</c> followed by <c>ToTomlString</c>, then re-parsed to prove the output
/// is valid TOML carrying the same value. Only the cases the public path cannot express
/// (empty key segments, multi-segment key assembly) call <see cref="TomlValueEncoder"/>
/// directly.
/// </summary>
public class TomlValueEncoderTests
{
    // ------------------------------------------------------------------
    // Floats
    // ------------------------------------------------------------------

    [Theory]
    [InlineData(double.PositiveInfinity, "inf")]
    [InlineData(double.NegativeInfinity, "-inf")]
    public void EncodesInfinities(double value, string expected)
    {
        using var doc = TomlDocument.Create();
        doc.Set(value, "f");

        Assert.Equal($"f = {expected}\n", doc.ToTomlString());
    }

    [Fact]
    public void EncodesNaN()
    {
        using var doc = TomlDocument.Create();
        doc.Set(double.NaN, "f");

        Assert.Equal("f = nan\n", doc.ToTomlString());

        using var re = TomlDocument.Parse(doc.ToTomlString());
        Assert.True(double.IsNaN(re["f"].Get<double>()));
    }

    [Fact]
    public void EncodesNegativeZeroPreservingTheSign()
    {
        using var doc = TomlDocument.Create();
        doc.Set(-0.0, "f");

        string text = doc.ToTomlString();
        Assert.Equal("f = -0.0\n", text);

        using var re = TomlDocument.Parse(text);
        Assert.Equal(
            BitConverter.DoubleToInt64Bits(-0.0),
            BitConverter.DoubleToInt64Bits(re["f"].Get<double>()));
    }

    [Fact]
    public void EncodesPositiveZeroAsZeroDotZero()
    {
        using var doc = TomlDocument.Create();
        doc.Set(0.0, "f");

        Assert.Equal("f = 0.0\n", doc.ToTomlString());
    }

    [Fact]
    public void IntegralFloatsKeepADecimalPoint()
    {
        using var doc = TomlDocument.Create();
        doc.Set(2.0, "f");

        Assert.Equal("f = 2.0\n", doc.ToTomlString());
    }

    [Fact]
    public void FloatsUseShortestRoundTripForm()
    {
        using var doc = TomlDocument.Create();
        doc.Set(0.1, "a");
        doc.Set(1e300, "b");

        string text = doc.ToTomlString();
        Assert.Equal("a = 0.1\nb = 1e+300\n", text);

        using var re = TomlDocument.Parse(text);
        Assert.Equal(0.1, re["a"].Get<double>());
        Assert.Equal(1e300, re["b"].Get<double>());
    }

    // ------------------------------------------------------------------
    // Integers and booleans
    // ------------------------------------------------------------------

    [Fact]
    public void EncodesIntegerAndBoolean()
    {
        using var doc = TomlDocument.Create();
        doc.Set(long.MinValue, "min");
        doc.Set(long.MaxValue, "max");
        doc.Set(true, "t");
        doc.Set(false, "f");

        Assert.Equal(
            "min = -9223372036854775808\nmax = 9223372036854775807\nt = true\nf = false\n",
            doc.ToTomlString());
    }

    // ------------------------------------------------------------------
    // Strings
    // ------------------------------------------------------------------

    [Fact]
    public void EscapesBasicStrings()
    {
        const string raw = "a\"b\\c\nd\te\bf\rg\u0001h";

        using var doc = TomlDocument.Create();
        doc.Set(raw, "s");

        string text = doc.ToTomlString();
        Assert.Equal("s = \"a\\\"b\\\\c\\nd\\te\\bf\\rg\\u0001h\"\n", text);

        using var re = TomlDocument.Parse(text);
        Assert.Equal(raw, re["s"].Get<string>());
    }

    [Fact]
    public void ControlAndDelCharactersUseNumericEscapes()
    {
        const string raw = "\u0000\u001F\u007F";

        using var doc = TomlDocument.Create();
        doc.Set(raw, "s");

        string text = doc.ToTomlString();
        Assert.Equal("s = \"\\u0000\\u001f\\u007f\"\n", text);

        using var re = TomlDocument.Parse(text);
        Assert.Equal(raw, re["s"].Get<string>());
    }

    [Fact]
    public void PassesUnicodeThroughUnescaped()
    {
        using var doc = TomlDocument.Create();
        doc.Set("你好 é 👋", "s");

        string text = doc.ToTomlString();
        Assert.Equal("s = \"你好 é 👋\"\n", text);

        using var re = TomlDocument.Parse(text);
        Assert.Equal("你好 é 👋", re["s"].Get<string>());
    }

    // InlineData is unusable here: xUnit's theory-data serialization mangles lone
    // surrogates into U+FFFD before the test sees them.
    [Fact]
    public void RejectsUnpairedSurrogates()
    {
        using var doc = TomlDocument.Create();

        Assert.Throws<ArgumentException>(() => doc.Set("a\uD800b", "s")); // high surrogate, no low after it
        Assert.Throws<ArgumentException>(() => doc.Set("a\uDC00b", "s")); // isolated low surrogate
        Assert.Throws<ArgumentException>(() => doc.Set("\uD800", "s"));   // lone high surrogate
    }

    // ------------------------------------------------------------------
    // Keys
    // ------------------------------------------------------------------

    [Fact]
    public void QuotesKeysThatAreNotBareSafe()
    {
        Assert.Equal("\"weird key\" = \"v\"\n", RenderKey("weird key"));
        Assert.Equal("\"a.b\" = \"v\"\n", RenderKey("a.b"));
        Assert.Equal("bare-key_1 = \"v\"\n", RenderKey("bare-key_1"));
        Assert.Equal("\"a\\\"b\" = \"v\"\n", RenderKey("a\"b"));
        Assert.Equal("\"a\\\\b\" = \"v\"\n", RenderKey("a\\b"));
    }

    [Fact]
    public void QuotedKeysReparseAsLiteralSegments()
    {
        using var doc = TomlDocument.Create();
        doc.Set(1L, "a.b");
        doc.Set(2L, "a\"b");
        doc.Set(3L, "a\\b");

        using var re = TomlDocument.Parse(doc.ToTomlString());

        Assert.Equal(1L, re["a.b"].Get<long>());
        Assert.Equal(2L, re["a\"b"].Get<long>());
        Assert.Equal(3L, re["a\\b"].Get<long>());
    }

    [Fact]
    public void MultiSegmentKeysQuoteOnlyUnsafeSegments()
    {
        using var doc = TomlDocument.Create();
        doc.Set(1L, "a.b", "c d", "e");

        string text = doc.ToTomlString();
        Assert.Equal("\"a.b\".\"c d\".e = 1\n", text);

        using var re = TomlDocument.Parse(text);
        Assert.Equal(1L, re["a.b"]["c d"]["e"].Get<long>());
    }

    [Fact]
    public void EncoderQuotesEmptyKeySegmentButPublicPathsRejectIt()
    {
        // The encoder can express an empty quoted key (TOML allows ""), while the flat path
        // API rejects empty segments up front.
        Assert.Equal("\"\"", TomlValueEncoder.EncodeKeySegment(""));
        Assert.Equal("\"\"", TestUtil.Str(TomlValueEncoder.EncodeKey(new[] { "" })));

        using var doc = TomlDocument.Create();
        Assert.Throws<ArgumentException>(() => doc.Set(1L, ""));
    }

    // ------------------------------------------------------------------
    // Date-times
    // ------------------------------------------------------------------

    [Fact]
    public void EncodesLeapSecond()
    {
        using var doc = TomlDocument.Create();
        doc.Set(new TomlLocalTime(23, 59, 60), "t");

        string text = doc.ToTomlString();
        Assert.Equal("t = 23:59:60\n", text);

        using var re = TomlDocument.Parse(text);
        Assert.Equal(TomlKind.LocalTime, re["t"].Kind);
        Assert.Equal("23:59:60", re["t"].GetDateTimeRaw());
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static string RenderKey(string key)
    {
        using var doc = TomlDocument.Create();
        doc.Set("v", key);
        return doc.ToTomlString();
    }

    // ------------------------------------------------------------------
    // Writer pooling
    // ------------------------------------------------------------------

    [Fact]
    public void EncodeValue_PooledWriterResetsBetweenCalls()
    {
        // Pooling failure mode: a lost per-call reset would leak the previous (longer)
        // encode's bytes into the next (shorter) result on the same thread. The direct
        // encoder entry is used because the pooling invariant is invisible through the
        // public API. Also exercises the reset after a mid-encode throw: WriteBasicString
        // emits the opening quote before EscapeBasicString rejects the surrogate.
        var filler = TomlValueEncoder.EncodeValue(TomlValue.From(new string('x', 4096)));
        Assert.Equal(4096 + 2, filler.Length);

        Assert.Equal("\"s\"", TestUtil.Str(TomlValueEncoder.EncodeValue(TomlValue.From("s"))));

        Assert.Throws<ArgumentException>(() => TomlValueEncoder.EncodeValue(TomlValue.From("a\uD800b")));
        Assert.Equal("\"s\"", TestUtil.Str(TomlValueEncoder.EncodeValue(TomlValue.From("s"))));

        Assert.Equal(filler, TomlValueEncoder.EncodeValue(TomlValue.From(new string('x', 4096))));
    }

    [Fact]
    public void EncodeValue_AllocatesOnlyTheResultCopy()
    {
        // Allocation probe on the direct entry: the document/patch entry points add
        // their own allocations, so the ceiling is measured on EncodeValue itself.
        // An escape-free string is the pure path — EscapeBasicString returns the same
        // instance and UTF-8 encoding writes straight into the pooled writer — leaving
        // the ToArray() result copy as the only steady-state allocation. Measured:
        // 72 B/call on this runtime for the 42 B result (24 B array header + payload,
        // 8-byte aligned), so the ceiling is the measured value + 2 B of cushion;
        // any genuine regression allocates at least one object (24 B, the minimum
        // managed object size) and blows it. The pre-pooling path allocated a fresh
        // ArrayBufferWriter + its initial buffer + a growth copy + the result per call
        // (measured 256 B/call, ~3.6x the result).
        var value = TomlValue.From(new string('a', 40));
        int resultLength = TomlValueEncoder.EncodeValue(value).Length;
        Assert.Equal(42, resultLength); // 2 quotes + 40 payload

        Action encode = () => TomlValueEncoder.EncodeValue(value);
        for (int i = 0; i < 100; i++) encode(); // warmup: JIT + thread-local pool init

        const int Iterations = 1000;
        long minTotal = long.MaxValue;
        for (int run = 0; run < 2; run++)
        {
            GC.Collect();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < Iterations; i++) encode();
            minTotal = Math.Min(minTotal, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        long ceiling = (long)Iterations * (resultLength + 32);
        Assert.True(
            minTotal <= ceiling,
            $"EncodeValue allocated {minTotal} B over {Iterations} calls " +
            $"(~{minTotal / Iterations} B/call) for a {resultLength} B result " +
            $"(ceiling {resultLength + 32} B/call, measured steady state is 72 B). " +
            "The per-call writer pooling regressed: a fresh ArrayBufferWriter is " +
            "being allocated on every call again.");
    }
}
