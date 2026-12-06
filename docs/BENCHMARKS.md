# Benchmarks & Footprint

All detailed benchmark methodology, cross-language measurements, NativeAOT binary footprint, large-file comparisons, microbenchmarks, typed-binding trade-offs, and C# codebase line counts live here. For a quick overview, see the [repository README](../README.md).

> **Test Environment (Baseline Reference)**: Intel Core i5-14600KF (14 cores / 20 threads), 32 GB RAM, Windows 10 (22H2), .NET SDK 10.0.404 / .NET 10.0.15 (X64 RyuJIT AVX2, Workstation GC), plus automated GitHub Actions multi-platform runners (`Linux x64`, `Windows x64`, `macOS arm64`).
> **Competitors**: **C#** (`CsToml 1.8.6`, `Tomlyn 2.11.1` / `2.10.1` on AOT & 16–128 MB runs, `Samboy063.Tomlet 6.2.0`, `Tommy 3.1.2`, `Nett 0.15.0`), **Rust** (`toml 1.2.3+spec-1.1.0`, `toml_edit 0.25.21+spec-1.1.0`), **Go** (`go-toml/v2 v2.4.3`), **Python** (`3.15.2` / `3.14.4` / `3.12.10` `tomllib`, `tomlkit 0.15.3`), **MoonBit** (`mbtoml 0.1.1`). .NET microbenchmarks use BenchmarkDotNet `0.15.8` `ShortRun`; large-file runs use 1 warmup + 3 measured iterations (median reported).

---

## NativeAOT Footprint (`win-x64`, `PublishAot=true`, full trimming)

![NativeAOT Binary Size Comparison](assets/aot-size.svg)

