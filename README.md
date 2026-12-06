# Tomlite

A modern, lightweight, dependency-free TOML 1.1 library for .NET (`net10.0`) with NativeAOT support and comment-preserving lossless editing.

Built for configuration management and in-place editing: read and modify TOML files while preserving user comments, whitespace, formatting, and line endings.

## Key Features

- **TOML 1.1 & 1.0 Support**: Full TOML 1.1.0 support by default, with explicit TOML 1.0.0 parsing and output validation via `TomlVersion`.
- **Lossless In-Place Editing**: Applies targeted UTF-8 byte patches while preserving untouched comments, indentation, blank lines, BOM, and LF/CRLF line endings.
- **Unified `TomlNode` Cursor**: Chained indexing, strict/default/try reads, and direct editing of scalars, arrays, inline tables, and arrays of tables (`[[...]]`).
- **Atomic Multi-Key Transactions**: `doc.Edit(tx => ...)` merges sorted byte patches and re-parses the candidate document before committing.
- **Three Write Modes**: `Preserve` (byte-exact retention), `Canonical` (deterministic normalized layout), and `Format` (comment-preserving re-indentation and optional alignment/wrapping).
- **Atomic File Save & Conflict Detection**: SHA-256 baseline tracking with `FailIfChanged` protection; write operations are serialized per document, while concurrent read/write access requires caller coordination.
- **NativeAOT Ready**: Zero reflection, zero dynamic code generation, and zero third-party runtime dependencies (`IsAotCompatible=true`).

## Referencing from Source

