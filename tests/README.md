# Test Projects

Run `dotnet test` from the repository root to build and run both xUnit test suites (`Tomlite.Tests` and `Tomlite.Generator.Tests`). No native C++ compiler or external test runner is required for unit tests.

| Directory | Scope | Entry Point |
|---|---|---|
| `Tomlite.Tests` | Core parsing, querying, transactional editing, rendering, file I/O, concurrency, and regressions | `dotnet test tests/Tomlite.Tests` |
| `Tomlite.Generator.Tests` | Generator diagnostics, source snapshots, post-generation compilation checks, partial dedup, and end-to-end round-trips | `dotnet test tests/Tomlite.Generator.Tests` |
| `Tomlite.Fuzz` | Seeded mutation, grammar generation, mode matrix checks, and SharpFuzz / libFuzzer oracle | `dotnet run -c Release --project tests/Tomlite.Fuzz -- --selftest 200000 24301` |
| `Tomlite.TestDecoder` / `Tomlite.TestEncoder` | Stdin/stdout protocol adapters for the official `toml-test` suite (not xUnit projects) | See [Testing Guide](../docs/TESTING.md) |

## Organization Conventions

- Core unit tests are grouped under `Parsing`, `Query`, `Editing`, `Render`, `Save`, `Concurrency`, and cross-cutting `Regression`.
- `Infrastructure` contains test helpers only (temp directories, shared assertions, serial memory-test collection, and the Roslyn generator harness/snapshots).
- New regression tests should be named after the behavior they verify rather than review rounds or temporary IDs.
- Tests holding document/file handles should dispose them cleanly; memory-allocation tests belong in the serial `MemoryTestCollection` and must not be conflated with BenchmarkDotNet results.
- xUnit covers deterministic behavior and bounded resource/complexity regressions; formal microbenchmarks live in [benchmarks](../benchmarks/README.md) and are excluded from the default solution.

Run a filtered test suite directly:

```sh
dotnet test tests/Tomlite.Tests --filter FullyQualifiedName~InlineTableEditTests
```

See [Testing Guide](../docs/TESTING.md) for NativeAOT smoke verification, official `toml-test` conformance instructions, and SharpFuzz coverage-guided fuzzing.
