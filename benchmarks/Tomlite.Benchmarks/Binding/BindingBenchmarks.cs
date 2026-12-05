using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;

namespace Tomlite.Benchmarks;

[MemoryDiagnoser]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class BindingBenchmarks
{
    [Params("Small", "Medium", "Large")]
    public string Size { get; set; } = "Small";
    private byte[] _utf8 = null!;
    private TomlDocument _document = null!;
    private ExtremeServiceConfig _model = null!;

    [GlobalSetup]
    public void Setup()
    {
        var (endpoints, workers) = Size switch { "Small" => (5, 4), "Medium" => (50, 20), _ => (500, 100) };
        _model = ExtremeData.Create(endpoints, workers);
        using var doc = TomlDocument.Create();
        doc.Write(_model);
        _utf8 = doc.ToUtf8Bytes(TomlWriteMode.Preserve);
        _document = TomlDocument.Parse(_utf8);
        Verify(HandWrittenExtremeBinder.Read(_document.Root));
        Verify(_document.Read(ExtremeServiceConfig.Codec));
        Verify(_document.Read<ExtremeServiceConfig>());
#if TOMLITE_GENERATOR_BENCHMARKS
        Verify(ExtremeServiceConfigTomlite.Read(_document.Root));
#endif
        using var hand = TomlDocument.Create();
        HandWrittenExtremeBinder.Write(hand.Root, _model);
        Verify(hand.Read<ExtremeServiceConfig>());
#if TOMLITE_GENERATOR_BENCHMARKS
        using var generated = TomlDocument.Create();
        ExtremeServiceConfigTomlite.Write(generated.Root, _model);
        Verify(generated.Read<ExtremeServiceConfig>());
#endif
    }

    private void Verify(ExtremeServiceConfig value)
    {
        using var doc = TomlDocument.Create();
        doc.Write(value);
        using var expected = TomlDocument.Create();
        expected.Write(_model);
        if (!doc.ToUtf8Bytes(TomlWriteMode.Canonical).AsSpan().SequenceEqual(expected.ToUtf8Bytes(TomlWriteMode.Canonical)))
            throw new InvalidOperationException("A binder failed the complete nine-type round trip.");
    }

    [GlobalCleanup]
    public void Cleanup() => _document.Dispose();

    [Benchmark(Baseline = true), BenchmarkCategory("ParseBind")]
    public ExtremeServiceConfig HandWritten_ParseBind()
    {
        using var doc = TomlDocument.Parse(_utf8);
        return HandWrittenExtremeBinder.Read(doc.Root);
    }
    [Benchmark, BenchmarkCategory("ParseBind")]
    public ExtremeServiceConfig Codec_ParseBind()
    {
        using var doc = TomlDocument.Parse(_utf8);
        return doc.Read(ExtremeServiceConfig.Codec);
    }
    [Benchmark, BenchmarkCategory("ParseBind")]
    public ExtremeServiceConfig Codable_ParseBind()
    {
        using var doc = TomlDocument.Parse(_utf8);
        return doc.Read<ExtremeServiceConfig>();
    }
#if TOMLITE_GENERATOR_BENCHMARKS
    [Benchmark, BenchmarkCategory("ParseBind")]
    public ExtremeServiceConfig Generated_ParseBind()
    {
        using var doc = TomlDocument.Parse(_utf8);
        return ExtremeServiceConfigTomlite.Read(doc.Root);
    }
#endif

    [Benchmark(Baseline = true), BenchmarkCategory("Bind")]
    public ExtremeServiceConfig HandWritten_Bind() => HandWrittenExtremeBinder.Read(_document.Root);
    [Benchmark, BenchmarkCategory("Bind")]
    public ExtremeServiceConfig Codec_Bind() => _document.Read(ExtremeServiceConfig.Codec);
    [Benchmark, BenchmarkCategory("Bind")]
    public ExtremeServiceConfig Codable_Bind() => _document.Read<ExtremeServiceConfig>();
#if TOMLITE_GENERATOR_BENCHMARKS
    [Benchmark, BenchmarkCategory("Bind")]
    public ExtremeServiceConfig Generated_Bind() => ExtremeServiceConfigTomlite.Read(_document.Root);
#endif

    [Benchmark(Baseline = true), BenchmarkCategory("WritePreserve")]
    public byte[] HandWritten_Write()
    {
        using var doc = TomlDocument.Create();
        HandWrittenExtremeBinder.Write(doc.Root, _model);
        return doc.ToUtf8Bytes(TomlWriteMode.Preserve);
    }
    [Benchmark, BenchmarkCategory("WritePreserve")]
    public byte[] Codec_Write()
    {
        using var doc = TomlDocument.Create();
        doc.Write(_model, ExtremeServiceConfig.Codec);
        return doc.ToUtf8Bytes(TomlWriteMode.Preserve);
    }
    [Benchmark, BenchmarkCategory("WritePreserve")]
    public byte[] Codable_Write()
    {
        using var doc = TomlDocument.Create();
        doc.Write(_model);
        return doc.ToUtf8Bytes(TomlWriteMode.Preserve);
    }
#if TOMLITE_GENERATOR_BENCHMARKS
    [Benchmark, BenchmarkCategory("WritePreserve")]
    public byte[] Generated_Write()
    {
        using var doc = TomlDocument.Create();
        ExtremeServiceConfigTomlite.Write(doc.Root, _model);
        return doc.ToUtf8Bytes(TomlWriteMode.Preserve);
    }
#endif
}