NuGet publishing is deferred for now (`IsPackable=false`). Clone [FinBird/tomlite](https://github.com/FinBird/tomlite) and reference the core project directly from your application:

```xml
<ItemGroup>
  <ProjectReference Include="../Tomlite/src/Tomlite/Tomlite.csproj" />
</ItemGroup>
```

Adjust the relative path for your repository layout. The required .NET SDK version is specified in [global.json](global.json).

> [!NOTE]
> Typed, reflection-free object binding (`ITomlCodable<T>`, `ITomlCodecProvider<T>`, `TomlCodec`, `doc.Read<T>()` / `doc.Write<T>()`) is built directly into the core `Tomlite` library with atomic `TomlEdit` commits. The experimental Roslyn source generator in [src/Tomlite.Generator](src/Tomlite.Generator) remains a separate compile-time project (`OutputItemType="Analyzer"`, not bundled into `Tomlite`) for teams wanting attribute-driven `[TomlSerializable]` companion generation; see [Source Generator Guide](docs/GENERATOR.md).

## Quick Start

```csharp
using Tomlite;

using var doc = TomlDocument.Parse("theme = 'dark' # user choice\n");
string theme = doc["theme"];
doc["theme"] = "light";
Console.Write(doc.ToTomlString()); // preserves the trailing "# user choice" comment
```

To edit an existing configuration file on disk:

```csharp
using var doc = TomlDocument.Load("config.toml");
doc["ui"]["theme"] = "light";
doc.Save(); // atomic replace with SHA-256 external change detection
```

When saving a newly created or parsed document for the first time, specify `ConflictPolicy = TomlConflictPolicy.Overwrite` and ensure the target directory already exists. See the [API Reference](docs/API.md) for the complete contract.

## Building & Testing

Run from the repository root:

```sh
dotnet build
dotnet test
```

Verify formatting and analyzer rules in `Release`:

```sh
dotnet build -c Release -warnaserror
Configuration=Release dotnet format --no-restore --verify-no-changes --severity warn
```

For NativeAOT smoke testing, official `toml-test` conformance, and coverage-guided fuzzing with SharpFuzz, see [Testing Guide](docs/TESTING.md) and [GitHub Actions Verify workflow](.github/workflows/verify.yml).

## Benchmarks & Highlights

Full methodology, multi-platform JIT/NativeAOT cross-language tables, large-file runs (`16–128 MB`), microbenchmarks, typed-binding trade-offs, and C# LOC comparisons are maintained in the **[Benchmark & Footprint Report](docs/BENCHMARKS.md)**.

![NativeAOT Binary Size Comparison](docs/assets/aot-size.svg)

![Cross-Language Parse Throughput](docs/assets/crosslang-parse.svg)

<!-- BENCHMARK_HIGHLIGHTS_START -->

> **Cross-Language Snapshot** (`Windows (x64)` · `Intel(R) Core(TM) i5-14600KF` · Commit `d860fb4` · Median **MB/s**, higher is better):

| Implementation | Mode | `small_config` | `large_lock` | `escaped_strings` | `edit_config` (μs) |
|---|---|---:|---:|---:|---:|
| Tomlite (JIT, Index Parse) | Index Parse (lazy scalars) | 255.1 | 436.4 | 459.8 | 28.6 |
| Tomlite (JIT, Full AST) | Full AST materialize | 165.1 | 183.5 | 255.8 | — |
| Tomlite (NativeAOT, Full AST) | NativeAOT Full AST | 129.2 | 170.9 | 224.8 | 74.8 |
| Tomlite (JIT, Preserve Output) | Lossless render (Preserve) | 268.6 | 365.4 | 461.0 | 57.4 |
| Rust `toml` | Full deserialize (`1.2.3`) | 70.2 | 93.2 | 125.2 | 203.6 |
| Go `go-toml/v2` | Map unmarshal (`v2.4.3`) | 170.7 | 366.1 | 40.3 | 111.5 |
| Python `tomllib` | Stdlib parser | 13.0 | 19.6 | 17.7 | — |

<!-- BENCHMARK_HIGHLIGHTS_END -->

Key highlights at a glance:

- **Minimal NativeAOT footprint**: **+439 KB** over an empty `.NET 10` `win-x64` app with **0** trim warnings (`2.2x` smaller delta than `Tomlyn`, `4.7x` smaller than `CsToml`).
- **Fast lossless editing & streaming UTF-8 emit**: `Preserve` output runs in **0.31 μs** (5 KB) and **8.9 ms** total write (16 MB); `doc.Edit(tx => ...)` + `Preserve` and zero-reparse `doc.EditTo(IBufferWriter<byte>, ...)` keep comments and line endings byte-exact.
- **Large files & memory**: **168.0 ms** on 16 MB tables (`2.7x` faster than `CsToml`), **44.3 ms** on 128 MB strings, and nearly half the peak commit memory on 64–128 MB inputs.
- **Full reports & CI runners**: See [Benchmarks & Footprint](docs/BENCHMARKS.md) for Linux (`x64`), Windows (`x64`), macOS (`arm64`), NativeAOT `Tomlite.CorpusProbe` results, and `Tomlite.Generator` (`0`-boilerplate) trade-offs.

## Documentation

[Examples](examples/README.md) · [Test Projects](tests/README.md) · [Benchmarks & Footprint](docs/BENCHMARKS.md) · [Benchmark Runner Guide](benchmarks/README.md) · [Documentation Index](docs/README.md)

- [Benchmarks & Footprint](docs/BENCHMARKS.md) — NativeAOT size, cross-language JIT/AOT results, large-file comparisons, and C# LOC.
- [API Reference](docs/API.md) — Public API surface, save contracts, and usage examples.
- [Architecture](docs/ARCHITECTURE.md) — Layering, data ownership, parse/edit/save pipelines, and boundaries.
- [Development Guide](docs/DEVELOPMENT.md) — Toolchain setup, workflows, formatting, and packaging.
- [Testing Guide](docs/TESTING.md) — Unit tests, functional fuzzing, NativeAOT smoke, official conformance, and SharpFuzz.
- [Source Generator Guide](docs/GENERATOR.md) — Compile-time `[TomlSerializable]` binding, supported types, and hand-written vs. generated benchmarks.
- [TODO](docs/TODO.md) — Remaining open-source and verification tasks with acceptance criteria.
- [Roadmap](docs/ROADMAP.md) — Project milestones, direction, and deliberate design trade-offs.
- [Contributing](CONTRIBUTING.md) · [Security Policy](SECURITY.md)

## License

[Apache-2.0](LICENSE)
