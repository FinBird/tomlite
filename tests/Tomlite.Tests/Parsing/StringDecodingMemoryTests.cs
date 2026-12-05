using System.Text;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Functional + allocation regression tests for string decoding (<see cref="TomlValueDecoder"/>).
/// The escape-free fast path validates the raw body and hands it straight to
/// Encoding.UTF8.GetString; an earlier revision always materialized a List&lt;byte&gt; plus a
/// ToArray copy first (~2 extra copies of the body). These tests pin:
///   1. semantic parity — control characters, unescaped quotes, CRLF pairing, multi-line
///      leading-newline skipping and version-gated escapes stay enforced, both through the
///      public parse entry (parse-time validation) and through the direct decoder entry
///      (which must not assume the input was ever validated),
///   2. an allocation ceiling per decode, measured with GC.GetAllocatedBytesForCurrentThread:
///      xunit runs collections in parallel, so process-wide counters would be noisy, while
///      the per-thread counter is exact for the synchronous single-threaded decode calls.
/// </summary>
public class StringDecodingMemoryTests
{
    // ------------------------------------------------------------------
    // Functional: escape-free fast path through the public parse API
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("hello world")]
    [InlineData("")]
    [InlineData("tab\tinside")]
    [InlineData("华东数据中心集群_上海核心接入点")]
    [InlineData("emoji \U0001F600 mix")]
    [InlineData("line1\nline2")] // only reachable via multi-line, see EscapeFreeMultilineStrings
    public void EscapeFreeBasicStringsDecodeCorrectly(string expected)
    {
        if (expected.Contains('\n'))
        {
            return; // guard: single-line token below cannot hold a raw newline
        }

        using var doc = TomlDocument.Parse("a = \"" + expected + "\"\n");
        Assert.Equal(expected, doc["a"].Get<string>());
    }

    [Fact]
    public void EscapeFreeMultilineStringsKeepTheirSemantics()
    {
        // No leading newline: nothing is skipped.
        Assert.Equal("abc", ParseValue("\"\"\"abc\"\"\""));
        // Single LF / CRLF leading newline is skipped (exactly one).
        Assert.Equal("abc", ParseValue("\"\"\"\nabc\"\"\""));
        Assert.Equal("abc", ParseValue("\"\"\"\r\nabc\"\"\""));
        Assert.Equal("\nabc", ParseValue("\"\"\"\n\nabc\"\"\""));
        // CRLF inside the body is preserved verbatim.
        Assert.Equal("a\r\nb", ParseValue("\"\"\"a\r\nb\"\"\""));
        // One or two unescaped quotes are allowed in multi-line bodies.
        Assert.Equal("a\"b", ParseValue("\"\"\"a\"b\"\"\""));
        Assert.Equal("a\"\"b", ParseValue("\"\"\"a\"\"b\"\"\""));
        // Empty multi-line string.
        Assert.Equal("", ParseValue("\"\"\"\"\"\""));
        // Tabs survive; raw control characters do not (covered in the parity theory).
        Assert.Equal("a\tb", ParseValue("\"\"\"a\tb\"\"\""));
    }

    [Fact]
    public void EscapePathStillDecodesAllSupportedEscapes()
    {
        Assert.Equal("\b\t\n\f\r\"\\", ParseValue("\"\\b\\t\\n\\f\\r\\\"\\\\\""));
        Assert.Equal("A", ParseValue("\"\\u0041\""));
        Assert.Equal("\U0001F600", ParseValue("\"\\U0001F600\""));
        // TOML 1.1 line-ending backslash trims the newline and following whitespace.
        Assert.Equal("line1line2", ParseValue("\"\"\"line1\\\r\n   line2\"\"\""));
        // Mixed: escape-free prefix + escaped suffix still takes the escape path.
        Assert.Equal("plain\ttabbed", ParseValue("\"plain\\ttabbed\""));
    }

    [Theory]
    [InlineData(TomlVersion.V1_0, false)]
    [InlineData(TomlVersion.V1_1, true)]
    public void VersionGatedEscapesStayIntact(TomlVersion version, bool allowed)
    {
        // \e and \xHH are TOML 1.1 escapes; the escape path must keep gating on the version.
        Assert.Equal(allowed, Parses("a = \"esc\\eape\"\n", version));
        Assert.Equal(allowed, Parses("a = \"hex\\x41\"\n", version));

        if (allowed)
        {
            byte[] raw = TestUtil.Utf8("\"\\x41\\e\"");
            Assert.Equal("A\x1B", TomlValueDecoder.DecodeString(raw, raw, version));
        }
    }

    // ------------------------------------------------------------------
    // Direct decoder entry: must not assume the input was validated
    // ------------------------------------------------------------------

    [Fact]
    public void DecodeEntryRejectsUnvalidatedInputWithStableErrorCodes()
    {
        // Control characters (fast path re-validates before decoding).
        AssertCode(TomlErrorCode.InvalidEscape, "\"a\u0001b\"");
        AssertCode(TomlErrorCode.InvalidEscape, "\"a\u000Bb\""); // vertical tab
        AssertCode(TomlErrorCode.InvalidEscape, "\"a\u007Fb\""); // DEL
        // Unescaped quote / newline in a single-line body.
        AssertCode(TomlErrorCode.InvalidEscape, "\"a\"b\"");
        AssertCode(TomlErrorCode.InvalidEscape, "\"a\nb\"");
        // Lone CR (also at the very end) and three consecutive quotes in a multi-line body.
        AssertCode(TomlErrorCode.InvalidEscape, "\"\"\"a\rb\"\"\"");
        AssertCode(TomlErrorCode.InvalidEscape, "\"\"\"a\r\"\"\"");
        AssertCode(TomlErrorCode.InvalidEscape, "\"\"\"a\"\"\"b\"\"\"");
        // Unterminated tokens.
        AssertCode(TomlErrorCode.InvalidString, "\"abc");
        AssertCode(TomlErrorCode.InvalidString, "\"\"\"abc\"\"");
        AssertCode(TomlErrorCode.InvalidString, "'abc");
        AssertCode(TomlErrorCode.InvalidString, "not a string");
        AssertCode(TomlErrorCode.InvalidString, "");
        // Invalid escape names keep failing inside the escape path.
        AssertCode(TomlErrorCode.InvalidEscape, "\"a\\q\"");
        AssertCode(TomlErrorCode.InvalidEscape, "\"a\\\"");
    }

    [Fact]
    public void DecodeEntryAcceptsValidRawBytesWithoutParserHelp()
    {
        Assert.Equal("abc", Decode("\"abc\""));
        Assert.Equal("", Decode("\"\""));
        Assert.Equal("a\"b", Decode("\"\"\"a\"b\"\"\""));
        Assert.Equal("a\r\nb", Decode("\"\"\"a\r\nb\"\"\""));
        Assert.Equal("华东", Decode("\"华东\""));
        Assert.Equal("abc", Decode("'abc'"));
        Assert.Equal("a\nb", Decode("'''a\nb'''"));
        Assert.Equal("\b\t\n\f\r\"\\", Decode("\"\\b\\t\\n\\f\\r\\\"\\\\\""));
    }

    [Theory]
    [InlineData("\"plain\"", true)]
    [InlineData("\"\"", true)]
    [InlineData("\"with\\\"quote\"", true)]
    [InlineData("\"esc\\tap\\u0041\"", true)]
    [InlineData("\"bad \\q\"", false)]
    [InlineData("\"ctrl \u0001\"", false)]
    [InlineData("\"del \u007F\"", false)]
    [InlineData("\"newline \ninside\"", false)]
    [InlineData("\"unterminated", false)]
    [InlineData("'literal'", true)]
    [InlineData("'bad \u0000'", false)]
    [InlineData("'''multi\nline'''", true)]
    [InlineData("'''cr\rline'''", false)]
    [InlineData("\"\"\"\nlead\"\"\"", true)]
    [InlineData("\"\"\"\r\nCRLF lead\"\"\"", true)]
    [InlineData("\"\"\"a\"b\"\"\"", true)]
    [InlineData("\"\"\"a\"\"b\"\"\"", true)]
    [InlineData("\"\"\"a\"\"\"b\"\"\"", false)]
    [InlineData("\"\"\"cr\rbad\"\"\"", false)]
    [InlineData("\"\"\"unterminated\"\"", false)]
    public void DecoderAcceptanceMatchesParseTimeValidation(string token, bool expectValid)
    {
        byte[] raw = TestUtil.Utf8(token);

        // Direct decoder entry over raw bytes.
        string? direct = null;
        Exception? directError = Record.Exception(() => direct = TomlValueDecoder.DecodeString(raw, raw));

        // Public parse entry: parse-time validation must stay in lockstep with the decoder.
        string? parsed = null;
        Exception? parseError = Record.Exception(() =>
        {
            using var doc = TomlDocument.Parse("a = " + token + "\n");
            parsed = doc["a"].Get<string>();
        });

        Assert.Equal(expectValid, directError is null);
        Assert.Equal(expectValid, parseError is null);
        if (expectValid)
        {
            Assert.NotNull(direct);
            Assert.NotNull(parsed);
            Assert.Equal(direct, parsed);
        }
    }

    [Fact]
    public void QuotedKeyDecodingKeepsWorking()
    {
        // The key-materialization path re-decodes raw key bytes; escape-free quoted keys
        // take the fast path, escaped ones the legacy path — both must resolve.
        using var doc = TomlDocument.Parse("site.\"google.com\" = 1\n\"a\\tb\" = 2\n");

        Assert.Equal(1L, doc["site"]["google.com"].Get<long>());
        Assert.Equal(2L, doc["a\tb"].Get<long>());
    }

    // ------------------------------------------------------------------
    // Allocation regression (current-thread counters: parallel-safe)
    // ------------------------------------------------------------------

    [Fact]
    public void EscapeFreeDecodeAllocationStaysNearResultSize()
    {
        // 256 KiB escape-free body: the decode itself should allocate only the result
        // string (~2 bytes per ASCII char). The pre-optimization path additionally
        // allocated the List<byte> backing array plus the ToArray copy (~2x body size),
        // which would measure ~1 MiB against the 2.6x (~665 KiB) ceiling below. The body
        // is kept small on purpose: sibling tests measure process-wide allocation
        // counters, so large bursts here would flake them under xunit parallelism.
        var builder = new StringBuilder(256 * 1024);
        while (builder.Length < (256 * 1024))
        {
            builder.Append("abcdefghijklmnopqrstuvwxyz0123456789_-");
        }
        byte[] raw = Encoding.UTF8.GetBytes("\"" + builder + "\"");

        // Warmup: JIT both measurements before counting.
        _ = TomlValueDecoder.DecodeString(raw, raw);
        byte[] multiRaw = TestUtil.Utf8("\"\"\"\n" + builder + "\"\"\"");
        _ = TomlValueDecoder.DecodeString(multiRaw, multiRaw);

        AssertAllocationCeiling(() => TomlValueDecoder.DecodeString(raw, raw), raw.Length,
            "single-line escape-free decode", 2.6);
        AssertAllocationCeiling(() => TomlValueDecoder.DecodeString(multiRaw, multiRaw), multiRaw.Length,
            "multi-line escape-free decode", 2.6);
    }

    [Fact]
    public void NonAsciiEscapeFreeDecodeAllocationStaysNearResultSize()
    {
        // 3-byte UTF-8 sequences: result chars are 1 per code point, so the ceiling in
        // units of byte length is generous — but the rejected List<byte>+ToArray path
        // would still add ~2x the body in buffer copies and blow the ceiling. The new-path
        // per-op burst here is only the result string (~1/6 of the body), so it stays
        // harmless for sibling tests measuring process-wide counters.
        string content = string.Create(512 * 1024, (object?)null, static (span, _) =>
        {
            const string sample = "华东数据中心集群_上海核心接入点";
            for (int i = 0; i < span.Length; i++)
            {
                span[i] = sample[i % sample.Length];
            }
        });
        byte[] raw = Encoding.UTF8.GetBytes("\"" + content + "\"");

        _ = TomlValueDecoder.DecodeString(raw, raw); // warmup

        AssertAllocationCeiling(() => TomlValueDecoder.DecodeString(raw, raw), raw.Length,
            "non-ASCII escape-free decode", 2.6);
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static string ParseValue(string token)
    {
        using var doc = TomlDocument.Parse("a = " + token + "\n");
        return doc["a"].Get<string>();
    }

    private static bool Parses(string toml, TomlVersion version)
    {
        try
        {
            using var doc = TomlDocument.Parse(toml, new TomlParseOptions { Version = version });
            return true;
        }
        catch (TomlException)
        {
            return false;
        }
    }

    private static string Decode(string token)
    {
        byte[] raw = TestUtil.Utf8(token);
        return TomlValueDecoder.DecodeString(raw, raw);
    }

    private static void AssertCode(TomlErrorCode code, string token)
    {
        byte[] raw = TestUtil.Utf8(token);
        TomlSyntaxException? ex = Record.Exception(
            () => TomlValueDecoder.DecodeString(raw, raw)) as TomlSyntaxException;

        Assert.NotNull(ex);
        Assert.Equal(code, ex!.Code);
    }

    /// <summary>
    /// Runs <paramref name="operation"/> on the current thread and asserts its allocation
    /// stays under <paramref name="ceilingFactor"/> times <paramref name="byteLength"/>.
    /// Min-of-N guards against unrelated one-off JIT/first-chance costs on this thread.
    /// </summary>
    private static void AssertAllocationCeiling(Func<string> operation, int byteLength, string label, double ceilingFactor)
    {
        long ceiling = (long)(ceilingFactor * byteLength);
        long allocPerOp = long.MaxValue;
        string result = "";
        for (int attempt = 0; attempt < 5; attempt++)
        {
            GC.Collect();
            long before = GC.GetAllocatedBytesForCurrentThread();
            result = operation();
            allocPerOp = Math.Min(allocPerOp, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.False(string.IsNullOrEmpty(result), "decode must produce a value");
        Assert.True(
            allocPerOp <= ceiling,
            $"{label} allocated {allocPerOp} B for a {byteLength} B body (ceiling {ceiling} B). " +
            "This suggests the List<byte> + ToArray buffer copies came back in TomlValueDecoder.");
    }
}
