using System.Globalization;
using BenchmarkDotNet.Attributes;
using CsToml;
using CsTomlDoc = CsToml.TomlDocument;
using TomlynTable = Tomlyn.Model.TomlTable;

namespace Tomlite.Benchmarks;

/// <summary>
/// Query benchmarks against ALREADY-PARSED documents (parse cost excluded — all
/// documents are parsed once in GlobalSetup). This isolates the per-access lookup
/// cost: flat pass-through, cursor chains, typed reads vs ToString text decode,
/// deep-path lookups, default values, and enumeration.
///
/// Query results here should be read together with the ParseBenchmarks pipeline row:
/// tomlite resolves paths lazily per access (a design that keeps cursors valid across
/// edits), so a "parse + read once" caller pays resolution inside the parse benchmark.
///
/// Optimization comparisons in this class (all Tomlite-side, all pre-parsed):
///   * Query5 flat vs cursor vs ToString: the same 5-field read expressed three ways —
///     flat `Get<T>(params keys)`, per-step cursor chain, and the ToString()-text
///     convenience path (ints decoded to text then re-parsed, strings re-decoded).
///   * DeepPath flat vs cursor: the same 10 lookups over 8-segment key paths.
///   * RawUtf8: reading the raw token bytes with no decode at all.
///
/// BDN note: GlobalSetupAttribute does not allow multiple stacked attributes, so the
/// setup groups (medium-doc, small-doc, large-doc, deep-doc benchmarks) are merged
/// into one setup that prepares all documents; GlobalCleanup disposes them.
/// </summary>
[MemoryDiagnoser]
public class QueryBenchmarks
{
    private byte[] _medium = null!;
    private string _mediumStr = null!;
    private string _smallStr = null!;

    private TomlDocument _tomlite = null!;
    private TomlDocument _tomliteSmall = null!;
    private TomlDocument _tomliteLarge = null!;
    private TomlDocument _tomliteDeep = null!;
    private CsTomlDoc _cstoml = null!;
    private TomlynTable _tomlyn = null!;
    private Tomlet.Models.TomlDocument _tomlet = null!;

    [GlobalSetup]
    public void Setup()
    {
        _mediumStr = TestDataGenerator.GenerateMedium();
        _smallStr = TestDataGenerator.GenerateSmall();
        _medium = TestDataGenerator.ToUtf8(_mediumStr);

        _tomlite = TomlDocument.Parse(_medium);
        _tomliteSmall = TomlDocument.Parse(_smallStr);
        _tomliteLarge = TomlDocument.Parse(TestDataGenerator.ToUtf8(TestDataGenerator.GenerateLarge()));
        _tomliteDeep = TomlDocument.Parse(TestDataGenerator.ToUtf8(TestDataGenerator.GenerateDeep()));
        _cstoml = CsTomlSerializer.Deserialize<CsTomlDoc>(_medium);
        _tomlyn = Tomlyn.TomlSerializer.Deserialize<TomlynTable>(_mediumStr)!;
        _tomlet = new Tomlet.TomlParser().Parse(_mediumStr);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _tomlite.Dispose();
        _tomliteSmall.Dispose();
        _tomliteLarge.Dispose();
        _tomliteDeep.Dispose();
    }

    // ------------------------------------------------------------------
    // Multi-field nested lookups (5 fields), all engines
    // ------------------------------------------------------------------

    [Benchmark(Description = "Tomlite: 5 nested fields (flat)")]
    public int Tomlite_Query5_Flat()
    {
        int sum = 0;
        sum += _tomlite.Get<int>("services", "svc_0", "port");
        sum += _tomlite.Get<int>("services", "svc_5", "port");
        sum += _tomlite.Get<int>("services", "svc_10", "port");
        sum += _tomlite.Get<int>("services", "svc_14", "port");
        sum += _tomlite.Get<string>("meta", "project").Length;
        return sum;
    }

    [Benchmark(Description = "Tomlite: 5 nested fields (cursor)")]
    public int Tomlite_Query5_Cursor()
    {
        int sum = 0;
        sum += _tomlite["services"]["svc_0"]["port"].Get<int>();
        sum += _tomlite["services"]["svc_5"]["port"].Get<int>();
        sum += _tomlite["services"]["svc_10"]["port"].Get<int>();
        sum += _tomlite["services"]["svc_14"]["port"].Get<int>();
        sum += _tomlite["meta"]["project"].Get<string>().Length;
        return sum;
    }

    [Benchmark(Description = "Tomlite: 5 nested fields (ToString text decode)")]
    public int Tomlite_Query5_ToString()
    {
        // The convenience path a "grab everything as text" caller writes: every value
        // round-trips through decoded text (int -> text -> int), so this row shows the
        // premium of ToString() over the typed reads above — not a drop-in replacement.
        int sum = 0;
        sum += int.Parse(_tomlite["services"]["svc_0"]["port"].ToString(), CultureInfo.InvariantCulture);
        sum += int.Parse(_tomlite["services"]["svc_5"]["port"].ToString(), CultureInfo.InvariantCulture);
        sum += int.Parse(_tomlite["services"]["svc_10"]["port"].ToString(), CultureInfo.InvariantCulture);
        sum += int.Parse(_tomlite["services"]["svc_14"]["port"].ToString(), CultureInfo.InvariantCulture);
        sum += _tomlite["meta"]["project"].ToString().Length;
        return sum;
    }

