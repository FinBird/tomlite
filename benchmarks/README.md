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
| `--compare-corpus <track> <file>` | Measures an external UTF-8 corpus, with full-value verification, separately labeled syntax, materialized AST, lossless-output, and `edit-write` tracks |
| [run_crosslang_bench.py](run_crosslang_bench.py) | Builds & benchmarks Tomlite (C#) alongside latest Rust (`toml`/`toml_edit`), Go (`go-toml/v2`), Python (`tomllib`/`tomlkit`), and optional MoonBit (`mbtoml`) runners in randomized interleaved processes |

## Pinned Benchmark Dependencies (Isolated in `benchmarks/`)

All third-party TOML libraries live exclusively inside `benchmarks/` (`src/Tomlite` has **zero** third-party dependencies):

- **.NET / C#** (`Tomlite.Benchmarks.csproj`):
  - `BenchmarkDotNet` `0.15.8`
  - `CsToml` `1.8.6` (+ `CsToml.Generator` `1.8.6`)
  - `Tomlyn` `2.11.1`
  - `Samboy063.Tomlet` `6.2.0`
  - `Tommy` `3.1.2`
  - `Nett` `0.15.0`
- **Rust** (`benchmarks/crosslang/rust/Cargo.toml`): `toml` `1.2.3+spec-1.1.0`, `toml_edit` `0.25.21+spec-1.1.0`
- **Go** (`benchmarks/crosslang/go/go.mod`): `github.com/pelletier/go-toml/v2` `v2.4.3`
- **Python** (`benchmarks/crosslang/python/bench.py`): stdlib `tomllib` (plus optional `tomlkit` `0.15.3`)
- **MoonBit** (optional local/external runner): `mbtoml` `0.1.1` (`8673d526`)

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

## mbtoml External-Corpus Comparison

`compare_mbtoml.py` compares prebuilt runners using the four original corpora from
[Kaida-Amethyst/toml.mbt](https://github.com/Kaida-Amethyst/toml.mbt/tree/8673d5261e4a33dd331c1e820e1d7a56e1d3b4f7/scripts/compare_bench).
It checks complete SHA-256 hashes, every Tomlite key/type/value against Python `tomllib`,
and optionally Rust's oracle and MoonBit's `toml_test` decode/lossless adapters before timing.
The upstream count digest is also checked, but is not treated as proof of value equality.

The Tomlite tracks deliberately do different work:

| Track | Work included | Comparison boundary |
|---|---|---|
| `parse` | Public `Parse`, input copy, validated node index, top-level digest, dispose | Scalars remain lazily decoded; **not** a materialized map AST |
| `parse-owned` | Internal `ParseOwned`, otherwise as above | Friend-only no-input-copy lower bound, not a public byte API |
| `materialize` | Public parse plus full `Dictionary<string, object>` / `List<object>` tree, decoded keys and all typed scalar values | Closest to upstream Track A; the adapter traverses internal node IDs, not public cursors |
| `materialize-owned` | Same complete tree, internal no-input-copy parse | Internal optimized variant; keep separate from the public input contract |
| `lossless` | Public parse + allocated `ToTomlString(Preserve)` + dispose | Same unchanged-output task as Track B, but Tomlite preserves source spans rather than re-rendering a full decor CST |
| `lossless-owned` | Same string output, internal no-input-copy parse | Internal optimized variant |
| `lossless-bytes` | Public parse + allocated `ToUtf8Bytes(Preserve)` + dispose | Separate UTF-8 output track; do not substitute for the string-output comparison |

Tomlite warms up for at least one second, then measures ten batches of at least 55 ms each,
including allocations, GC and disposal (no forced GC inside timing). Upstream runners retain
their original warmup/sampling protocol. The driver randomizes sequential process order with
a fixed seed over three independent repetitions; it retains per-process results, Tomlite's raw
batch samples, input/binary/source hashes, and missing-runner status in a **new** output directory.
MB/s means decimal input bytes divided by elapsed time, not combined input/output traffic.
No on-disk I/O or process startup is included in reported operation latency.

### Reproduce (Windows Git Bash)

Install .NET, Rust, Go, Python 3.11+ and the [official MoonBit toolchain](https://www.moonbitlang.com/download).
Keep the reference checkout isolated, and build from a separate control directory. From this repository root:

```sh
reference=$(mktemp -d)
git clone https://github.com/Kaida-Amethyst/toml.mbt.git "$reference/upstream"
git -C "$reference/upstream" checkout --detach 8673d5261e4a33dd331c1e820e1d7a56e1d3b4f7
reference=$(cygpath -am "$reference/upstream")
work="$(pwd -W)/artifacts/mbtoml-reproduction"
mkdir -p "$work"
python -I "$reference/scripts/compare_bench/corpus_gen.py" --out-dir "$work/corpora"
dotnet build benchmarks/Tomlite.Benchmarks -c Release -warnaserror --artifacts-path "$work/build"

python -I - "$reference" "$work" <<'PY'
import json, shutil, sys
from pathlib import Path
reference, work = map(Path, sys.argv[1:])
runner = work / "moon-runner"
runner.mkdir()
for name in ("main.mbt", "moon.mod", "moon.pkg"):
    shutil.copyfile(reference / "scripts/compare_bench/moonbit_krile" / name, runner / name)
(runner / "moon.work").write_text("members = " + json.dumps([".", reference.as_posix()]), encoding="utf-8")
(work / "go.work").write_text('go 1.25.1\nuse "' + reference.as_posix() + '/scripts/compare_bench/go_bench"\n', encoding="utf-8")
PY
moon -C "$work/moon-runner" build --release --target native
moon -C "$work/moon-runner" build --release --target wasm
cargo build --release --locked --manifest-path "$reference/scripts/compare_bench/rust_bench/Cargo.toml"
CGO_ENABLED=0 GOFLAGS=-mod=readonly GOWORK="$work/go.work" go build -trimpath \
  -o "$work/go-bench.exe" "$reference/scripts/compare_bench/go_bench/main.go"

python -I benchmarks/compare_mbtoml.py \
  --corpus-dir "$work/corpora" \
  --tomlite "$work/build/bin/Tomlite.Benchmarks/release/Tomlite.Benchmarks.dll" \
  --moon-native "$work/moon-runner/_build/native/release/build/krile/compare_bench_krile/compare_bench_krile.exe" \
  --moon-decoder "$work/moon-runner/_build/native/release/build/Kaida-Amethyst/toml/cmd/toml_test/toml_test.exe" \
  --moon-wasm "$work/moon-runner/_build/wasm/release/build/krile/compare_bench_krile/compare_bench_krile.wasm" \
  --moonrun "$(cygpath -am "$(command -v moonrun)")" \
  --rust "$reference/scripts/compare_bench/rust_bench/target/release/rust_bench.exe" \
  --go "$work/go-bench.exe" --python-runner "$reference/scripts/compare_bench/py_bench/bench.py" \
  --repeats 3 --output "$work/results"
```

Use `--verify-only` for correctness without timings. Test the semantic comparator with
`python -I benchmarks/test_compare_mbtoml.py`. Optional runners omitted on the command line
are explicitly recorded as missing; a supplied runner that fails or disagrees aborts the run.
Results from different CPUs/OSes/toolchains cannot be divided into valid speedup ratios.
Beating mbtoml with Tomlite alone does not disprove mbtoml's separate Go/Python/Rust claims;
test those pairs directly and report wins and losses without generalizing beyond these corpora.
