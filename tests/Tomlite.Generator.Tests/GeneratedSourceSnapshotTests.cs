using Xunit;

namespace Tomlite.Generator.Tests;

/// <summary>
/// Snapshot tests for the generator's emitted source text: run the generator
/// in-process over ad-hoc inputs and compare the generated code byte-for-byte
/// (after line-ending normalization) with the constants in ExpectedSnapshots.
/// Inputs deliberately cover: the full supported type matrix, a type with
/// unsupported members, an empty type, a global-namespace struct, nested
/// namespace declarations, and inherited members.
/// </summary>
public sealed class GeneratedSourceSnapshotTests
{
    private const string FullMatrixSource = """
        using Tomlite;

        namespace Sample
        {
            [TomlSerializable]
            public sealed class Config
            {
                public bool Enabled { get; set; }
                public int Count { get; set; }
                public long Size { get; set; }
                public float Ratio { get; set; }
                public double Weight { get; set; }
                public string Owner { get; set; }
                public bool[] Flags { get; set; }
                public int[] Ports { get; set; }
                public long[] Ids { get; set; }
                public float[] Ratios { get; set; }
                public double[] Weights { get; set; }
                public string[] Tags { get; set; }
            }
        }
        """;

    private const string EmptyClassSource = """
        using Tomlite;

        namespace Sample
        {
            [TomlSerializable]
            public class Empty
            {
            }
        }
        """;

    private const string UnsupportedMembersSource = """
        using Tomlite;

        namespace Sample
        {
            [TomlSerializable]
            public class Mixed
            {
                public System.Action When { get; set; }
                public System.Guid Id { get; set; }
                public string[,] Grid { get; set; }
                public string Ok { get; set; }
            }
        }
        """;

    private const string GlobalNamespaceStructSource = """
        using Tomlite;

        [TomlSerializable]
        public struct Point
        {
            public int X { get; set; }
            public int Y { get; set; }
        }
        """;

    private const string NestedNamespaceSource = """
        using Tomlite;

        namespace A
        {
            namespace B
            {
                [TomlSerializable]
                public class Deep
                {
                    public int X { get; set; }
                    public string Name { get; set; }
                }
            }
        }
        """;

    private const string InheritedMembersSource = """
        using Tomlite;

        namespace Sample
        {
            public class Base
            {
                public int BaseValue { get; set; }
                public System.Guid Id { get; set; }
            }

            [TomlSerializable]
            public class Derived : Base
            {
                public string Name { get; set; }
            }
        }
        """;

    [Fact]
    public void MarkerAttributeIsInjected()
    {
        var result = GeneratorTestHarness.Run(string.Empty);

        var tree = GeneratorTestHarness.GeneratedTree(result, "TomlSerializableAttribute.g.cs");

        Assert.Equal(
            GeneratorTestHarness.NormalizeLineEndings(ExpectedSnapshots.MarkerAttribute),
            tree.GetText().ToString());
    }

    [Fact]
    public void FullMatrixClassMatchesSnapshot()
    {
        var result = GeneratorTestHarness.Run(FullMatrixSource);

        // A fully supported type emits no diagnostics at all.
        Assert.Empty(result.Diagnostics);

        var tree = GeneratorTestHarness.GeneratedTree(result, "Sample.Config.Tomlite.g.cs");
        Assert.Equal(
            GeneratorTestHarness.NormalizeLineEndings(ExpectedSnapshots.FullMatrixClass),
            tree.GetText().ToString());
    }

    [Fact]
    public void EmptyClassMatchesSnapshot()
    {
        var result = GeneratorTestHarness.Run(EmptyClassSource);

        Assert.Empty(result.Diagnostics);

        var tree = GeneratorTestHarness.GeneratedTree(result, "Sample.Empty.Tomlite.g.cs");
        Assert.Equal(
            GeneratorTestHarness.NormalizeLineEndings(ExpectedSnapshots.EmptyClass),
            tree.GetText().ToString());
    }

