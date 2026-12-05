using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Tomlite.Generator.Tests;

/// <summary>
/// Runs <see cref="TomlSerializableGenerator"/> in-process over ad-hoc compilations.
/// The input compilation references the real Tomlite core assembly (like a consumer
/// project), and the injected marker attribute comes from the generator's
/// post-initialization output, exactly as in a real build.
/// </summary>
internal static class GeneratorTestHarness
{
    private static readonly MetadataReference[] s_references = BuildReferences();

    private static MetadataReference[] BuildReferences()
    {
        var references = new List<MetadataReference>();
        var tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        if (!string.IsNullOrEmpty(tpa))
        {
            foreach (var path in tpa.Split(Path.PathSeparator))
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    references.Add(MetadataReference.CreateFromFile(path));
                }
            }
        }
        else
        {
            references.Add(MetadataReference.CreateFromFile(typeof(object).Assembly.Location));
            references.Add(MetadataReference.CreateFromFile(Assembly.Load("System.Runtime").Location));
        }

        references.Add(MetadataReference.CreateFromFile(typeof(TomlDocument).Assembly.Location));
        return references.ToArray();
    }

    public static GeneratorDriverRunResult Run(params string[] sources)
        => RunCore(verifyInputCompilation: true, sources);

    public static GeneratorDriverRunResult RunAllowingInputDiagnostics(params string[] sources)
        => RunCore(verifyInputCompilation: false, sources);

    private static GeneratorDriverRunResult RunCore(bool verifyInputCompilation, params string[] sources)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);

        var compilation = CSharpCompilation.Create(
            "Tomlite.Generator.Harness",
            sources.Select(source => CSharpSyntaxTree.ParseText(source, parseOptions)),
            s_references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        // The parse options above apply to the input trees; the driver's own
        // added sources (the injected marker attribute) are plain C# and parse
        // fine under the driver's defaults.
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TomlSerializableGenerator());

        // RunGeneratorsAndUpdateCompilation verifies that generated sources
        // compile cleanly inside the consumer compilation (catching CS0050/CS0051,
        // unescaped keyword identifiers, missing symbols, etc.).
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out _);
        var runResult = driver.GetRunResult();

        var errors = outputCompilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        if (!verifyInputCompilation)
        {
            Assert.Single(errors, d => d.Id == "CS0579");
            errors = errors.Where(d => d.Id != "CS0579").ToArray();
        }
        Assert.True(
            errors.Length == 0,
            "Post-generation compilation produced errors:\n" + string.Join("\n", errors.Select(e => e.ToString())));

        return runResult;
    }

    /// <summary>
    /// Finds a generated tree by hint name. The hint names are the contract between
    /// generator and tests: "TomlSerializableAttribute.g.cs" for the injected marker,
    /// a hex-encoded type name for each companion.
    /// </summary>
    public static string CompanionHint(string typeName)
        => string.Concat(typeName.Select(c => ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture))) + ".Tomlite.g.cs";

    public static SyntaxTree GeneratedTree(GeneratorDriverRunResult result, string hintName)
    {
        if (hintName.EndsWith(".Tomlite.g.cs", StringComparison.Ordinal))
            hintName = CompanionHint(hintName[..^".Tomlite.g.cs".Length]);
        var tree = result.Results
            .SelectMany(run => run.GeneratedSources)
            .SingleOrDefault(source => source.HintName == hintName)
            .SyntaxTree;

        Assert.NotNull(tree);
        return tree!;
    }

    /// <summary>The hint names of every generated source in the run.</summary>
    public static IEnumerable<string> GeneratedHintNames(GeneratorDriverRunResult result)
        => result.Results.SelectMany(run => run.GeneratedSources.Select(source => source.HintName));

    /// <summary>
    /// The generator emits LF-only text; the expected constants live in test source
    /// whose line endings depend on checkout configuration, so the constant is
    /// normalized before the byte-exact comparison.
    /// </summary>
    public static string NormalizeLineEndings(string text) => text.Replace("\r\n", "\n");
}