| Library (C# / .NET 10) | Published `.exe` | Delta vs. `EmptyApp` | Managed `.dll` |
|---|---:|---:|---:|
| `EmptyApp` (baseline) | 1.08 MB | — | — |
| **Tomlite** | **1.51 MB** | **+439 KB** | 190.5 KB |
| `Tomlyn 2.10.1` | 2.05 MB | +985 KB | 315.5 KB |
| `CsToml 1.8.6` | 3.12 MB | +2.03 MB | 251.5 KB |
| `Tomlet 6.2.0` | 3.81 MB | +2.73 MB | 102.0 KB |

`Tomlite`, `Tomlyn`, and `CsToml` publish cleanly with **0** NativeAOT trim warnings, whereas `Tomlet 6.2.0` emits `IL3053`.

---

## Cross-Language Visual Summary

![Cross-Language Parse Throughput](assets/crosslang-parse.svg)

![Lossless Round-Trip and In-Place Edit Latency](assets/crosslang-edit-lossless.svg)

<!-- BENCHMARK_CROSSLANG_START -->

### Cross-Language TOML Benchmarks (Parse, Lossless Render, & Edit+Write)

Measured via [benchmarks/run_crosslang_bench.py](../benchmarks/run_crosslang_bench.py) across deterministic corpora in randomized interleaved child processes (semantic equivalence against Python `tomllib` verified before timing).

- **Methodology boundary**: `Tomlite (Full AST)` materializes a complete `Dictionary<string, object>`/`List<object>` tree decoding every key and scalar; `Tomlite (Index Parse)` parses UTF-8 and builds node indexes with lazy scalar decoding; `Tomlite (Preserve Output)` emits preserved UTF-8 source spans (`Preserve`), while `EditTo` streams validated patches directly into an `IBufferWriter<byte>` without a second full document re-parse.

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

#### Windows (x64) — `Intel(R) Core(TM) i5-14600KF`

> Runtime / Toolchains: `.NET 10.0.404` (`X64`) · Commit `d860fb4` · `3` interleaved repeats/case · Convergent warmup + GC isolation · Metrics use per-run **median** latency / **MB/s** (higher is better).

**1. Full AST Parse & Index vs. Materialization (MB/s)**

| Implementation | Language | Version | `small_config` | `medium_lock` | `large_lock` | `escaped_strings` |
|---|---|---|---:|---:|---:|---:|
| **Tomlite (JIT, Full AST)** | C# (.NET 10.0.404) | `d860fb4` | 165.1 | 178.5 | 183.5 | 255.8 |
| Tomlite (JIT, Index Parse) | C# (.NET 10.0.404) | `d860fb4 (lazy scalars)` | 255.1 | 460.9 | 436.4 | 459.8 |
| **Tomlite (NativeAOT, Full AST)** | C# (NativeAOT) | `d860fb4` | 129.2 | 195.3 | 170.9 | 224.8 |
| Tomlite (NativeAOT, Index Parse) | C# (NativeAOT) | `d860fb4 (lazy scalars)` | 191.6 | 410.7 | 358.9 | 400.5 |
| Rust `toml` | Rust (1.99.1) | `1.2.3` | 70.2 | 95.2 | 93.2 | 125.2 |
| Go `go-toml/v2` | Go (1.27.4) | `v2.4.3` | 170.7 | 348.5 | 366.1 | 40.3 |
| Python `tomllib` | Python 3.15.2 | `stdlib` | 13.0 | 19.5 | 19.6 | 17.7 |

**2. Unmodified Lossless Parse + Output (`Preserve` Source-Span vs. Full CST Re-Render, MB/s)**

| Implementation | Language | Version | `small_config` | `medium_lock` | `large_lock` | `escaped_strings` |
|---|---|---|---:|---:|---:|---:|
| **Tomlite (JIT, Preserve Output)** | C# (.NET 10.0.404) | `d860fb4 (source-span)` | 268.6 | 493.0 | 365.4 | 461.0 |
| **Tomlite (NativeAOT, Preserve Output)** | C# (NativeAOT) | `d860fb4 (source-span)` | 202.9 | 365.7 | 343.6 | 372.8 |
| Rust `toml_edit` (CST) | Rust (1.99.1) | `0.25.21` | 32.0 | 45.8 | 49.2 | 108.0 |

**3. In-Place Edit + Write (`edit_config.toml` ~8.9 KB, 3 Key Updates + Output)**

| Implementation | Language | Version / Semantics | Throughput (MB/s) | Median (P90) Latency |
|---|---|---|---:|---:|
| **Tomlite (JIT, `TomlEdit` + `Preserve`)** | C# (.NET 10.0.404) | `d860fb4 (lossless)` | 155.6 | 57.4 μs (58.1 μs) |
| **Tomlite (JIT, `EditTo` Stream)** | C# (.NET 10.0.404) | `d860fb4 (patch-only UTF-8)` | 311.6 | 28.6 μs (29.1 μs) |
| **Tomlite (NativeAOT, `TomlEdit` + `Preserve`)** | C# (NativeAOT) | `d860fb4 (lossless)` | 119.4 | 74.8 μs (75.8 μs) |
| **Tomlite (NativeAOT, `EditTo` Stream)** | C# (NativeAOT) | `d860fb4 (patch-only UTF-8)` | 238.1 | 37.5 μs (37.7 μs) |
| Rust `toml_edit` (In-Place) | Rust (1.99.1) | `0.25.21 (lossless)` | 43.9 | 203.6 μs |
| Go `go-toml/v2` (Marshal) | Go (1.27.4) | `v2.4.3 (lossy)` | 80.1 | 111.5 μs |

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

---

## Large-File Parse & Write (`16 MB` / `64 MB` / `128 MB`, C# / .NET 10)

![Large-File Parse and Write Benchmarks](assets/large-file-bench.svg)

| Workload | **Tomlite** | `CsToml 1.8.6` | `Tomlyn 2.10.1` | `Tomlet 6.2.0` |
|---|---:|---:|---:|---:|
| **16 MB Tables Parse** (median / peak commit) | **168.0 ms** / **232 MB** | 459.8 ms / 287 MB | 645.7 ms / 231 MB | 5,371 ms / 322 MB |
| **64 MB Array Parse** (median / peak commit) | 918.1 ms / **684 MB** | **913.3 ms** / 1,267 MB | 7,868 ms / 1,543 MB | >60s timeout / 2,513 MB |
| **128 MB String Parse** (median / peak commit) | **44.3 ms** / **276 MB** | 73.3 ms / 665 MB | 186.2 ms / 669 MB | 757.5 ms / 943 MB |
| **16 MB Tables Write** (`Preserve` / total) | **8.9 ms** (**4.2 ms** ser) | 91.2 ms (84.2 ms ser) | 56.9 ms (53.1 ms ser) | 5,062 ms (5,056 ms ser) |
| **16 MB Tables `SaveAtomic`** (disk flush, 0 MB alloc) | **18.2 ms** | — | — | — |
| **16 MB Tables `Canonical`** (full re-emit + write) | **42.4 ms** | — | — | — |

---

## .NET Microbenchmarks (`Medium ~5 KB`, C# `.NET 10.0.15`, BenchmarkDotNet `0.15.8`)

| Operation | **Tomlite** | `CsToml 1.8.6` | `Tomlyn 2.11.1` | `Tommy 3.1.2` | `Nett 0.15.0` | `Tomlet 6.2.0` |
|---|---:|---:|---:|---:|---:|---:|
| **Parse (`string`, Medium)** | **16.5 μs** (59.6 KB) | — | 69.4 μs (32.0 KB) | 38.2 μs (119.3 KB) | 193.1 μs (758.4 KB) | 481.6 μs (370.4 KB) |
| **Parse (UTF-8 `byte[]`, Medium)** | 16.3 μs (59.6 KB) | **12.5 μs** (31.2 KB) | — | — | — | — |
| **Render / Serialize (Medium)** | **0.31 μs** (`Preserve` UTF-8) | 8.11 μs | 7.14 μs | — | — | 705.4 μs |

Using `doc.Edit(tx => ...)` to batch 20 writes into a single commit runs in **9.24 μs** (30.1 KB) versus **88.50 μs** (363.0 KB) for 20 individual commits (~9.6x faster).

---

## Typed Binding & Source Generator (Extreme 60+ Field Config)

![Extreme Binding vs Hand-Written vs Generator](assets/generator-bench.svg)

| Metric (9 Nested Types, 60+ Fields) | Hand-Written (`TomlNode`) | Built-in `TomlCodec` / `Codable` | Source-Generated |
|---|---:|---:|---:|
| **Manual Binding Boilerplate** | 282 lines | Explicit codec / `ITomlCodable` | **0 lines** (`1,039` lines `.g.cs`) |
| **NativeAOT Binary (`win-x64`)** | 2.00 MB | Zero reflection | **2.02 MB** (**+21.5 KB**) |
| **`Parse+Bind` Medium (~15 KB)** | 355.7 μs / 352.9 KB | **93.0 μs / 187.8 KB** (**3.8x**) | 355.4 μs / 346.6 KB |
| **`Parse+Bind` Large (~130 KB)** | 3.86 ms / 2.92 MB | **0.99 ms / 1.63 MB** (**3.9x**) | 4.03 ms / 2.92 MB |
| **`Write+Preserve` Medium (~15 KB)** | 3.08 ms / 8.87 MB | **0.15 ms / 585 KB** (**20.2x**) | 3.17 ms / 8.87 MB |
| **`Write+Preserve` Large (~130 KB)** | 163.5 ms / 437.8 MB | **7.53 ms / 4.71 MB** (**21.7x / 93x less alloc**) | 165.5 ms / 437.8 MB |

See [Source Generator Guide](GENERATOR.md) for the full Small/Medium/Large breakdown (`Parse+Bind`, `Bind-only`, and `Write+Preserve`).

---

## Codebase Size (C# `.cs` Only)

Measured with `CodeLineCounter` (`--count-loc`, counting `.cs` code lines excluding blank lines and comments; `bin`/`obj`/`artifacts` excluded) across the libraries participating in the full NativeAOT and large-file benchmark suite (competitor repositories inspected at upstream `HEAD` via temporary clone):

| Library (Version / Commit) | Core Library (LOC) | Tests (LOC) | Peripheral / Tooling (LOC) | Total (LOC) |
|---|---:|---:|---:|---:|
| **Tomlite** (`v0.1.0`) | **11,894** | 14,736 | 3,982 | 30,612 |
| `CsToml` (`1.8.6` / `7c82bcc`) | 18,074 | 16,156 | 7,206 | 41,436 |
| `Tomlyn` (`2.10.1` / `a7bb7a0`) | 18,741 | 8,771 | 5,748 | 33,260 |
| `Tomlet` (`6.2.0` / `723cdfd`) | 3,141 | 2,898 | 117 | 6,156 |

> **Notes**: `Tomlite v0.1.0` tags the single-root `Initial commit`. Peripheral/tooling covers `Tomlite.Generator` (`1,535` LOC), `examples` (`133` LOC), and `benchmarks` (`2,314` LOC); `Tomlite` tests include `Tomlite.Tests`, `Tomlite.Generator.Tests`, `Tomlite.Fuzz`, and `toml-test` adapters. Re-run locally with `dotnet run -c Release --project benchmarks/Tomlite.Benchmarks -- --count-loc`.

---

## Summary: Strengths & Trade-Offs

- **Strengths**:
  - **Minimal NativeAOT footprint**: adds only **+439 KB** over an empty NativeAOT app with zero trim warnings (2.2x smaller delta than `Tomlyn`, 4.7x smaller than `CsToml`).
  - **Lossless editing & streaming UTF-8 output**: `Preserve` output emits in **0.31 μs** (5 KB) and **8.9 ms** total write time (16 MB), while keeping comments, whitespace, and line endings intact; `WriteTo(IBufferWriter<byte>)` and `EditTo(IBufferWriter<byte>, ...)` allow direct UTF-8 emission without intermediate `string` transcoding or full re-parse when streaming edits.
  - **Cross-language parse competitiveness & escaped strings**: `Tomlite (Full AST)` and `Tomlite (Index Parse)` rival or beat Rust `toml` and handle dense escape workloads without the steep slowdown seen in pure-table Go implementations.
  - **Large-file speed & memory efficiency**: fastest among .NET libraries on multi-table (`168 ms`) and long-string (`44.3 ms`) inputs, and uses nearly half the peak OS commit memory of `CsToml` on huge arrays (`684 MB` vs `1,267 MB`) and strings (`276 MB` vs `665 MB`).
- **Trade-offs**:
  - **Go `go-toml/v2 v2.4.3` unmarshaling on plain-ASCII lockfiles**: on plain-ASCII lockfiles, `go-toml/v2` unmarshaling can beat eager `Dictionary`/`List` materialization, though `go-toml/v2` slows sharply on escape-heavy strings and drops comments on `Marshal`.
  - **Small/medium pure UTF-8 parsing in .NET**: on `1–35 KB` parse-only workloads without editing, `CsToml` (`12.5 μs`) is faster than eager `Tomlite` materialization because `Tomlite` builds source-preserving byte-span indexes and retains the source buffer to enable lossless editing.
  - **Pre-parsed field lookup vs. POCO serialization**: direct object/table field reads in `Tomlyn`/`CsToml` (`69–204 ns` for 5 nested fields) are faster than `Tomlite` path-cursor queries (`264 ns` flat / `607 ns` cursor), and `Tomlite` intentionally prioritizes configuration editing over reflection-based serialization.
