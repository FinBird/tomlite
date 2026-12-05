using BenchmarkDotNet.Attributes;

namespace Tomlite.Benchmarks;

[MemoryDiagnoser]
public class NameLookupBenchmarks
{
    private const int KeyCount = 6_001;
    private byte[] _source = null!;
    private string[] _keys = null!;
    private TomlDocument _hot = null!;
    private TomlDocument _wide = null!;
    private int _next;

    [GlobalSetup]
    public void Setup()
    {
        (_source, _keys) = TestDataGenerator.GenerateNameLookupSample(KeyCount);
        _hot = TomlDocument.Parse(_source);
        _wide = TomlDocument.Parse(_source);
        for (int i = 0; i < 64; i++) _ = _hot.Get<int>("root");
        // Prewarm broad access independently of the repeated-key document.
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (string key in _keys) _ = _wide.Get<int>(key);
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _hot.Dispose();
        _wide.Dispose();
    }

    [Benchmark]
    public int HotSingleKey() => _hot.Get<int>("root");

    [Benchmark]
    public int BroadLookup()
    {
        int i = _next;
        _next = i + 1 == _keys.Length ? 0 : i + 1;
        return _wide.Get<int>(_keys[i]);
    }

    [Benchmark]
    public int ParseAndWarmSingleKey()
    {
        using var doc = TomlDocument.Parse(_source);
        int total = 0;
        for (int i = 0; i < 16; i++) total += doc.Get<int>("root");
        return total;
    }
}
