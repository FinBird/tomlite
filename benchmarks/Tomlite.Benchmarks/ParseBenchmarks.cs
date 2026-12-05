using BenchmarkDotNet.Attributes;
using CsToml;
using CsTomlDoc = CsToml.TomlDocument;
using TomlynTable = Tomlyn.Model.TomlTable;

namespace Tomlite.Benchmarks;

/// <summary>
/// Parse benchmarks: byte-level parse cost across document sizes, plus a real-world
/// "Parse + immediately read a few keys" pipeline (what almost every caller actually
/// does — parse cost alone without the follow-up reads understates work done).
///
/// Dual-track methodology (batch 3):
///   * Tomlite byte benchmarks are measured on two tracks:
///       - "Owned": <see cref="TomlDocument.ParseOwned(byte[])"/> — the buffer is owned by
///         the document, parse-only, zero input copy. This is the pure parse cost.
///       - "CopyAndParse": <see cref="TomlDocument.Parse(ReadOnlySpan{byte})"/> — the span
///         entry copies the whole input (ToArray) before parsing, so Allocated includes a
///         full input-sized copy on top of the document graph.
///   * Tomlite string entry already encodes once into an owned buffer (UTF8.GetBytes →
///     ParseOwned), so the string track is inherently owned-parse; the encoding cost is
///     attributed to it.
///   * One document is parsed per operation, so Allocated includes the whole retained
///     document graph. Retained-memory after GC is measured separately by
///     RetainedMemoryProbe (run with --retained-probe), because Allocated-per-op
///     cannot express "how much a held-open doc occupies".
///   * Cross-library comparisons use each library's idiomatic entry point
///     (Tomlite/CsToml: UTF-8 bytes; Tomlyn/Tommy/Tomlet/Nett: string). String-vs-bytes
///     entry differences are inherent to the libraries, not a benchmark artifact.
///     All engines are measured under the same [MemoryDiagnoser] GC attribution.
///   * Huge (1 MB) is near Tomlite's default MaxFileSize (1 MiB); it is kept because the
///     sample is under the limit, but results near the boundary should be re-checked
///     with an explicit larger MaxFileSize if the sample grows. (Multi-MiB scenarios are
///     covered by the StressChecks worker, where CopyAndParse's input-sized ToArray copy
///     is separately attributed in the 128 MiB scenario report.)
/// </summary>
[MemoryDiagnoser]
public class ParseBenchmarks
{
    private byte[] _small = null!;
    private byte[] _medium = null!;
    private byte[] _large = null!;
    private byte[] _extraLarge = null!;
    private byte[] _huge = null!;

    private string _mediumStr = null!;

    [GlobalSetup]
    public void Setup()
    {
        _small = TestDataGenerator.ToUtf8(TestDataGenerator.GenerateSmall());
        _medium = TestDataGenerator.ToUtf8(TestDataGenerator.GenerateMedium());
        _large = TestDataGenerator.ToUtf8(TestDataGenerator.GenerateLarge());
        _extraLarge = TestDataGenerator.ToUtf8(TestDataGenerator.GenerateExtraLarge());
        _huge = TestDataGenerator.ToUtf8(TestDataGenerator.GenerateHuge());
        _mediumStr = TestDataGenerator.GenerateMedium();
    }

    // ------------------------------------------------------------------
    // Size ladder: Tomlite vs CsToml (both UTF-8 byte entry)
    // ------------------------------------------------------------------

    // Owned track: parse-only, buffer owned by the document, zero input copy.
    // CopyAndParse track: span entry copies the whole input (ToArray) before parsing,
    // so Allocated includes a full input-sized copy on top of the document graph.

    [Benchmark(Description = "Tomlite: ParseOwned parse-only (Small 1KB)")]
    public long Tomlite_Small_Owned()
    {
        using var doc = TomlDocument.ParseOwned(_small);
        return doc.Root.Count;
    }

    [Benchmark(Description = "Tomlite: CopyAndParse(Small 1KB)")]
    public int Tomlite_Small()
    {
        using var doc = TomlDocument.Parse(_small);
        return doc.Get<int>("app", "workers");
    }

