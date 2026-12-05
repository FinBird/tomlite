using System.Text;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Regression tests for the canonical emitter's memory behavior (TomlWriteMode.Canonical).
/// The emitter writes UTF-8 bytes directly into one growable buffer; an earlier revision
/// routed every token through StringBuilder strings and re-encoded the whole document with
/// Encoding.UTF8.GetBytes, allocating ~14x the document size on large inputs.
/// These tests pin (1) byte-level output equivalence, including non-ASCII content, and
/// (2) an allocation ceiling per emitted byte.
/// </summary>
[Collection("Process allocation")]
public class EmitterMemoryTests
{
    private static byte[] Canonical(TomlDocument doc) => doc.ToUtf8Bytes(TomlWriteMode.Canonical);

    // ------------------------------------------------------------------
    // Output equivalence (byte path vs previous string path)
    // ------------------------------------------------------------------

    [Fact]
    public void CanonicalEmitsNonAsciiScalarsVerbatim()
    {
        // Non-ASCII bytes must pass through unchanged (no U+FFFD, no re-encoding drift).
        // Keys are quoted: bare keys are A-Za-z0-9_- only.
        using var doc = TomlDocument.Parse(
            "name = \"华东数据中心集群_0\"\n" +
            "desc = \"上海核心接入点，支持双向认证与限流熔断保护机制。\"\n" +
            "[\"位置\"]\n" +
            "\"标签\" = \"值\"\n");

        string text = TestUtil.Str(Canonical(doc));

        Assert.Contains("华东数据中心集群_0", text);
        Assert.Contains("上海核心接入点，支持双向认证与限流熔断保护机制。", text);
        Assert.Contains("[\"位置\"]", text);
        Assert.Contains("\"标签\" = \"值\"", text);
    }

    [Fact]
    public void CanonicalNormalizesLayoutAroundUnicodeValues()
    {
        using var doc = TomlDocument.Parse("a   =   \"数据\"   # 注释\n[t ]\nb\t=\t'字'\n");
        string text = TestUtil.Str(Canonical(doc));

        Assert.Equal("a = \"数据\"\n\n[t]\nb = '字'\n", text);
    }

    [Fact]
    public void CanonicalMultilineStringWithUnicodeRoundTrips()
    {
        using var doc = TomlDocument.Parse("ml = \"\"\"\n第一行\n第二行\"\"\"\n");
        string text = TestUtil.Str(Canonical(doc));

        Assert.Contains("\"\"\"\n第一行\n第二行\"\"\"", text);

        using var re = TomlDocument.Parse(text);
        Assert.Equal("第一行\n第二行", re["ml"].Get<string>());
    }

    [Fact]
    public void CanonicalDottedKeysWithUnicodeEmitFullPrefix()
    {
        using var doc = TomlDocument.Parse("[fruit]\n\"苹果\".\"颜色\" = \"红色\"\n");
        string text = TestUtil.Str(Canonical(doc));

        Assert.Contains("\"苹果\".\"颜色\" = \"红色\"", text);
    }

    // ------------------------------------------------------------------
    // Allocation ceiling (regression: was ~14-15x document size)
    // ------------------------------------------------------------------

    [Fact]
    public void CanonicalEmissionAllocationsStayNearOutputSize()
    {
        // ~100 KB document: 2,500 array-of-tables elements with strings/arrays.
        var sb = new StringBuilder();
        sb.AppendLine("# allocation regression sample");
        for (int i = 0; i < 2500; i++)
        {
            sb.AppendLine("[[records]]");
            sb.AppendLine($"seq = {i}");
            sb.AppendLine($"uuid = \"rec-{i:D8}-abcd-ef01-2345-6789abcdef01\"");
            sb.AppendLine($"status = \"PROCESSED\"");
            sb.AppendLine($"attributes = [ \"tag_{i % 10}\", \"bucket_{i % 5}\", \"release\" ]");
        }

        byte[] source = Encoding.UTF8.GetBytes(sb.ToString());
        Assert.True(source.Length > 64 * 1024, "sample must be large enough to amortize fixed costs");

        // Warmup (JIT, first-chance caches) then measure the best (min) of several runs:
        // min-of-N makes the assert robust against unrelated background activity.
        long allocPerOp = long.MaxValue;
        int outputLength = 0;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            using var doc = TomlDocument.Parse(source);
            GC.Collect();
            long before = GC.GetTotalAllocatedBytes(precise: true);
            outputLength = Canonical(doc).Length;
            allocPerOp = Math.Min(allocPerOp, GC.GetTotalAllocatedBytes(precise: true) - before);
        }

