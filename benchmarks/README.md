# Benchmarks

`benchmarks/Tomlite.Benchmarks` is kept separate from the default solution (`tomlite.slnx`) so routine `dotnet build` and `dotnet test` runs do not restore `BenchmarkDotNet` or competitor packages.

The required .NET SDK version is specified in [global.json](../global.json). Correctness gates live in [tests](../tests/README.md); never treat benchmark numbers as a substitute for semantic verification.

## Included Benchmarks & Tools

| Suite / Flag | Purpose |
|---|---|
| `ParseBenchmarks` | UTF-8 & string parse throughput across Small (1 KB), Medium (5 KB), Large (35 KB), ExtraLarge (235 KB), and Huge (1 MB) inputs |
| `QueryBenchmarks` / `NameLookupBenchmarks` | Pre-parsed flat path, cursor chain, UTF-8 key, and warm lookup benchmarks |
| `EditRenderBenchmarks` | Single-key edits, `TomlEdit` transactions vs `Batch`, `AppendTable`, and `Preserve`/`Canonical` rendering |
| `RenderBenchmarks` | Unmodified document rendering (`Preserve` / `Canonical` / `ToTomlString`) vs competitor serialization |
| `BatchParseBenchmarks` | Sequential and `Parallel.For` throughput over 1,000 documents |
| `BindingBenchmarks` | Extreme 60+ field nested config (`Small` ~3 KB / `Medium` ~15 KB / `Large` ~130 KB): hand-written `TomlNode` vs `TomlCodec`/`ITomlCodable` vs `Tomlite.Generator` |
| `--retained-probe [N]` | Holds `N` parsed documents simultaneously and reports retained managed heap after full GC |
| `--endurance` | Long-running memory, GC heap/fragmentation, and periodic parse-throughput endurance soak (`--minutes`, `--interval-seconds`, `--log`) |
| `--count-loc [dir]` | Counts `.cs` files and lines of code (excluding blanks/comments) across Tomlite or an external directory |

## Pinned Third-Party Library Versions

Third-party packages referenced by `Tomlite.Benchmarks.csproj` are pinned as follows:

- `BenchmarkDotNet` `0.14.0`
- `CsToml` `1.8.6` (+ `CsToml.Generator` `1.8.6`)
- `Tomlyn` `2.10.1`
- `Samboy063.Tomlet` `6.2.0`
- `Tommy` `3.1.2`
- `Nett` `0.15.0`

## Common Commands

Run from the repository root:

```sh
# List available benchmark cases without running
dotnet run -c Release --project benchmarks/Tomlite.Benchmarks -- --list flat

# Run a filtered suite (defaults to ShortRun; use --job Default for formal runs)
dotnet run -c Release --project benchmarks/Tomlite.Benchmarks -- --filter '*NameLookupBenchmarks*'

# Run extreme-case hand-written vs TomlCodec/ITomlCodable vs source-generated comparison
dotnet run -c Release --project benchmarks/Tomlite.Benchmarks -- --filter '*BindingBenchmarks*'

# Smoke check the harness (do not report Dry numbers as performance results)
dotnet run -c Release --project benchmarks/Tomlite.Benchmarks -- --job Dry --filter '*NameLookupBenchmarks.HotSingleKey*'

# Standalone probe: hold 32 parsed documents simultaneously and measure retained managed heap after full GC
dotnet run -c Release --project benchmarks/Tomlite.Benchmarks -- --retained-probe 32

# Long-running endurance soak (e.g. 2 hours, logging every 5 minutes)
dotnet run -c Release --project benchmarks/Tomlite.Benchmarks -- --endurance --minutes 120 --interval-seconds 300 --log artifacts/endurance/soak-2h.log

# Count C# source files and lines across Tomlite (or pass a directory path to inspect another repo)
dotnet run -c Release --project benchmarks/Tomlite.Benchmarks -- --count-loc
```

By default, BenchmarkDotNet writes artifacts to a unique `artifacts/benchmarks/bdn-<timestamp>-<id>` directory (overridable via `--artifacts`).

## Measurement Conventions

- Separate internal `ParseOwned`, public `Parse` (copying), string decoding, and post-parse key lookup; do not compare operations with different workloads as equivalent speed ratios.
- Separate pre-resolved `Query`, single-transaction `Edit` vs. incremental writes, and pure rendering vs. parse-and-render. `Batch` is not an atomic transaction.
- `Allocated` measures cumulative managed allocations during an operation; retained heap after GC, process working set, peak commit, and binary size are distinct metrics.
- Pin source commit, input hashes, SDK version, OS, CPU, power plan, and GC/PGO configuration across A/B comparisons, and preserve raw logs and variance across independent runs.
- `Dry` validates the harness and `ShortRun` checks order of magnitude; use full `Default` runs on a quiet machine before drawing performance conclusions.
