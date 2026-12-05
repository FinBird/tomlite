# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- `Tomlite.Generator`: upgraded Roslyn dependency to `Microsoft.CodeAnalysis.CSharp` `5.0.0` (targeting .NET 10 / C# 14), added `IReadOnlyList<T>` and `IReadOnlyCollection<T>` support (scalars, dates, enums, and nested `[[array_of_tables]]`), supported mapped `required` properties without `[SetsRequiredMembers]`, and skipped compiler-synthesized properties (such as `record` `EqualityContract`) while supporting `record class`, `record struct`, and C# 14 `field`-backed properties.
- CI & Hygiene: added `macos-latest` to the `Verify` matrix, benchmark project build verification (`-warnaserror`), transitive NuGet vulnerability checking, curated `.NET` analyzer rules (`CA1305` on `src/`, `CA1825`–`CA1866`, `CA2208`), a `.github/workflows/auto-format.yml` workflow, and a `.githooks/pre-commit` formatting hook.
- Endurance Telemetry: added `--endurance` mode in `Tomlite.Benchmarks` for long-running memory, GC fragmentation, and periodic parse-throughput verification.

## [0.1.0] - 2026-12-06

### Added
- Zero-dependency TOML 1.1.0 & 1.0.0 parser, unified `TomlNode` path cursor, lossless byte-patch `TomlEdit` transactions, and `Preserve` / `Canonical` / `Format` emission modes.
- Reflection-free typed binding (`ITomlCodable<T>`, `ITomlCodecProvider<T>`, `TomlCodec<T>`, `TomlTableReader` / `TomlTableWriter`) backed by single atomic `TomlEdit` commits.
- Atomic file saves with SHA-256 baseline conflict detection and NativeAOT compatibility (`IsAotCompatible=true`).
- Experimental standalone compile-time source generator (`Tomlite.Generator`) for `[TomlSerializable]` types.
- Initial xUnit test suite, deterministic & SharpFuzz harnesses, `toml-test` conformance adapters, and BenchmarkDotNet comparison suite under the Apache License 2.0.