    [Fact]
    public void UnsupportedMembersAreExcludedAndReported()
    {
        var result = GeneratorTestHarness.Run(UnsupportedMembersSource);

        var excluded = result.Diagnostics.Where(d => d.Id == "TOML0001").ToArray();
        Assert.Equal(3, excluded.Length);
        Assert.All(excluded, d => Assert.Contains("The member was excluded", d.GetMessage()));
        Assert.Contains(excluded, d => d.GetMessage().Contains("'When'") && d.GetMessage().Contains("System.Action"));
        Assert.Contains(excluded, d => d.GetMessage().Contains("'Id'") && d.GetMessage().Contains("System.Guid"));
        Assert.Contains(excluded, d => d.GetMessage().Contains("'Grid'") && d.GetMessage().Contains("string[*,*]"));

        var tree = GeneratorTestHarness.GeneratedTree(result, "Sample.Mixed.Tomlite.g.cs");
        Assert.Equal(
            GeneratorTestHarness.NormalizeLineEndings(ExpectedSnapshots.UnsupportedMembers),
            tree.GetText().ToString());
    }

    [Fact]
    public void GlobalNamespaceStructMatchesSnapshot()
    {
        var result = GeneratorTestHarness.Run(GlobalNamespaceStructSource);

        Assert.Empty(result.Diagnostics);

        var tree = GeneratorTestHarness.GeneratedTree(result, "Point.Tomlite.g.cs");
        Assert.Equal(
            GeneratorTestHarness.NormalizeLineEndings(ExpectedSnapshots.GlobalNamespaceStruct),
            tree.GetText().ToString());
    }

    [Fact]
    public void NestedNamespaceTypeMatchesSnapshot()
    {
        var result = GeneratorTestHarness.Run(NestedNamespaceSource);

        Assert.Empty(result.Diagnostics);

        var tree = GeneratorTestHarness.GeneratedTree(result, "A.B.Deep.Tomlite.g.cs");
        Assert.Equal(
            GeneratorTestHarness.NormalizeLineEndings(ExpectedSnapshots.NestedNamespaceType),
            tree.GetText().ToString());
    }

    [Fact]
    public void InheritedMembersFollowDeclarationOrder()
    {
        var result = GeneratorTestHarness.Run(InheritedMembersSource);

        // The unsupported inherited member is reported; the supported one flows through.
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Id == "TOML0001");
        Assert.Contains("'Id'", diagnostic.GetMessage());

        var tree = GeneratorTestHarness.GeneratedTree(result, "Sample.Derived.Tomlite.g.cs");
        Assert.Equal(
            GeneratorTestHarness.NormalizeLineEndings(ExpectedSnapshots.InheritedMembers),
            tree.GetText().ToString());
    }

    [Fact]
    public void InternalTypeEmitsInternalCompanionAndCompiles()
    {
        var result = GeneratorTestHarness.Run("""
            using Tomlite;

            namespace Sample
            {
                [TomlSerializable]
                internal sealed class Secret
                {
                    public int Count { get; set; }
                    public string[] Items { get; set; }
                }
            }
            """);

        Assert.Empty(result.Diagnostics);
        var generated = GeneratorTestHarness.GeneratedTree(result, "Sample.Secret.Tomlite.g.cs").GetText().ToString();
        Assert.Contains("internal static class SecretTomlite", generated);
        Assert.Contains("internal static global::Sample.Secret Read(", generated);
        Assert.Contains("internal static void Write(", generated);
        Assert.DoesNotContain("public static class SecretTomlite", generated);
    }

    [Fact]
    public void KeywordIdentifiersAreEscapedInCSharpAndPreservedInTomlKeys()
    {
        var result = GeneratorTestHarness.Run("""
            using Tomlite;

            namespace @event
            {
                [TomlSerializable]
                public sealed class @class
                {
                    public string @event { get; set; }
                    public float @float { get; set; }
                    public int[] @params { get; set; }
                }
            }
            """);

        Assert.Empty(result.Diagnostics);
        var generated = GeneratorTestHarness.GeneratedTree(result, "event.class.Tomlite.g.cs").GetText().ToString();
        Assert.Contains("namespace @event", generated);
        Assert.Contains("public static class classTomlite", generated);
        Assert.Contains("global::@event.@class", generated);
        Assert.Contains("result.@event = node[\"event\"].Get<string>(default);", generated);
        Assert.Contains("var member1 = value.@float;", generated);
        Assert.Contains("node[\"float\"] = (double)member1;", generated);
        Assert.Contains("var member2 = value.@params;", generated);
        Assert.Contains("node[\"params\"].SetArray(member2);", generated);
        Assert.Contains("result.@params = arrayValue;", generated);
    }
}
