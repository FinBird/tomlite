using Tomlite.Fuzz;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Deterministic randomized compatibility tests: the fuzz project's grammar-aware
/// generator + random edit engine driven with FIXED seeds, so CI exercises the same
/// random feature/edit space on every run (deterministic → reproducible failures).
/// The fuzzer's --gentest mode runs the same engine with arbitrary seeds at scale.
/// </summary>
public class RandomizedCompatibilityTests
{
    public static TheoryData<int> Seeds => [1, 0x9E37, 42, 1337, 2024];

    [Theory]
    [MemberData(nameof(Seeds))]
    public void RandomStyleAndEditSequences_KeepDocumentConsistent(int seed)
    {
        var random = new Random(seed);

        // Two rounds per seed: one tiny doc with many edits, one small doc with fewer.
        GenTest.RunRound(random, GenTest.AllStyles[seed % GenTest.AllStyles.Length], 600, 30);
        GenTest.RunRound(random, GenTest.AllStyles[(seed + 3) % GenTest.AllStyles.Length], 4 * 1024, 10);
    }

    [Fact]
    public void EveryStyle_PassesAtSmallScale()
    {
        var random = new Random(0x5EED);
        foreach (var style in GenTest.AllStyles)
        {
            GenTest.RunRound(random, style, 2 * 1024, 12);
        }
    }
}