    [Benchmark(Description = "CsToml: 5 nested fields")]
    public int CsToml_Query5()
    {
        int sum = 0;
        sum += (int)_cstoml.RootNode["services"]["svc_0"]["port"].GetInt64();
        sum += (int)_cstoml.RootNode["services"]["svc_5"]["port"].GetInt64();
        sum += (int)_cstoml.RootNode["services"]["svc_10"]["port"].GetInt64();
        sum += (int)_cstoml.RootNode["services"]["svc_14"]["port"].GetInt64();
        sum += _cstoml.RootNode["meta"]["project"].GetString().Length;
        return sum;
    }

    [Benchmark(Description = "Tomlyn: 5 nested fields")]
    public int Tomlyn_Query5()
    {
        int sum = 0;
        var services = (TomlynTable)_tomlyn["services"];
        sum += (int)(long)((TomlynTable)services["svc_0"])["port"];
        sum += (int)(long)((TomlynTable)services["svc_5"])["port"];
        sum += (int)(long)((TomlynTable)services["svc_10"])["port"];
        sum += (int)(long)((TomlynTable)services["svc_14"])["port"];
        sum += ((string)((TomlynTable)_tomlyn["meta"])["project"]).Length;
        return sum;
    }

    [Benchmark(Description = "Tomlet: 5 nested fields")]
    public int Tomlet_Query5()
    {
        int sum = 0;
        var services = _tomlet.GetSubTable("services");
        sum += (int)services.GetSubTable("svc_0").GetLong("port");
        sum += (int)services.GetSubTable("svc_5").GetLong("port");
        sum += (int)services.GetSubTable("svc_10").GetLong("port");
        sum += (int)services.GetSubTable("svc_14").GetLong("port");
        sum += _tomlet.GetSubTable("meta").GetString("project").Length;
        return sum;
    }

    // ------------------------------------------------------------------
    // Deep-path lookups (8-segment paths, tomlite flat vs cursor)
    // ------------------------------------------------------------------

    [Benchmark(Description = "Tomlite: 8-segment path x10 (flat, Deep)")]
    public int Tomlite_DeepPath_Flat()
    {
        int sum = 0;
        for (int i = 0; i < 10; i++)
        {
            sum += _tomliteDeep.Get<int>("deep", $"g{i:D2}", "a", "b", "c", "d", "e", "val");
        }
        return sum;
    }

    [Benchmark(Description = "Tomlite: 8-segment path x10 (cursor chain, Deep)")]
    public int Tomlite_DeepPath_Cursor()
    {
        int sum = 0;
        for (int i = 0; i < 10; i++)
        {
            sum += _tomliteDeep["deep"][$"g{i:D2}"]["a"]["b"]["c"]["d"]["e"]["val"].Get<int>();
        }
        return sum;
    }

    // ------------------------------------------------------------------
    // Single-key access semantics on tomlite (missing-key variants matter:
    // GetOrDefault/TryGet are the recommended defensive read patterns)
    // ------------------------------------------------------------------

    [Benchmark(Description = "Tomlite: flat Get hit (small)")]
    public int Tomlite_FlatHit()
        => _tomliteSmall.Get<int>("app", "workers");

    [Benchmark(Description = "Tomlite: flat TryGet hit (small)")]
    public int Tomlite_FlatTryHit()
        => _tomliteSmall.TryGet<int>(out var v, "app", "workers") ? v : -1;

    [Benchmark(Description = "Tomlite: flat GetOrDefault miss (small)")]
    public int Tomlite_FlatMiss()
        => _tomliteSmall.GetOrDefault(-1, "app", "nope");

    [Benchmark(Description = "Tomlite: raw bytes, no decode (small)")]
    public int Tomlite_RawUtf8()
        => _tomliteSmall.GetRawUtf8("app", "name").Length;

    // ------------------------------------------------------------------
    // Enumeration over parsed documents (struct enumerators)
    // ------------------------------------------------------------------

    [Benchmark(Description = "Tomlite: enumerate table keys (Medium root)")]
    public int Tomlite_IterateKeys()
    {
        int sum = 0;
        foreach (var key in _tomlite["services"].Keys)
        {
            sum += key.Length;
        }
        return sum;
    }

    [Benchmark(Description = "Tomlite: enumerate AoT elements (Large 35KB, pre-parsed)")]
    public int Tomlite_IterateElements()
    {
        int sum = 0;
        foreach (var element in _tomliteLarge["nodes"].Elements)
        {
            sum += element["hostname"].Get<string>().Length;
        }
        return sum;
    }
}
