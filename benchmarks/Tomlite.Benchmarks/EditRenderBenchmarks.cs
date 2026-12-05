using BenchmarkDotNet.Attributes;
using TomlynTable = Tomlyn.Model.TomlTable;

namespace Tomlite.Benchmarks;

/// <summary>
/// Edit + render benchmarks on tomlite: the lossless-edit pipeline (edit commits
/// re-parse the patched candidate bytes; Preserve render copies source, Canonical
/// re-renders), cross-checked against competitors' idiomatic mutate+serialize.
///
/// Key semantics reflected here (see docs/API.md):
///   * ToUtf8Bytes(Preserve) copies the source bytes without re-rendering them.
///     Here the unmodified rows include parsing; RenderBenchmarks isolates pure rendering.
///   * doc["a"]["b"] = v commits one patch per assignment (read-your-own-writes);
///     Edit(tx => ...) stages all patches and commits once. Different semantics, so
///     both are measured — do not compare them as "same thing, different speed".
///   * The two "pre-parsed" rows measure commit machinery alone on a document parsed
///     in GlobalSetup (the other rows parse per operation, which dominates their time);
///     their steady state is same-value rewrites (the first BDN invocation performs
///     the only real transition).
/// </summary>
[MemoryDiagnoser]
public class EditRenderBenchmarks
{
    private byte[] _editBytes = null!;
    private string _editStr = null!;
    private byte[] _medium = null!;
    private string _mediumStr = null!;

    private TomlDocument _tomliteMedium = null!;
    private TomlDocument _tomliteSmallPreParsed = null!;
    private Tomlet.Models.TomlDocument _tomletMedium = null!;
    private TomlynTable _tomlynMedium = null!;

    [GlobalSetup]
    public void Setup()
    {
        _editStr = TestDataGenerator.EditSample;
        _editBytes = TestDataGenerator.ToUtf8(_editStr);
        _mediumStr = TestDataGenerator.GenerateMedium();
        _medium = TestDataGenerator.ToUtf8(_mediumStr);

        _tomliteMedium = TomlDocument.Parse(_medium);
        _tomliteSmallPreParsed = TomlDocument.Parse(TestDataGenerator.ToUtf8(TestDataGenerator.GenerateSmall()));
        _tomletMedium = new Tomlet.TomlParser().Parse(_mediumStr);
        _tomlynMedium = Tomlyn.TomlSerializer.Deserialize<TomlynTable>(_mediumStr)!;
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _tomliteMedium.Dispose();
        _tomliteSmallPreParsed.Dispose();
    }

    // ------------------------------------------------------------------
    // Lossless edit: single value replacement
    // ------------------------------------------------------------------

    [Benchmark(Description = "Tomlite: indexer edit x1 (small, in-place comment kept)")]
    public int Tomlite_Edit1()
    {
        using var doc = TomlDocument.Parse(_editBytes);
        doc["server"]["port"] = 9090L;
        return doc.Version;
    }

    [Benchmark(Description = "Tomlite: indexer edit x1 + Preserve render")]
    public int Tomlite_Edit1_PreserveRender()
    {
        using var doc = TomlDocument.Parse(_editBytes);
        doc["server"]["port"] = 9090L;
        return doc.ToUtf8Bytes(TomlWriteMode.Preserve).Length;
    }

