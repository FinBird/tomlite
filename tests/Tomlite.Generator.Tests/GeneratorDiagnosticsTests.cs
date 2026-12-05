using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Tomlite.Generator.Tests;

/// <summary>
/// Locks the generator's compile-time diagnostics: TOML0001 for excluded members
/// (with the exact application location), TOML0002 for type shapes that get no
/// code at all.
/// </summary>
public sealed class GeneratorDiagnosticsTests
{
    [Fact]
    public void UnsupportedMemberTypeReportsToml0001WithLocation()
    {
        var result = GeneratorTestHarness.Run("""
            using Tomlite;

            namespace Diag
            {
                [TomlSerializable]
                public class C
                {
                    public string Ok { get; set; }
                    public System.Guid Identifier { get; set; }
                }
            }
            """);

        var diagnostic = Assert.Single(result.Diagnostics, d => d.Id == "TOML0001");
        Assert.Contains("'Identifier'", diagnostic.GetMessage());
        Assert.Contains("System.Guid", diagnostic.GetMessage());
        Assert.Contains("'Diag.C'", diagnostic.GetMessage());
        Assert.Contains("member type is not supported", diagnostic.GetMessage());

        // The squiggle lands on the offending property declaration.
        var tree = (Microsoft.CodeAnalysis.SyntaxTree)diagnostic.Location.SourceTree!;
        var declaration = tree.GetRoot()
            .DescendantNodes()
            .OfType<PropertyDeclarationSyntax>()
            .Single(property => property.Identifier.ValueText == "Identifier");
        Assert.Equal(declaration.Span, diagnostic.Location.SourceSpan);
    }

    [Fact]
    public void ReadOnlyAndPrivateSetterMembersReportToml0001WhileInitOnlyIsSupported()
    {
        var result = GeneratorTestHarness.Run("""
            using Tomlite;

            namespace Diag
            {
                [TomlSerializable]
                public class C
                {
                    public int Ok { get; set; }
                    public int Frozen { get; init; }
                    public int PrivateSet { get; private set; }
                    public int Computed => Ok * 2;
                }
            }
            """);

        var messages = result.Diagnostics
            .Where(d => d.Id == "TOML0001")
            .Select(d => d.GetMessage())
            .ToArray();

        Assert.DoesNotContain(messages, m => m.Contains("'Frozen'"));
        Assert.Contains(messages, m => m.Contains("'PrivateSet'") && m.Contains("setter is not public"));
        Assert.Contains(messages, m => m.Contains("'Computed'") && m.Contains("no setter"));
        Assert.Equal(2, messages.Length);

        var generated = GeneratorTestHarness.GeneratedTree(result, "Diag.C.Tomlite.g.cs").GetText().ToString();
        Assert.Contains("Frozen = __init", generated);
    }

    [Fact]
    public void TomlIgnoreSuppressesToml0001ForUnsupportedMember()
    {
        var result = GeneratorTestHarness.Run("""
            using System;
            using Tomlite;

            namespace Diag
            {
                [TomlSerializable]
                public class C
                {
                    public int Ok { get; set; }

                    [TomlIgnore]
                    public Action Callback { get; set; }
                }
            }
            """);

        Assert.Empty(result.Diagnostics);
        var generated = GeneratorTestHarness.GeneratedTree(result, "Diag.C.Tomlite.g.cs").GetText().ToString();
        Assert.DoesNotContain("Callback", generated);
    }

    [Fact]
    public void GenericTypeIsSkippedWithToml0002()
    {
        var result = GeneratorTestHarness.Run("""
            using Tomlite;

            namespace Diag
            {
                [TomlSerializable]
                public class G<T>
                {
                    public int X { get; set; }
                }
            }
            """);

        var diagnostic = Assert.Single(result.Diagnostics, d => d.Id == "TOML0002");
        Assert.Contains("'Diag.G'", diagnostic.GetMessage());
        Assert.Contains("generic types are not supported", diagnostic.GetMessage());

        // No companion tree for the skipped type; the marker attribute is still injected.
        var generatedHints = GeneratorTestHarness.GeneratedHintNames(result);
        Assert.DoesNotContain(GeneratorTestHarness.CompanionHint("Diag.G"), generatedHints);
        Assert.Contains("TomlSerializableAttribute.g.cs", generatedHints);
    }

    [Fact]
    public void TypeWithoutParameterlessConstructorIsSkippedWithToml0002()
    {
        var result = GeneratorTestHarness.Run("""
            using Tomlite;

            namespace Diag
            {
                [TomlSerializable]
                public class C
                {
                    public C(int value) { }
                    public int X { get; set; }
                }
            }
            """);

        var diagnostic = Assert.Single(result.Diagnostics, d => d.Id == "TOML0002");
        Assert.Contains("no accessible parameterless constructor", diagnostic.GetMessage());
    }

