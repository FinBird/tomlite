# Development Guide

## Toolchain

- **.NET SDK**: The single source of truth for SDK version and roll-forward policy is [global.json](../global.json). Run `dotnet --version` from the repository root to verify which SDK is active.
- **Standard Development**: `dotnet build` and `dotnet test` only require the .NET SDK and NuGet restore access for test/analyzer packages (the core `Tomlite` runtime library has zero third-party dependencies).
- **NativeAOT Publishing**: Publishing `examples/Tomlite.AotSmoke` with `PublishAot=true` requires your platform's C++ native toolchain (e.g., Visual Studio / Build Tools "Desktop development with C++" workload + Windows SDK on Windows, or `clang` and `zlib1g-dev` on Linux).

[Directory.Build.props](../Directory.Build.props) enables `LangVersion=latest`, `Nullable=enable`, `ImplicitUsings=enable`, `AnalysisLevel=latest-default`, `EnableNETAnalyzers=true`, and `EnforceCodeStyleInBuild=true`. [.editorconfig](../.editorconfig) and [.gitattributes](../.gitattributes) enforce code style, curated `CA*` analyzer checks (`CA1305` on `src/`, `CA1825`–`CA1866`, `CA2208`), and LF line endings.

## Default Workflow

Run from the repository root:

```sh
dotnet build
dotnet test
dotnet run --project examples/Tomlite.QuickStart
```

[tomlite.slnx](../tomlite.slnx) includes the core library, source generator, unit test suites, fuzz harness, official `toml-test` adapters, and examples (`QuickStart`, `Editing`, `FileEditing`, `AotSmoke`). Routine `dotnet test` runs `Tomlite.Tests` and `Tomlite.Generator.Tests`; it does not trigger NativeAOT publishing, `toml-test`, or SharpFuzz.

Run targeted tests with `--filter`:

```sh
dotnet test tests/Tomlite.Tests --filter FullyQualifiedName~InlineTableEditTests
dotnet test tests/Tomlite.Generator.Tests
```

Before modifying core code, review [Architecture](ARCHITECTURE.md) for ownership boundaries and [API Reference](API.md) for public contracts. Editing regressions should verify both read-back values and byte-exact preservation of untouched regions.

## Formatting & Analyzers

`dotnet format` loads the Roslyn source generator built for the matching configuration. Always build first and ensure `Configuration` matches:

For Debug:

```sh
dotnet build
dotnet format --no-restore --verify-no-changes --severity warn
# Apply fixes:
dotnet format --no-restore --severity warn
```

For Release (matches CI):

```sh
dotnet build -c Release -warnaserror
Configuration=Release dotnet format --no-restore --verify-no-changes --severity warn
```

On Windows PowerShell:

```powershell
$env:Configuration = 'Release'
try {
    dotnet build -c Release -warnaserror
    dotnet format --no-restore --verify-no-changes --severity warn
} finally {
    Remove-Item Env:Configuration -ErrorAction SilentlyContinue
}
```

Optional local pre-commit hook (auto-formats staged `.cs` files via [.githooks/pre-commit](../.githooks/pre-commit)):

```sh
git config core.hooksPath .githooks
```

## Packaging & Source Generator

NuGet packaging is currently disabled (`IsPackable=false` in [Tomlite.csproj](../src/Tomlite/Tomlite.csproj)) while the pre-1.0 release focuses on source consumption.

The experimental [Tomlite.Generator](../src/Tomlite.Generator) project also has `IsPackable=false`; to try it from source, add a `<ProjectReference ... OutputItemType="Analyzer" />` and read [Source Generator Boundaries](ARCHITECTURE.md#source-generator-boundaries).

## Benchmarks & Local Props

- [benchmarks/Tomlite.Benchmarks](../benchmarks/Tomlite.Benchmarks) is excluded from `tomlite.slnx` so `BenchmarkDotNet` is not restored during routine builds. See [Benchmarks](../benchmarks/README.md) for commands.
- `src/Tomlite/Tomlite.Local.props` (gitignored via `*.Local.props`) is an optional MSBuild import hook for local-only harnesses; clean clones and CI never depend on it.

## CI

The [Verify workflow](../.github/workflows/verify.yml) runs:

1. `build-and-test` on `ubuntu-latest`, `windows-latest`, and `macos-latest`: Release build (`-warnaserror`), `dotnet format --verify-no-changes`, xUnit tests, benchmark project build (`-warnaserror`), transitive NuGet vulnerability check, examples, and functional fuzz checks.
2. `aot-and-conformance` on `windows-latest`: NativeAOT smoke publish/run, official `toml-test` conformance (`1.1`, `1.0`, and `1.1 --public-cursor`), and a 60-second SharpFuzz smoke run.

The [Auto Format workflow](../.github/workflows/auto-format.yml) also runs `dotnet format` on `main` pushes touching C# files and commits formatting fixes automatically when needed.

The [Release Benchmarks workflow](../.github/workflows/release-benchmarks.yml) runs `benchmarks/run_crosslang_bench.py` across `ubuntu-latest`, `windows-latest`, and `macos-latest` on release publications (or manual dispatch) and refreshes the multi-platform benchmark tables in `README.md`.
