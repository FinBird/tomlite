using BenchmarkDotNet.Attributes;
using CsToml;
using CsTomlDoc = CsToml.TomlDocument;
using TomlynTable = Tomlyn.Model.TomlTable;

namespace Tomlite.Benchmarks;

/// <summary>
/// Batch throughput: parse many small documents sequentially and in parallel.
/// One benchmark operation covers the whole batch, so per-doc numbers are Mean / count.
///
/// The parallel rows exist because Tomlite documents are read-safe concurrently once
/// parsed, and parsing independent inputs touches no shared state; CsToml is included
/// as the other byte-entry engine. Tomlyn/Tomlet are string-entry and slower to begin
/// with, so only sequential rows are kept for them (the parallel story does not change
/// the ranking, it only multiplies it).
/// </summary>
[MemoryDiagnoser]
public class BatchParseBenchmarks
{
    private const int Count = 1000;

    private byte[][] _tomliteBytes = null!;
    private byte[][] _cstomlBytes = null!;
    private string[] _tomlynStrings = null!;
    private string[] _tomletStrings = null!;

    [GlobalSetup]
    public void Setup()
    {
        string sample = TestDataGenerator.GenerateSmall();
        byte[] sampleBytes = TestDataGenerator.ToUtf8(sample);

        _tomliteBytes = new byte[Count][];
        _cstomlBytes = new byte[Count][];
        _tomlynStrings = new string[Count];
        _tomletStrings = new string[Count];

        for (int i = 0; i < Count; i++)
        {
            // Each row gets its own byte[] copy: libraries own their input and the
            // parallel rows must not share one buffer across threads for cache-fairness.
            var copy = new byte[sampleBytes.Length];
            sampleBytes.CopyTo(copy, 0);
            _tomliteBytes[i] = copy;
            _cstomlBytes[i] = copy;
            _tomlynStrings[i] = sample;
            _tomletStrings[i] = sample;
        }
    }

    // ------------------------------------------------------------------
    // Sequential
    // ------------------------------------------------------------------

    [Benchmark(Description = "Tomlite: sequential 1000 docs")]
    public int Tomlite_Sequential()
    {
        int sum = 0;
        for (int i = 0; i < Count; i++)
        {
            using var doc = TomlDocument.Parse(_tomliteBytes[i]);
            sum += doc.Get<int>("app", "workers");
        }
        return sum;
    }

    [Benchmark(Description = "CsToml: sequential 1000 docs")]
    public int CsToml_Sequential()
    {
        int sum = 0;
        for (int i = 0; i < Count; i++)
        {
            var doc = CsTomlSerializer.Deserialize<CsTomlDoc>(_cstomlBytes[i]);
            sum += (int)doc.RootNode["app"]["workers"].GetInt64();
        }
        return sum;
    }

    [Benchmark(Description = "Tomlyn: sequential 1000 docs")]
    public int Tomlyn_Sequential()
    {
        int sum = 0;
        for (int i = 0; i < Count; i++)
        {
            var table = Tomlyn.TomlSerializer.Deserialize<TomlynTable>(_tomlynStrings[i]);
            var app = (TomlynTable)table!["app"];
            sum += (int)(long)app["workers"];
        }
        return sum;
    }

    [Benchmark(Description = "Tomlet: sequential 1000 docs")]
    public int Tomlet_Sequential()
    {
        int sum = 0;
        var parser = new Tomlet.TomlParser();
        for (int i = 0; i < Count; i++)
        {
            var doc = parser.Parse(_tomletStrings[i]);
            var app = doc.GetSubTable("app");
            sum += (int)app.GetLong("workers");
        }
        return sum;
    }

    // ------------------------------------------------------------------
    // Parallel (byte-entry engines)
    // ------------------------------------------------------------------

    [Benchmark(Description = "Tomlite: Parallel.For 1000 docs")]
    public int Tomlite_Parallel() => ParallelSum(_tomliteBytes, static bytes =>
    {
        using var doc = TomlDocument.Parse(bytes);
        return doc.Get<int>("app", "workers");
    });

    [Benchmark(Description = "CsToml: Parallel.For 1000 docs")]
    public int CsToml_Parallel() => ParallelSum(_cstomlBytes, static bytes =>
    {
        var doc = CsTomlSerializer.Deserialize<CsTomlDoc>(bytes);
        return (int)doc.RootNode["app"]["workers"].GetInt64();
    });

    private static int ParallelSum(byte[][] inputs, Func<byte[], int> body)
    {
        int sum = 0;
        Parallel.For(0, inputs.Length,
            () => 0,
            (i, _, local) => local + body(inputs[i]),
            local => Interlocked.Add(ref sum, local));
        return sum;
    }
}
