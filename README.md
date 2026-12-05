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

## Benchmarks & Strengths

> **Test Environment**: Intel Core i5-14600KF (14 cores / 20 threads), 32 GB RAM, Windows 10 (22H2), .NET SDK 10.0.404 / .NET 10.0.15 (X64 RyuJIT AVX2, Workstation GC).
> **Competitors**: `CsToml 1.8.6`, `Tomlyn 2.10.1`, `Samboy063.Tomlet 6.2.0`, `Tommy 3.1.2`, `Nett 0.15.0`. Microbenchmarks use BenchmarkDotNet `ShortRun`; large-file runs use 1 warmup + 3 measured iterations (median reported).

### NativeAOT Footprint (`win-x64`, `PublishAot=true`, full trimming)

![NativeAOT Binary Size Comparison](docs/assets/aot-size.svg)

| Library | Published `.exe` | Delta vs. `EmptyApp` | Managed `.dll` |
|---|---:|---:|---:|
| `EmptyApp` (baseline) | 1.08 MB | — | — |
| **Tomlite** | **1.51 MB** | **+439 KB** | 190.5 KB |
| `Tomlyn 2.10.1` | 2.05 MB | +985 KB | 315.5 KB |
| `CsToml 1.8.6` | 3.12 MB | +2.03 MB | 251.5 KB |
| `Tomlet 6.2.0` | 3.81 MB | +2.73 MB | 102.0 KB |

`Tomlite`, `Tomlyn`, and `CsToml` publish cleanly with **0** NativeAOT trim warnings, whereas `Tomlet 6.2.0` emits `IL3053`.

### Large-File Parse & Write (`16 MB` / `64 MB` / `128 MB`)

![Large-File Parse and Write Benchmarks](docs/assets/large-file-bench.svg)

| Workload | **Tomlite** | `CsToml 1.8.6` | `Tomlyn 2.10.1` | `Tomlet 6.2.0` |
|---|---:|---:|---:|---:|
| **16 MB Tables Parse** (median / peak commit) | **168.0 ms** / **232 MB** | 459.8 ms / 287 MB | 645.7 ms / 231 MB | 5,371 ms / 322 MB |
| **64 MB Array Parse** (median / peak commit) | 918.1 ms / **684 MB** | **913.3 ms** / 1,267 MB | 7,868 ms / 1,543 MB | >60s timeout / 2,513 MB |
| **128 MB String Parse** (median / peak commit) | **44.3 ms** / **276 MB** | 73.3 ms / 665 MB | 186.2 ms / 669 MB | 757.5 ms / 943 MB |
| **16 MB Tables Write** (`Preserve` / total) | **8.9 ms** (**4.2 ms** ser) | 91.2 ms (84.2 ms ser) | 56.9 ms (53.1 ms ser) | 5,062 ms (5,056 ms ser) |
| **16 MB Tables `SaveAtomic`** (disk flush, 0 MB alloc) | **18.2 ms** | — | — | — |
| **16 MB Tables `Canonical`** (full re-emit + write) | **42.4 ms** | — | — | — |

### Microbenchmarks (`Medium ~5 KB`, BenchmarkDotNet `ShortRun`)

| Operation | **Tomlite** | `CsToml` | `Tomlyn` | `Tommy` | `Nett` | `Tomlet` |
|---|---:|---:|---:|---:|---:|---:|
| **Parse (`string`, Medium)** | **18.1 μs** (59.6 KB) | — | 61.9 μs (32.0 KB) | 37.3 μs (119.3 KB) | 189.7 μs (758.4 KB) | 484.2 μs (370.4 KB) |
| **Parse (UTF-8 `byte[]`, Medium)** | 17.8 μs (59.6 KB) | **12.6 μs** (31.2 KB) | — | — | — | — |
| **Render / Serialize (Medium)** | **0.32 μs** (`Preserve` UTF-8) | 8.27 μs | 7.30 μs | — | — | 719.5 μs |

Using `doc.Edit(tx => ...)` to batch 20 writes into a single commit runs in **9.24 μs** (30.1 KB) versus **88.50 μs** (363.0 KB) for 20 individual commits (~9.6x faster).

### Typed Binding & Source Generator (Extreme 60+ Field Config)

![Extreme Binding vs Hand-Written vs Generator](docs/assets/generator-bench.svg)

