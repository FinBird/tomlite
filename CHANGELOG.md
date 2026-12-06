# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.1.1] - 2026-12-07

### Added

- `doc.WriteTo(IBufferWriter<byte>, ...)`: writes UTF-8 output straight into a caller buffer writer with **zero defensive copy** in `Preserve` mode (no intermediate `byte[]` or `string`).
- `doc.EditTo(IBufferWriter<byte>, ...)` / `doc.EditToUtf8Bytes(...)`: stage `TomlEdit` patches and emit the merged UTF-8 result **without mutating the baseline** and without a second full document re-parse. `Edit(...)` keeps its atomic re-parse contract for callers that keep querying the document. State-passing `<TState>` overloads avoid closure allocation.
- `benchmarks/Tomlite.CorpusProbe`: standalone zero-third-party-dependency NativeAOT probe (`PublishAot=true`, `OptimizationPreference=Speed`, `TreatWarningsAsErrors=true`), wired into the `Verify` workflow and into `run_crosslang_bench.py --aot`.
- `docs/BENCHMARKS.md`: dedicated benchmark and footprint report, plus generated `docs/assets/crosslang-parse.svg` and `docs/assets/crosslang-edit-lossless.svg` charts.
- Platform-scoped test attributes: `[MacOsArm64Fact]` (asserts native Apple Silicon execution and non-regression) and `[WindowsFact]` (CRLF byte-exactness across scanning, trusted decoding, `TomlEdit`, and `Preserve`).
- `Tomlite.Generator`: upgraded Roslyn dependency to `Microsoft.CodeAnalysis.CSharp` `5.0.0` (targeting .NET 10 / C# 14), added `IReadOnlyList<T>` and `IReadOnlyCollection<T>` support (scalars, dates, enums, and nested `[[array_of_tables]]`), supported mapped `required` properties without `[SetsRequiredMembers]`, and skipped compiler-synthesized properties (such as `record` `EqualityContract`) while supporting `record class`, `record struct`, and C# 14 `field`-backed properties.
- Endurance telemetry: `--endurance` mode in `Tomlite.Benchmarks` for long-running memory, GC fragmentation, and periodic parse-throughput verification.

### Changed

- `TomlLexer.ScanBasicString`: after the first `\` escape the scanner absorbs dense escapes in a **16-byte scalar window** and only returns to the vectorized `IndexOfAny` fast path after a full window of ordinary bytes. Escape-free strings still reach the closing quote in one vectorized scan, so plain-text throughput is unchanged while escape-heavy input stops thrashing SIMD (notably ARM64 `ExtractMostSignificantBits`). `ScanKeySegment` deliberately keeps the `SearchValues<byte>` vector path.
- `TomlValueDecoder`: `DecodeBasicBodyTrusted` is now a small inline-friendly fast path (escape-free bodies decode with a single `GetString`); escape-bearing bodies go through `TryDecodeBasicTrusted`, which copies the prefix once and bulk-copies ordinary runs instead of re-scanning from offset 0.
- `TomlKeyTable`: replaced the array-plus-`Dictionary` interning design with a **flat open-addressing table** and word-level hashing (`Unsafe.ReadUnaligned` + `BitOperations.RotateLeft`). Escape-free keys are interned as **zero-copy slices of the document source** (`InternSourceSlice`); only decoded/synthetic keys copy into a contiguous arena. `GetName` publishes its string cache with a lock-free CAS.
- `TomlParseResult.ChildIndex`: `Dictionary<long, int>` replaced by `TomlChildIndex`, a power-of-two Fibonacci-hashed open-addressing table with packed `ulong` keys and co-located values (single cache line per probe).
- `TomlDocument`: the mutation lock is now `System.Threading.Lock` (reentrant, `IsHeldByCurrentThread` assertions) instead of `object`/`Monitor`.
- Read and materialization paths now honour a parse-time `EscapeFree` flag (`TomlNodeFlags.EscapeFree` + `ScalarKindTable` bit), so escape-free strings skip the `IndexOf('\\')` probe entirely at decode time.
- `ExternalCorpusProbe`: convergent warmup raised to `2.0–5.0 s` for JIT and `0.2–2.5 s` for NativeAOT (3×100 ms windows within `<3%`), blocking full GC between warmup and sampling, `11×60 ms` samples, and `median_us` as the primary metric alongside `min`/`p90`/`stdev`/`architecture`/`is_aot`/`warmup_ms`. New `edit-write-utf8` and `edit-stream` tracks.
- `run_crosslang_bench.py`: internal `ParseOwned` tracks are opt-in (`--include-owned`), NativeAOT runs are first class (`--aot`), per-platform sections are upserted (a single-platform run no longer wipes Linux/macOS results), and `--update-benchmarks-doc` / `--update-charts` / `--update-readme` automate docs, SVG charts, and README highlights.
- `README.md` benchmark section condensed to headline charts, a cross-language snapshot table, and a link to the new report; detailed tables, NativeAOT footprint, large-file results, microbenchmarks, typed-binding trade-offs, and LOC counts moved to `docs/BENCHMARKS.md`.
- `release-benchmarks.yml` now pins `architecture: arm64` for `macos-latest`, asserts the runtime `ProcessArchitecture == Arm64` (catching Rosetta), publishes the NativeAOT probe, and regenerates docs/charts/highlights on release.

### Performance

- NativeAOT (13/13 workloads faster; interleaved 3-round medians on Windows x64): `small_config` parse **−22.3%**, materialize **−18.4%**, lossless **−21.5%**; `escaped_strings` parse **−18.5%**, materialize **−19.3%**, lossless **−14.8%**; `medium_lock` parse **−19.4%**, materialize **−9.5%**, lossless **−19.9%**; `large_lock` parse **−6.3%**, materialize **−4.8%**, lossless **−9.5%**; `edit_config` edit-write **−21.7%**. The streaming `EditTo` path measures **36.5 µs / 244 MB/s** on `edit_config.toml`.
- Allocation per operation fell **10%–42%** on every workload (both JIT and NativeAOT), e.g. `escaped_strings` parse `1,223,617 → 788,498 B` and `medium_lock` parse `3,755,079 → 2,180,718 B`.
- JIT: `medium_lock/materialize` **−27.6%** and `medium_lock/lossless` **−5.7%** against the previous release build, with `small_config` / `escaped_strings` improving **10–16%**.

### Fixed

- `Verify` smoke payload used the TOML 1.1-only `\xHH` escape while `Tomlite.CorpusProbe` validates against TOML 1.0 (matching Python `tomllib`); the smoke step now uses `\u0042`.
- `setup-dotnet` pinned to a real release commit, and macOS temporary paths canonicalized in tests.

### CI & Hygiene

- Added `macos-latest` to the `Verify` matrix, benchmark project build verification (`-warnaserror`), transitive NuGet vulnerability checking, curated `.NET` analyzer rules (`CA1305` on `src/`, `CA1825`–`CA1866`, `CA2208`), an `auto-format` workflow, and a `.githooks/pre-commit` formatting hook.

### Tests

- `DenseEscapeBoundaryTests`: pins `0/1/7/8/15/16/17/31/32/33/64`-byte scalar-window boundaries, the full escape set, TOML 1.1 version gates, illegal controls, surrogate and truncation errors (exact code/offset/length), and `DecodeStringTrusted` vs `DecodeString` parity.
- `KeyTableAndAllocationRegressionTests`: key lengths `0–64 B` plus non-ASCII UTF-8, exact 32-bit `HashBytes` collisions, 2,500+ key growth, concurrent readers, `InternSourceSlice` zero-copy interning, `TomlChildIndex` root/growth/`EnsureCapacity`, `EscapeFree` flag propagation (including scalar array elements), and allocation ceilings for `small_config` / 1,650-entry `escaped_strings`.
- `DirectWriteAndStreamEditTests`: `WriteTo` parity across `Preserve`/`Canonical`/`Format`, pending-element flush, null/disposed guards, and `EditTo` / `EditToUtf8Bytes` byte-identical to `Edit` + `ToUtf8Bytes(Preserve)` while leaving the baseline untouched.

## [0.1.0] - 2026-12-06

### Added
- Zero-dependency TOML 1.1.0 & 1.0.0 parser, unified `TomlNode` path cursor, lossless byte-patch `TomlEdit` transactions, and `Preserve` / `Canonical` / `Format` emission modes.
- Reflection-free typed binding (`ITomlCodable<T>`, `ITomlCodecProvider<T>`, `TomlCodec<T>`, `TomlTableReader` / `TomlTableWriter`) backed by single atomic `TomlEdit` commits.
- Atomic file saves with SHA-256 baseline conflict detection and NativeAOT compatibility (`IsAotCompatible=true`).
- Experimental standalone compile-time source generator (`Tomlite.Generator`) for `[TomlSerializable]` types.
- Initial xUnit test suite, deterministic & SharpFuzz harnesses, `toml-test` conformance adapters, and BenchmarkDotNet comparison suite under the Apache License 2.0.