    [Benchmark(Description = "CsToml: Deserialize(Small 1KB)")]
    public int CsToml_Small()
    {
        var doc = CsTomlSerializer.Deserialize<CsTomlDoc>(_small);
        return (int)doc.RootNode["app"]["workers"].GetInt64();
    }

    [Benchmark(Description = "Tomlite: ParseOwned parse-only (Medium 5KB)")]
    public long Tomlite_Medium_Owned()
    {
        using var doc = TomlDocument.ParseOwned(_medium);
        return doc.Root.Count;
    }

    [Benchmark(Description = "Tomlite: CopyAndParse(Medium 5KB)")]
    public int Tomlite_Medium()
    {
        using var doc = TomlDocument.Parse(_medium);
        return doc.Get<int>("services", "svc_0", "port");
    }

    [Benchmark(Description = "CsToml: Deserialize(Medium 5KB)")]
    public int CsToml_Medium()
    {
        var doc = CsTomlSerializer.Deserialize<CsTomlDoc>(_medium);
        return (int)doc.RootNode["services"]["svc_0"]["port"].GetInt64();
    }

    [Benchmark(Description = "Tomlite: ParseOwned parse-only (Large 35KB)")]
    public long Tomlite_Large_Owned()
    {
        using var doc = TomlDocument.ParseOwned(_large);
        return doc.Root.Count;
    }

    [Benchmark(Description = "Tomlite: CopyAndParse(Large 35KB)")]
    public int Tomlite_Large()
    {
        using var doc = TomlDocument.Parse(_large);
        return doc.Get<int>("system", "nodes_count");
    }

    [Benchmark(Description = "CsToml: Deserialize(Large 35KB)")]
    public int CsToml_Large()
    {
        var doc = CsTomlSerializer.Deserialize<CsTomlDoc>(_large);
        return (int)doc.RootNode["system"]["nodes_count"].GetInt64();
    }

    [Benchmark(Description = "Tomlite: ParseOwned parse-only (ExtraLarge 235KB)")]
    public long Tomlite_ExtraLarge_Owned()
    {
        using var doc = TomlDocument.ParseOwned(_extraLarge);
        return doc.Root.Count;
    }

    [Benchmark(Description = "Tomlite: CopyAndParse(ExtraLarge 235KB)")]
    public int Tomlite_ExtraLarge()
    {
        using var doc = TomlDocument.Parse(_extraLarge);
        return doc.Get<int>("clusters", "cluster_0", "capacity");
    }

    [Benchmark(Description = "CsToml: Deserialize(ExtraLarge 235KB)")]
    public int CsToml_ExtraLarge()
    {
        var doc = CsTomlSerializer.Deserialize<CsTomlDoc>(_extraLarge);
        return (int)doc.RootNode["clusters"]["cluster_0"]["capacity"].GetInt64();
    }

    [Benchmark(Description = "Tomlite: ParseOwned parse-only (Huge 1MB)")]
    public long Tomlite_Huge_Owned()
    {
        using var doc = TomlDocument.ParseOwned(_huge);
        return doc["records"].Count;
    }

    [Benchmark(Description = "Tomlite: CopyAndParse(Huge 1MB)")]
    public int Tomlite_Huge()
    {
        using var doc = TomlDocument.Parse(_huge);
        return doc["records"].Count;
    }

    [Benchmark(Description = "CsToml: Deserialize(Huge 1MB)")]
    public int CsToml_Huge()
    {
        var doc = CsTomlSerializer.Deserialize<CsTomlDoc>(_huge);
        return doc.RootNode["records"].GetArray().Count;
    }

    // ------------------------------------------------------------------
    // String entry, all engines (Medium)
    // ------------------------------------------------------------------

    [Benchmark(Description = "Tomlite: Parse(string, Medium)")]
    public int Tomlite_String_Medium()
    {
        using var doc = TomlDocument.Parse(_mediumStr);
        return doc.Get<int>("services", "svc_0", "port");
    }