| Metric (9 Nested Types, 60+ Fields) | Hand-Written (`TomlNode`) | Built-in `TomlCodec` / `Codable` | Source-Generated |
|---|---:|---:|---:|
| **Manual Binding Boilerplate** | 282 lines | Explicit codec / `ITomlCodable` | **0 lines** (`1,039` lines `.g.cs`) |
| **NativeAOT Binary (`win-x64`)** | 2.00 MB | Zero reflection | **2.02 MB** (**+21.5 KB**) |
| **`Parse+Bind` Medium (~15 KB)** | 355.7 μs / 352.9 KB | **93.0 μs / 187.8 KB** (**3.8x**) | 355.4 μs / 346.6 KB |
| **`Parse+Bind` Large (~130 KB)** | 3.86 ms / 2.92 MB | **0.99 ms / 1.63 MB** (**3.9x**) | 4.03 ms / 2.92 MB |
| **`Write+Preserve` Medium (~15 KB)** | 3.08 ms / 8.87 MB | **0.15 ms / 585 KB** (**20.2x**) | 3.17 ms / 8.87 MB |
| **`Write+Preserve` Large (~130 KB)** | 163.5 ms / 437.8 MB | **7.53 ms / 4.71 MB** (**21.7x / 93x less alloc**) | 165.5 ms / 437.8 MB |

See [Source Generator Guide](docs/GENERATOR.md) for the full Small/Medium/Large breakdown (`Parse+Bind`, `Bind-only`, and `Write+Preserve`).

### Codebase Size (C# `.cs` Only)

Measured with `CodeLineCounter` (`--count-loc`, counting `.cs` code lines excluding blank lines and comments; `bin`/`obj`/`artifacts` excluded) across the libraries participating in the full NativeAOT and large-file benchmark suite (competitor repositories inspected at upstream `HEAD` via temporary clone):

| Library (Version / Commit) | Core Library (LOC) | Tests (LOC) | Peripheral / Tooling (LOC) | Total (LOC) |
|---|---:|---:|---:|---:|
| **Tomlite** (`v0.1.0`) | **11,894** | 14,736 | 3,982 | 30,612 |
| `CsToml` (`1.8.6` / `7c82bcc`) | 18,074 | 16,156 | 7,206 | 41,436 |
| `Tomlyn` (`2.10.1` / `a7bb7a0`) | 18,741 | 8,771 | 5,748 | 33,260 |
| `Tomlet` (`6.2.0` / `723cdfd`) | 3,141 | 2,898 | 117 | 6,156 |

> **Notes**: `Tomlite v0.1.0` tags the single-root `Initial commit`. Peripheral/tooling covers `Tomlite.Generator` (`1,535` LOC), `examples` (`133` LOC), and `benchmarks` (`2,314` LOC); `Tomlite` tests include `Tomlite.Tests`, `Tomlite.Generator.Tests`, `Tomlite.Fuzz`, and `toml-test` adapters. Re-run locally with `dotnet run -c Release --project benchmarks/Tomlite.Benchmarks -- --count-loc`.

### Summary: Strengths & Trade-Offs

- **Strengths**:
  - **Minimal NativeAOT footprint**: adds only **+439 KB** over an empty NativeAOT app with zero trim warnings (2.2x smaller delta than `Tomlyn`, 4.7x smaller than `CsToml`).
  - **Lossless editing & ultra-fast writes**: `Preserve` output emits in **0.32 μs** (5 KB) and **8.9 ms** total write time (16 MB), while keeping comments, whitespace, and line endings intact.
  - **Large-file speed & memory efficiency**: fastest on multi-table (`168 ms`) and long-string (`44.3 ms`) inputs, and uses nearly half the peak OS commit memory of `CsToml` on huge arrays (`684 MB` vs `1,267 MB`) and strings (`276 MB` vs `665 MB`).
- **Trade-offs**:
  - **Small/medium pure UTF-8 parsing**: on `1–35 KB` parse-only workloads without editing, `CsToml` is ~1.3–1.8x faster with lower allocations because `Tomlite` builds byte-span indexes and retains the source buffer to enable lossless editing.
  - **Pre-parsed field lookup vs. POCO serialization**: direct object/table field reads in `Tomlyn`/`CsToml` (`69–204 ns` for 5 nested fields) are faster than `Tomlite` path-cursor queries (`264 ns` flat / `607 ns` cursor), and `Tomlite` intentionally prioritizes configuration editing over reflection-based serialization.

## Documentation

[Examples](examples/README.md) · [Test Projects](tests/README.md) · [Benchmarks](benchmarks/README.md) · [Documentation Index](docs/README.md)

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