    [Benchmark(Description = "Tomlite: Edit tx x10 upserts + Preserve render (small)")]
    public int Tomlite_Edit10()
    {
        using var doc = TomlDocument.Parse(_editBytes);
        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "server", "port" }, 9090L);
            tx.Upsert(new[] { "server", "host" }, "0.0.0.0");
            tx.Upsert(new[] { "application", "version" }, "2.2.0");
            tx.Upsert(new[] { "application", "debug_mode" }, false);
            tx.Upsert(new[] { "server", "max_workers" }, 32);
            tx.Upsert(new[] { "server", "cache", "cluster_mode" }, true);
            tx.Upsert(new[] { "server", "keep_alive_timeout" }, 30.0);
            tx.Upsert(new[] { "application", "environment" }, "production");
            tx.Upsert(new[] { "server", "cache", "redis_url" }, "redis://10.0.0.9");
            tx.Upsert(new[] { "application", "name" }, "Renamed App");
        });
        return doc.ToUtf8Bytes(TomlWriteMode.Preserve).Length;
    }

    [Benchmark(Description = "Tomlite: Batch x10 indexer writes (small)")]
    public int Tomlite_Batch10()
    {
        using var doc = TomlDocument.Parse(_editBytes);
        doc.Batch(d =>
        {
            d["server"]["port"] = 9090L;
            d["server"]["host"] = "0.0.0.0";
            d["application"]["version"] = "2.2.0";
            d["application"]["debug_mode"] = false;
            d["server"]["max_workers"] = 32;
            d["server"]["cache"]["cluster_mode"] = true;
            d["server"]["keep_alive_timeout"] = 30.0;
            d["application"]["environment"] = "production";
            d["server"]["cache"]["redis_url"] = "redis://10.0.0.9";
            d["application"]["name"] = "Renamed App";
        });
        return doc.Version;
    }

    // ------------------------------------------------------------------
    // Commit machinery on a pre-parsed document (no parse in the measured call).
    // Same 20 existing keys rewritten through both commit models; the steady state
    // is same-value rewrites (see class doc). Semantics still differ: one atomic
    // commit vs 20 incremental commits.
    // ------------------------------------------------------------------

    [Benchmark(Description = "Tomlite: Edit tx 20 upserts, pre-parsed (one commit)")]
    public int Tomlite_EditTx20_PreParsed()
    {
        _tomliteSmallPreParsed.Edit(tx =>
        {
            tx.Upsert(new[] { "app", "name" }, "tomlite-benchmark");
            tx.Upsert(new[] { "app", "version" }, "1.0.0");
            tx.Upsert(new[] { "app", "environment" }, "production");
            tx.Upsert(new[] { "app", "debug" }, false);
            tx.Upsert(new[] { "app", "workers" }, 8);
            tx.Upsert(new[] { "app", "timeout_seconds" }, 30.5);
            tx.Upsert(new[] { "database", "server" }, "192.168.1.100");
            tx.Upsert(new[] { "database", "port" }, 5432);
            tx.Upsert(new[] { "database", "database" }, "benchmark_db");
            tx.Upsert(new[] { "database", "pool_size" }, 50);
            tx.Upsert(new[] { "database", "ssl" }, true);
            tx.Upsert(new[] { "cache", "enabled" }, true);
            tx.Upsert(new[] { "cache", "ttl" }, 3600);
            tx.Upsert(new[] { "logging", "level" }, "Information");
            tx.Upsert(new[] { "logging", "path" }, "/var/log/app.log");
            tx.Upsert(new[] { "logging", "console" }, true);
            tx.Upsert(new[] { "logging", "json_format" }, false);
            tx.Upsert(new[] { "features", "enable_metrics" }, true);
            tx.Upsert(new[] { "features", "enable_tracing" }, false);
            tx.Upsert(new[] { "features", "sample_rate" }, 0.05);
        });
        return _tomliteSmallPreParsed.Version;
    }

    [Benchmark(Description = "Tomlite: 20 immediate indexer writes, pre-parsed (20 commits)")]
    public int Tomlite_Indexer20_PreParsed()
    {
        var d = _tomliteSmallPreParsed;
        d["app"]["name"] = "tomlite-benchmark";
        d["app"]["version"] = "1.0.0";
        d["app"]["environment"] = "production";
        d["app"]["debug"] = false;
        d["app"]["workers"] = 8;
        d["app"]["timeout_seconds"] = 30.5;
        d["database"]["server"] = "192.168.1.100";
        d["database"]["port"] = 5432;
        d["database"]["database"] = "benchmark_db";
        d["database"]["pool_size"] = 50;
        d["database"]["ssl"] = true;
        d["cache"]["enabled"] = true;
        d["cache"]["ttl"] = 3600;
        d["logging"]["level"] = "Information";
        d["logging"]["path"] = "/var/log/app.log";
        d["logging"]["console"] = true;
        d["logging"]["json_format"] = false;
        d["features"]["enable_metrics"] = true;
        d["features"]["enable_tracing"] = false;
        d["features"]["sample_rate"] = 0.05;
        return d.Version;
    }

    // ------------------------------------------------------------------
    // Edit competitors (same two-field edit on the same document)
    // ------------------------------------------------------------------

    [Benchmark(Description = "Tomlyn: mutate 2 fields + Serialize (lossy)")]
    public int Tomlyn_Edit2()
    {
        var model = Tomlyn.TomlSerializer.Deserialize<TomlynTable>(_editStr);
        var srv = (TomlynTable)model!["server"];
        srv["port"] = 9090L;
        srv["host"] = "0.0.0.0";
        return Tomlyn.TomlSerializer.Serialize(model).Length;
    }

    [Benchmark(Description = "Tomlet: mutate 2 fields + SerializedValue (lossy)")]
    public int Tomlet_Edit2()
    {
        var doc = new Tomlet.TomlParser().Parse(_editStr);
        var srv = doc.GetSubTable("server");
        srv.Put("port", 9090L);
        srv.Put("host", "0.0.0.0");
        return doc.SerializedValue.Length;
    }

    // ------------------------------------------------------------------
    // Render: Preserve vs Canonical on a modified medium document
    // ------------------------------------------------------------------

    [Benchmark(Description = "Tomlite: edit 1 + Preserve render (Medium)")]
    public int Tomlite_Medium_Preserve()
    {
        using var doc = TomlDocument.Parse(_medium);
        doc["meta"]["project"] = "edited";
        return doc.ToUtf8Bytes(TomlWriteMode.Preserve).Length;
    }

    [Benchmark(Description = "Tomlite: edit 1 + Canonical render (Medium)")]
    public int Tomlite_Medium_Canonical()
    {
        using var doc = TomlDocument.Parse(_medium);
        doc["meta"]["project"] = "edited";
        return doc.ToUtf8Bytes(TomlWriteMode.Canonical).Length;
    }

    [Benchmark(Description = "Tomlite: Canonical render, unmodified (Medium)")]
    public int Tomlite_Medium_Canonical_NoEdit()
    {
        using var doc = TomlDocument.Parse(_medium);
        return doc.ToUtf8Bytes(TomlWriteMode.Canonical).Length;
    }

    [Benchmark(Description = "Tomlet: SerializedValue, unmodified (Medium)")]
    public int Tomlet_Medium_Serialize()
        => _tomletMedium.SerializedValue.Length;

    [Benchmark(Description = "Tomlyn: Serialize, unmodified (Medium)")]
    public int Tomlyn_Medium_Serialize()
        => Tomlyn.TomlSerializer.Serialize(_tomlynMedium).Length;

    [Benchmark(Description = "Tomlite: Preserve render, unmodified (Medium, source copy)")]
    public int Tomlite_Medium_Preserve_NoEdit()
    {
        using var doc = TomlDocument.Parse(_medium);
        return doc.ToUtf8Bytes(TomlWriteMode.Preserve).Length;
    }

    [Benchmark(Description = "Tomlite: AppendTable + 3 keys + Preserve render (small)")]
    public int Tomlite_AppendTable()
    {
        using var doc = TomlDocument.Parse(_editBytes);
        var element = doc["servers"].AppendTable();
        element["name"] = "edge-9";
        element["ip"] = "10.0.0.9";
        element["ports"].SetArray([9000, 9001]);
        return doc.ToUtf8Bytes(TomlWriteMode.Preserve).Length;
    }
}
