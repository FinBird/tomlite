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
> **Competitors**: **C#** (`CsToml 1.8.6`, `Tomlyn 2.11.1` / `2.10.1` on AOT & 16–128 MB runs, `Samboy063.Tomlet 6.2.0`, `Tommy 3.1.2`, `Nett 0.15.0`), **Rust** (`toml 1.2.3+spec-1.1.0`, `toml_edit 0.25.21+spec-1.1.0`), **Go** (`go-toml/v2 v2.4.3`), **Python** (`3.15.2 tomllib`), **MoonBit** (`mbtoml 0.1.1`). .NET microbenchmarks use BenchmarkDotNet `0.15.8` `ShortRun`; large-file runs use 1 warmup + 3 measured iterations (median reported).

### NativeAOT Footprint (`win-x64`, `PublishAot=true`, full trimming)

![NativeAOT Binary Size Comparison](docs/assets/aot-size.svg)

| Library (C# / .NET 10) | Published `.exe` | Delta vs. `EmptyApp` | Managed `.dll` |
|---|---:|---:|---:|
| `EmptyApp` (baseline) | 1.08 MB | — | — |
| **Tomlite** | **1.51 MB** | **+439 KB** | 190.5 KB |
| `Tomlyn 2.10.1` | 2.05 MB | +985 KB | 315.5 KB |
| `CsToml 1.8.6` | 3.12 MB | +2.03 MB | 251.5 KB |
| `Tomlet 6.2.0` | 3.81 MB | +2.73 MB | 102.0 KB |

`Tomlite`, `Tomlyn`, and `CsToml` publish cleanly with **0** NativeAOT trim warnings, whereas `Tomlet 6.2.0` emits `IL3053`.

### Large-File Parse & Write (`16 MB` / `64 MB` / `128 MB`, C# / .NET 10)

![Large-File Parse and Write Benchmarks](docs/assets/large-file-bench.svg)

| Workload | **Tomlite** | `CsToml 1.8.6` | `Tomlyn 2.10.1` | `Tomlet 6.2.0` |
|---|---:|---:|---:|---:|
| **16 MB Tables Parse** (median / peak commit) | **168.0 ms** / **232 MB** | 459.8 ms / 287 MB | 645.7 ms / 231 MB | 5,371 ms / 322 MB |
| **64 MB Array Parse** (median / peak commit) | 918.1 ms / **684 MB** | **913.3 ms** / 1,267 MB | 7,868 ms / 1,543 MB | >60s timeout / 2,513 MB |
| **128 MB String Parse** (median / peak commit) | **44.3 ms** / **276 MB** | 73.3 ms / 665 MB | 186.2 ms / 669 MB | 757.5 ms / 943 MB |
| **16 MB Tables Write** (`Preserve` / total) | **8.9 ms** (**4.2 ms** ser) | 91.2 ms (84.2 ms ser) | 56.9 ms (53.1 ms ser) | 5,062 ms (5,056 ms ser) |
| **16 MB Tables `SaveAtomic`** (disk flush, 0 MB alloc) | **18.2 ms** | — | — | — |
| **16 MB Tables `Canonical`** (full re-emit + write) | **42.4 ms** | — | — | — |

### .NET Microbenchmarks (`Medium ~5 KB`, C# `.NET 10.0.15`, BenchmarkDotNet `0.15.8`)

| Operation | **Tomlite** | `CsToml 1.8.6` | `Tomlyn 2.11.1` | `Tommy 3.1.2` | `Nett 0.15.0` | `Tomlet 6.2.0` |
|---|---:|---:|---:|---:|---:|---:|
| **Parse (`string`, Medium)** | **16.5 μs** (59.6 KB) | — | 69.4 μs (32.0 KB) | 38.2 μs (119.3 KB) | 193.1 μs (758.4 KB) | 481.6 μs (370.4 KB) |
| **Parse (UTF-8 `byte[]`, Medium)** | 16.3 μs (59.6 KB) | **12.5 μs** (31.2 KB) | — | — | — | — |
| **Render / Serialize (Medium)** | **0.31 μs** (`Preserve` UTF-8) | 8.11 μs | 7.14 μs | — | — | 705.4 μs |

Using `doc.Edit(tx => ...)` to batch 20 writes into a single commit runs in **9.24 μs** (30.1 KB) versus **88.50 μs** (363.0 KB) for 20 individual commits (~9.6x faster).

<!-- BENCHMARK_CROSSLANG_START -->

### Cross-Language TOML Benchmarks (Parse, Lossless Render, & Edit+Write)

Measured via [run_crosslang_bench.py](benchmarks/run_crosslang_bench.py) across deterministic corpora in randomized interleaved child processes (semantic equivalence against Python `tomllib` verified before timing).

- **Methodology boundary**: `Tomlite (Full AST)` materializes a complete `Dictionary<string, object>`/`List<object>` tree decoding every key and scalar; `Tomlite (Index Parse)` parses UTF-8 and builds node indexes with lazy scalar decoding; `Tomlite (Preserve Output)` emits preserved UTF-8 source spans (`Preserve`) rather than rebuilding/re-rendering a full CST like Rust `toml_edit` or MoonBit `mbtoml`.

#### Linux (x64) — `AMD EPYC 7763 64-Core Processor`

> Runtime / Toolchains: `.NET 10.0.404` · Commit `848f2f6` · `3` interleaved repeats/case · Metrics are median **MB/s** (higher is better).

**1. Full AST Parse & Index vs. Materialization (MB/s)**

| Implementation | Language | Version | `small_config` | `medium_lock` | `large_lock` | `escaped_strings` |
|---|---|---|---:|---:|---:|---:|
| **Tomlite (Full AST)** | C# (.NET 10.0.404) | `848f2f6` | 69.5 | 118.2 | 113.3 | 118.2 |
| Tomlite (Full AST, ParseOwned) | C# (.NET 10.0.404) | `848f2f6 (internal)` | 67.5 | 119.2 | 114.9 | 122.5 |
| Tomlite (Index Parse) | C# (.NET 10.0.404) | `848f2f6 (lazy scalars)` | 102.3 | 209.9 | 196.3 | 197.3 |
| Rust `toml` | Rust (1.100.1) | `1.2.3` | 52.5 | 96.1 | 100.7 | 77.1 |
| Go `go-toml/v2` | Go (1.26.11) | `v2.4.3` | 83.2 | 176.1 | 157.6 | 16.7 |
| Python `tomllib` | Python 3.14.4 | `stdlib` | 6.7 | 8.5 | 8.3 | 8.2 |

**2. Unmodified Lossless Parse + Output (`Preserve` Source-Span vs. Full CST Re-Render, MB/s)**

| Implementation | Language | Version | `small_config` | `medium_lock` | `large_lock` | `escaped_strings` |
|---|---|---|---:|---:|---:|---:|
| **Tomlite (Preserve Output)** | C# (.NET 10.0.404) | `848f2f6 (source-span)` | 111.6 | 222.6 | 162.1 | 178.0 |
| Rust `toml_edit` (CST) | Rust (1.100.1) | `0.25.21` | 30.6 | 55.3 | 40.8 | 74.0 |
| Python `tomlkit` | Python 3.14.4 | `0.15.3` | 0.7 | 1.2 | 1.1 | 1.3 |

**3. In-Place Edit + Write (`edit_config.toml` ~8.9 KB, 3 Key Updates + Output)**

| Implementation | Language | Version / Semantics | Throughput (MB/s) | Median Latency |
|---|---|---|---:|---:|
| **Tomlite (`TomlEdit` + `Preserve`)** | C# (.NET 10.0.404) | `848f2f6 (lossless)` | 76.7 | 116.5 μs |
| Rust `toml_edit` (In-Place) | Rust (1.100.1) | `0.25.21 (lossless)` | 37.0 | 241.1 μs |
| Go `go-toml/v2` (Marshal) | Go (1.26.11) | `v2.4.3 (lossy)` | 42.1 | 212.2 μs |
| Python `tomlkit` (In-Place) | Python 3.14.4 | `0.15.3 (lossless)` | 0.6 | 14320.1 μs |

#### Windows (x64) — `AMD EPYC 9V45 96-Core Processor`

> Runtime / Toolchains: `.NET 10.0.404` · Commit `848f2f6` · `3` interleaved repeats/case · Metrics are median **MB/s** (higher is better).

**1. Full AST Parse & Index vs. Materialization (MB/s)**

| Implementation | Language | Version | `small_config` | `medium_lock` | `large_lock` | `escaped_strings` |
|---|---|---|---:|---:|---:|---:|
| **Tomlite (Full AST)** | C# (.NET 10.0.404) | `848f2f6` | 114.3 | 212.6 | 173.7 | 197.5 |
| Tomlite (Full AST, ParseOwned) | C# (.NET 10.0.404) | `848f2f6 (internal)` | 139.5 | 213.3 | 164.2 | 209.0 |
| Tomlite (Index Parse) | C# (.NET 10.0.404) | `848f2f6 (lazy scalars)` | 233.3 | 422.2 | 400.9 | 352.4 |
| Rust `toml` | Rust (1.100.1) | `1.2.3` | 81.2 | 76.4 | 65.3 | 110.4 |
| Go `go-toml/v2` | Go (1.26.11) | `v2.4.3` | 118.6 | 266.5 | 266.9 | 31.4 |
| Python `tomllib` | Python 3.12.10 | `stdlib` | 9.4 | 11.4 | 11.1 | 12.0 |

**2. Unmodified Lossless Parse + Output (`Preserve` Source-Span vs. Full CST Re-Render, MB/s)**

| Implementation | Language | Version | `small_config` | `medium_lock` | `large_lock` | `escaped_strings` |
|---|---|---|---:|---:|---:|---:|
| **Tomlite (Preserve Output)** | C# (.NET 10.0.404) | `848f2f6 (source-span)` | 239.3 | 443.6 | 359.3 | 358.8 |
| Rust `toml_edit` (CST) | Rust (1.100.1) | `0.25.21` | 38.9 | 38.9 | 31.4 | 91.5 |
| Python `tomlkit` | Python 3.12.10 | `0.15.3` | 1.0 | 1.4 | 1.0 | 1.9 |

**3. In-Place Edit + Write (`edit_config.toml` ~8.9 KB, 3 Key Updates + Output)**

| Implementation | Language | Version / Semantics | Throughput (MB/s) | Median Latency |
|---|---|---|---:|---:|
| **Tomlite (`TomlEdit` + `Preserve`)** | C# (.NET 10.0.404) | `848f2f6 (lossless)` | 137.6 | 64.9 μs |
| Rust `toml_edit` (In-Place) | Rust (1.100.1) | `0.25.21 (lossless)` | 47.2 | 189.2 μs |
| Go `go-toml/v2` (Marshal) | Go (1.26.11) | `v2.4.3 (lossy)` | 67.6 | 132.0 μs |
| Python `tomlkit` (In-Place) | Python 3.12.10 | `0.15.3 (lossless)` | 0.9 | 10227.9 μs |

#### macOS (arm64) — `Apple M1 (Virtual)`

> Runtime / Toolchains: `.NET 10.0.404` · Commit `848f2f6` · `3` interleaved repeats/case · Metrics are median **MB/s** (higher is better).

**1. Full AST Parse & Index vs. Materialization (MB/s)**

| Implementation | Language | Version | `small_config` | `medium_lock` | `large_lock` | `escaped_strings` |
|---|---|---|---:|---:|---:|---:|
| **Tomlite (Full AST)** | C# (.NET 10.0.404) | `848f2f6` | 15.7 | 26.7 | 28.9 | 40.4 |
| Tomlite (Full AST, ParseOwned) | C# (.NET 10.0.404) | `848f2f6 (internal)` | 14.5 | 47.1 | 29.5 | 34.7 |
| Tomlite (Index Parse) | C# (.NET 10.0.404) | `848f2f6 (lazy scalars)` | 19.5 | 48.5 | 65.5 | 44.1 |
| Rust `toml` | Rust (1.100.1) | `1.2.3` | 70.9 | 128.3 | 128.3 | 77.6 |
| Python `tomllib` | Python 3.15.2 | `stdlib` | 8.0 | 9.4 | 9.8 | 8.8 |

**2. Unmodified Lossless Parse + Output (`Preserve` Source-Span vs. Full CST Re-Render, MB/s)**

| Implementation | Language | Version | `small_config` | `medium_lock` | `large_lock` | `escaped_strings` |
|---|---|---|---:|---:|---:|---:|
| **Tomlite (Preserve Output)** | C# (.NET 10.0.404) | `848f2f6 (source-span)` | 22.9 | 60.5 | 57.3 | 48.6 |
| Rust `toml_edit` (CST) | Rust (1.100.1) | `0.25.21` | 46.1 | 67.2 | 56.4 | 82.6 |
| Python `tomlkit` | Python 3.15.2 | `0.15.3` | 0.8 | 1.6 | 1.5 | 1.4 |

**3. In-Place Edit + Write (`edit_config.toml` ~8.9 KB, 3 Key Updates + Output)**

| Implementation | Language | Version / Semantics | Throughput (MB/s) | Median Latency |
|---|---|---|---:|---:|
| **Tomlite (`TomlEdit` + `Preserve`)** | C# (.NET 10.0.404) | `848f2f6 (lossless)` | 15.1 | 592.7 μs |
| Rust `toml_edit` (In-Place) | Rust (1.100.1) | `0.25.21 (lossless)` | 52.2 | 170.9 μs |
| Python `tomlkit` (In-Place) | Python 3.15.2 | `0.15.3 (lossless)` | 0.7 | 13570.3 μs |

<!-- BENCHMARK_CROSSLANG_END -->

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
  - **Lossless editing & ultra-fast writes**: `Preserve` output emits in **0.31 μs** (5 KB) and **8.9 ms** total write time (16 MB), while keeping comments, whitespace, and line endings intact. On cross-language `edit-write`, `Tomlite (TomlEdit + Preserve)` hits **137.1 MB/s** (`65.1 μs`) — **3.3x faster** than lossless Rust `toml_edit 0.25.21` (**42.0 MB/s**) and **1.7x faster** than lossy Go `go-toml/v2 v2.4.3` (**79.2 MB/s**).
  - **Cross-language parse competitiveness & escaped strings**: `Tomlite (Full AST)` runs **1.5–2.1x faster** than Rust `toml 1.2.3` (`144.6–212.3` vs `72.1–119.7 MB/s`), **2.8–5.6x faster** than MoonBit `mbtoml 0.1.1` Native (`30.4–50.8 MB/s`), and **5.2x faster** than Go `go-toml/v2` on `escaped_strings` (`212.3` vs `40.5 MB/s`). `Tomlite (Index Parse)` reaches **466.6–476.1 MB/s** on lockfiles.
  - **Large-file speed & memory efficiency**: fastest among .NET libraries on multi-table (`168 ms`) and long-string (`44.3 ms`) inputs, and uses nearly half the peak OS commit memory of `CsToml` on huge arrays (`684 MB` vs `1,267 MB`) and strings (`276 MB` vs `665 MB`).
- **Trade-offs**:
  - **Go `go-toml/v2 v2.4.3` full-AST unmarshaling**: on plain-ASCII lockfiles and small configs (`small_config`, `medium_lock`, `large_lock`), `go-toml/v2 v2.4.3` (`163.5 / 344.1 / 366.0 MB/s`) is faster than eager `Dictionary`/`List` materialization (`Tomlite (Full AST)` at `150.2 / 144.6 / 162.9 MB/s`), though `go-toml/v2` slows sharply on escape-heavy strings (`40.5 MB/s`) and drops comments on `Marshal`.
  - **Small/medium pure UTF-8 parsing in .NET**: on `1–35 KB` parse-only workloads without editing, `CsToml` (`12.5 μs`) is ~1.3x faster with lower allocations than `Tomlite` (`16.3 μs`) because `Tomlite` builds byte-span indexes and retains the source buffer to enable lossless editing.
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