    [Benchmark(Description = "Tomlyn: Deserialize(string, Medium)")]
    public int Tomlyn_String_Medium()
    {
        var table = Tomlyn.TomlSerializer.Deserialize<TomlynTable>(_mediumStr);
        var services = (TomlynTable)table!["services"];
        var svc0 = (TomlynTable)services["svc_0"];
        return (int)(long)svc0["port"];
    }

    [Benchmark(Description = "Tommy: Parse(string, Medium)")]
    public int Tommy_String_Medium()
    {
        using var reader = new StringReader(_mediumStr);
        var table = Tommy.TOML.Parse(reader);
        return (int)table["services"]["svc_0"]["port"].AsInteger!.Value;
    }

    [Benchmark(Description = "Nett: ReadString(string, Medium)")]
    public int Nett_String_Medium()
    {
        var table = Nett.Toml.ReadString(_mediumStr);
        var services = table.Get<Nett.TomlTable>("services");
        var svc0 = services.Get<Nett.TomlTable>("svc_0");
        return (int)svc0.Get<long>("port");
    }

    [Benchmark(Description = "Tomlet: Parse(string, Medium)")]
    public int Tomlet_String_Medium()
    {
        var doc = new Tomlet.TomlParser().Parse(_mediumStr);
        var services = doc.GetSubTable("services");
        var svc0 = services.GetSubTable("svc_0");
        return (int)svc0.GetLong("port");
    }

    // ------------------------------------------------------------------
    // Pipeline: Parse-only vs Parse + read a few keys (the real-world access
    // pattern), dual-track so copy and owned paths are separately visible.
    // ------------------------------------------------------------------

    [Benchmark(Description = "Tomlite: Pipeline Parse-only Owned (Medium)")]
    public long Tomlite_Pipeline_Medium_ParseOnly_Owned()
    {
        using var doc = TomlDocument.ParseOwned(_medium);
        return doc.Root.Count;
    }

    [Benchmark(Description = "Tomlite: Pipeline CopyAndParse+3 reads (Medium)")]
    public long Tomlite_Pipeline_Medium()
    {
        using var doc = TomlDocument.Parse(_medium);
        long sum = 0;
        sum += doc.Get<int>("services", "svc_0", "port");
        sum += doc.Get<int>("services", "svc_10", "port");
        sum += doc.GetOrDefault(0, "services", "svc_19", "port");
        return sum;
    }

    [Benchmark(Description = "Tomlite: Pipeline OwnedParse+3 reads (Medium)")]
    public long Tomlite_Pipeline_Medium_Owned()
    {
        using var doc = TomlDocument.ParseOwned(_medium);
        long sum = 0;
        sum += doc.Get<int>("services", "svc_0", "port");
        sum += doc.Get<int>("services", "svc_10", "port");
        sum += doc.GetOrDefault(0, "services", "svc_19", "port");
        return sum;
    }

    [Benchmark(Description = "CsToml: Pipeline Deserialize+3 reads (Medium)")]
    public long CsToml_Pipeline_Medium()
    {
        var doc = CsTomlSerializer.Deserialize<CsTomlDoc>(_medium);
        long sum = 0;
        sum += (int)doc.RootNode["services"]["svc_0"]["port"].GetInt64();
        sum += (int)doc.RootNode["services"]["svc_10"]["port"].GetInt64();
        sum += (int)doc.RootNode["services"]["svc_19"]["port"].GetInt64();
        return sum;
    }

    [Benchmark(Description = "Tomlyn: Pipeline Deserialize+3 reads (Medium)")]
    public long Tomlyn_Pipeline_Medium()
    {
        var table = Tomlyn.TomlSerializer.Deserialize<TomlynTable>(_mediumStr)!;
        var services = (TomlynTable)table["services"];
        long sum = 0;
        sum += (long)((TomlynTable)services["svc_0"])["port"];
        sum += (long)((TomlynTable)services["svc_10"])["port"];
        sum += (long)((TomlynTable)services["svc_19"])["port"];
        return sum;
    }
}