        Assert.True(outputLength > 0);

        // The byte-path emitter allocates ~2x (output buffer + final copy) plus small
        // per-key overhead. The rejected string path measured ~14-15x the document size.
        // 6x the OUTPUT leaves ample headroom for legitimate variance while still failing
        // (14x+) if the per-token string allocations ever come back.
        Assert.True(
            allocPerOp <= 6L * outputLength,
            $"Canonical emission allocated {allocPerOp} B for a {outputLength} B output " +
            $"({allocPerOp / (double)outputLength:F1}x); ceiling is 6x. " +
            "This likely means a per-token string allocation regressed in TomlCanonicalEmitter.");
    }

    [Fact]
    public void CanonicalEmissionOfUnicodeHeavyDocumentStaysWithinCeiling()
    {
        // Non-ASCII previously went through per-char UTF-16 decoding (AppendUtf8Char);
        // pin that the byte path stays allocation-flat here too.
        var sb = new StringBuilder();
        for (int i = 0; i < 1200; i++)
        {
            sb.AppendLine($"[\"集群.{i}\"]");
            sb.AppendLine($"\"名称\" = \"华东数据中心集群_{i}\"");
            sb.AppendLine($"\"描述\" = \"上海核心接入点 #{i}，支持双向认证与限流熔断保护机制。\"");
        }

        byte[] source = Encoding.UTF8.GetBytes(sb.ToString());

        long allocPerOp = long.MaxValue;
        int outputLength = 0;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            using var doc = TomlDocument.Parse(source);
            GC.Collect();
            long before = GC.GetTotalAllocatedBytes(precise: true);
            outputLength = Canonical(doc).Length;
            allocPerOp = Math.Min(allocPerOp, GC.GetTotalAllocatedBytes(precise: true) - before);
        }

        Assert.True(
            allocPerOp <= 6L * outputLength,
            $"Canonical emission allocated {allocPerOp} B for a {outputLength} B Unicode-heavy output " +
            $"({allocPerOp / (double)outputLength:F1}x); ceiling is 6x.");
    }

    [Fact]
    public void CanonicalLargeTableNormalizationAllocatesNoPerTokenArrays()
    {
        // Large table with many tiny tokens (2 normalized tokens per row: header key and
        // value). Token normalization used to materialize a byte[] per token via
        // NormalizedBytes().ToArray(); NormalizeInto now streams into the output buffer.
        // Baseline allocation for canonical emission is ~3x output (geometric buffer growth
        // + the final ToArray copy); the per-token arrays pushed a token-dense document
        // toward ~10x. A 5x ceiling fails the old shape with margin and leaves the new
        // shape comfortable headroom.
        const int rows = 20000;
        var sb = new StringBuilder();
        for (int i = 0; i < rows; i++)
        {
            sb.Append("[t").Append(i).Append("]\n");
            sb.Append('a').Append(i % 10).Append(" = ").Append(i % 97).Append('\n');
        }

        byte[] source = Encoding.UTF8.GetBytes(sb.ToString());

        long allocPerOp = long.MaxValue;
        int outputLength = 0;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            using var doc = TomlDocument.Parse(source);
            GC.Collect();
            long before = GC.GetTotalAllocatedBytes(precise: true);
            outputLength = Canonical(doc).Length;
            allocPerOp = Math.Min(allocPerOp, GC.GetTotalAllocatedBytes(precise: true) - before);
        }

        Assert.True(outputLength > rows * 8, "sample must actually contain the expected table rows");

        Assert.True(
            allocPerOp <= 5L * outputLength,
            $"Canonical emission allocated {allocPerOp} B for a {outputLength} B token-dense output " +
            $"({allocPerOp / (double)outputLength:F1}x); ceiling is 5x. " +
            "This likely means per-token byte[] normalization allocations are back in TomlCanonicalEmitter.");
    }
}
