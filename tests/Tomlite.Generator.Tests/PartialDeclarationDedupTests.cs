using Xunit;

namespace Tomlite.Generator.Tests;

/// <summary>
/// Locks the partial-declaration dedup contract: a partial type whose parts
/// both carry [TomlSerializable] yields exactly one companion — with the
/// members of every part included — and no diagnostics. This guards the
/// (syntax tree, span start) value match in IsPrimaryAttributedDeclaration,
/// which must not depend on red-node instance identity. The two parts live in
/// separate syntax trees (like two files) and start at the same span offset,
/// the case where anything weaker than tree identity could double-emit.
/// </summary>
public sealed class PartialDeclarationDedupTests
{
    private const string PartOneSource = """
        using Tomlite;

        namespace Sample
        {
            [TomlSerializable]
            public partial class Split
            {
                public int A { get; set; }
                public string Name { get; set; }
            }
        }
        """;

    private const string PartTwoSource = """
        using Tomlite;

        namespace Sample
        {
            [TomlSerializable]
            public partial class Split
            {
                public long Id { get; set; }
                public double Ratio { get; set; }
            }
        }
        """;

    [Fact]
    public void OneAttributedPartCompilesWithMembersFromBothParts()
    {
        string secondPart = PartTwoSource.Replace("[TomlSerializable]", "");
        var result = GeneratorTestHarness.Run(PartOneSource, secondPart);
        Assert.Empty(result.Diagnostics);
        string generated = GeneratorTestHarness.GeneratedTree(result, "Sample.Split.Tomlite.g.cs").GetText().ToString();
        Assert.Contains("result.A =", generated);
        Assert.Contains("result.Id =", generated);
    }

    [Fact]
    public void BothAttributedPartsEmitExactlyOneCompanionWithAllMembers()
    {
        var result = GeneratorTestHarness.RunAllowingInputDiagnostics(PartOneSource, PartTwoSource);

        // The merged shape is fully supported, so nothing is reported at all.
        Assert.Empty(result.Diagnostics);

        // Exactly one companion for the merged type, plus the injected marker.
        var companionHints = GeneratorTestHarness.GeneratedHintNames(result)
            .Where(hint => hint.EndsWith(".Tomlite.g.cs", StringComparison.Ordinal))
            .ToArray();
        var hint = Assert.Single(companionHints);
        Assert.Equal(GeneratorTestHarness.CompanionHint("Sample.Split"), hint);
        Assert.Contains("TomlSerializableAttribute.g.cs", GeneratorTestHarness.GeneratedHintNames(result));

        // The single companion maps the members declared on both parts.
        var generated = GeneratorTestHarness
            .GeneratedTree(result, "Sample.Split.Tomlite.g.cs")
            .GetText()
            .ToString();
        Assert.Contains("result.A = node[\"A\"].Get<int>(default);", generated);
        Assert.Contains("result.Name = node[\"Name\"].Get<string>(default);", generated);
        Assert.Contains("result.Id = node[\"Id\"].Get<long>(default);", generated);
        Assert.Contains("result.Ratio = node[\"Ratio\"].Get<double>(default);", generated);
    }
}