    [Fact]
    public void StaticClassIsSkippedWithToml0002()
    {
        var result = GeneratorTestHarness.Run("""
            using Tomlite;

            namespace Diag
            {
                [TomlSerializable]
                public static class S
                {
                    public static int X { get; set; }
                }
            }
            """);

        // Exactly one diagnostic in the whole run: the member scan never happens
        // for a skipped shape, so no TOML0001 can accompany this.
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("TOML0002", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("'Diag.S'", diagnostic.GetMessage());
        Assert.Contains("static classes cannot be constructed for Read", diagnostic.GetMessage());

        // No companion tree for the skipped type; the marker attribute is still injected.
        var generatedHints = GeneratorTestHarness.GeneratedHintNames(result);
        Assert.DoesNotContain(GeneratorTestHarness.CompanionHint("Diag.S"), generatedHints);
        Assert.Contains("TomlSerializableAttribute.g.cs", generatedHints);
    }

    [Fact]
    public void NestedTypeIsSkippedWithToml0002()
    {
        var result = GeneratorTestHarness.Run("""
            using Tomlite;

            namespace Diag
            {
                public class Outer
                {
                    [TomlSerializable]
                    public class Inner
                    {
                        public int X { get; set; }
                    }
                }
            }
            """);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("TOML0002", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        // The message names the type by metadata name (namespace + type name,
        // without the containing type), matching what a companion hint would use.
        Assert.Contains("'Diag.Inner'", diagnostic.GetMessage());
        Assert.Contains("nested types are not supported", diagnostic.GetMessage());

        var generatedHints = GeneratorTestHarness.GeneratedHintNames(result);
        Assert.DoesNotContain(GeneratorTestHarness.CompanionHint("Diag.Inner"), generatedHints);
        Assert.Contains("TomlSerializableAttribute.g.cs", generatedHints);
    }

    [Fact]
    public void AbstractAndUnmappedRequiredTypesAreSkippedWhileMappedRequiredSucceeds()
    {
        var result = GeneratorTestHarness.Run("""
            using Tomlite;
            [TomlSerializable] public abstract class AbstractConfig { public int X { get; set; } }
            [TomlSerializable] public class MappedRequiredProperty { public required int X { get; init; } }
            [TomlSerializable] public class IgnoredRequiredProperty { [TomlIgnore] public required int X { get; set; } }
            [TomlSerializable] public class UnsupportedRequiredProperty { public required System.Guid Id { get; set; } }
            public class BaseConfig { public required int Field; }
            [TomlSerializable] public class InheritedRequiredField : BaseConfig { }
            """);

        var diagnostics = result.Diagnostics.Where(d => d.Id == "TOML0002").ToArray();
        Assert.Equal(4, diagnostics.Length);
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("abstract classes"));
        Assert.Equal(3, diagnostics.Count(d => d.GetMessage().Contains("required members")));
        Assert.DoesNotContain(result.Diagnostics, d => d.GetMessage().Contains("MappedRequiredProperty"));

        var generated = GeneratorTestHarness.GeneratedTree(result, "MappedRequiredProperty.Tomlite.g.cs").GetText().ToString();
        Assert.Contains("X = __init0", generated);
    }

    [Fact]
    public void RecordClassAndRecordStructDoNotEmitEqualityContractWarning()
    {
        var result = GeneratorTestHarness.Run("""
            using Tomlite;
            [TomlSerializable]
            public record class RecordConfig
            {
                public required string Name { get; init; }
                public int Port { get; set; }
            }

            [TomlSerializable]
            public readonly record struct RecordPoint(int X, int Y);
            """);

        Assert.Empty(result.Diagnostics);
        var hints = GeneratorTestHarness.GeneratedHintNames(result).ToArray();
        Assert.Contains(GeneratorTestHarness.CompanionHint("RecordConfig"), hints);
        Assert.Contains(GeneratorTestHarness.CompanionHint("RecordPoint"), hints);
    }

    [Fact]
    public void CSharp14FieldKeywordPropertyGeneratesCleanly()
    {
        var result = GeneratorTestHarness.Run("""
            using Tomlite;
            [TomlSerializable]
            public sealed class CSharp14Config
            {
                public string Trimmed { get; set => field = value.Trim(); } = "";
                public int Clamped { get; set => field = value < 0 ? 0 : value; }
            }
            """);

        Assert.Empty(result.Diagnostics);
        Assert.Contains(GeneratorTestHarness.CompanionHint("CSharp14Config"), GeneratorTestHarness.GeneratedHintNames(result));
    }

    [Fact]
    public void SetsRequiredMembersConstructorCanBeGenerated()
    {
        var result = GeneratorTestHarness.Run("""
            using Tomlite;
            using System.Diagnostics.CodeAnalysis;
            [TomlSerializable] public class Config
            {
                public required int X { get; set; }
                [SetsRequiredMembers] public Config() { X = 1; }
            }
            """);

        Assert.Empty(result.Diagnostics);
        Assert.Contains(GeneratorTestHarness.CompanionHint("Config"), GeneratorTestHarness.GeneratedHintNames(result));
    }

    [Fact]
    public void DistinctQualifiedNamesHaveDistinctHints()
    {
        var result = GeneratorTestHarness.Run("""
            using Tomlite;
            namespace X { [TomlSerializable] public class A_B { } [TomlSerializable] public class A { } [TomlSerializable] public class a { } }
            namespace X_A { [TomlSerializable] public class B { } }
            """);

        Assert.Empty(result.Diagnostics);
        var hints = GeneratorTestHarness.GeneratedHintNames(result).ToArray();
        Assert.Contains(GeneratorTestHarness.CompanionHint("X.A_B"), hints);
        Assert.Contains(GeneratorTestHarness.CompanionHint("X_A.B"), hints);
        Assert.Contains(GeneratorTestHarness.CompanionHint("X.A"), hints);
        Assert.Contains(GeneratorTestHarness.CompanionHint("X.a"), hints);
    }

    [Fact]
    public void FileLocalTypeIsSkippedWithToml0002()
    {
        var result = GeneratorTestHarness.Run("""
            using Tomlite;

            namespace Diag
            {
                [TomlSerializable]
                file class LocalOnly
                {
                    public int X { get; set; }
                }
            }
            """);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("TOML0002", diagnostic.Id);
        Assert.Contains("file-local types are not supported", diagnostic.GetMessage());

        var generatedHints = GeneratorTestHarness.GeneratedHintNames(result);
        Assert.DoesNotContain(GeneratorTestHarness.CompanionHint("Diag.LocalOnly"), generatedHints);
    }
}
