using BenchmarkDotNet.Attributes;
using CsToml;
using CsTomlDoc = CsToml.TomlDocument;
using TomlynTable = Tomlyn.Model.TomlTable;

namespace Tomlite.Benchmarks;

/// <summary>
/// Serialize (render) benchmarks on already-parsed documents, cross-library.
/// Parse cost is excluded (GlobalSetup parses once).
///
/// Semantics to keep in mind when reading results:
///   * Tomlite Preserve returns a defensive copy of the exact source bytes.
///     It does not re-emit the document, unlike Canonical.
///   * Competitors always re-render the whole model, so their numbers include
///     full serialization work even when nothing changed.
/// </summary>
[MemoryDiagnoser]
public class RenderBenchmarks
{
    private byte[] _medium = null!;
    private string _mediumStr = null!;

    private TomlDocument _tomlite = null!;
    private CsTomlDoc _cstoml = null!;
    private TomlynTable _tomlyn = null!;
    private Tomlet.Models.TomlDocument _tomlet = null!;

    [GlobalSetup]
    public void Setup()
    {
        _mediumStr = TestDataGenerator.GenerateMedium();
        _medium = TestDataGenerator.ToUtf8(_mediumStr);

        _tomlite = TomlDocument.Parse(_medium);
        _cstoml = CsTomlSerializer.Deserialize<CsTomlDoc>(_medium);
        _tomlyn = Tomlyn.TomlSerializer.Deserialize<TomlynTable>(_mediumStr)!;
        _tomlet = new Tomlet.TomlParser().Parse(_mediumStr);
    }

    [GlobalCleanup]
    public void Cleanup() => _tomlite.Dispose();

    [Benchmark(Description = "Tomlite: ToUtf8Bytes(Preserve), unmodified")]
    public int Tomlite_Preserve() => _tomlite.ToUtf8Bytes(TomlWriteMode.Preserve).Length;

    [Benchmark(Description = "Tomlite: ToUtf8Bytes(Canonical), unmodified")]
    public int Tomlite_Canonical() => _tomlite.ToUtf8Bytes(TomlWriteMode.Canonical).Length;

    [Benchmark(Description = "Tomlite: ToTomlString(Preserve), unmodified")]
    public string Tomlite_ToString() => _tomlite.ToTomlString(TomlWriteMode.Preserve);

    [Benchmark(Description = "CsToml: Serialize (Medium)")]
    public int CsToml_Serialize() => CsTomlSerializer.Serialize(_cstoml).Length;

    [Benchmark(Description = "Tomlyn: Serialize (Medium)")]
    public int Tomlyn_Serialize() => Tomlyn.TomlSerializer.Serialize(_tomlyn).Length;

    [Benchmark(Description = "Tomlet: SerializedValue (Medium)")]
    public int Tomlet_Serialize() => _tomlet.SerializedValue.Length;
}
