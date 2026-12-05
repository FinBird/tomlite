# Roadmap

Tomlite focuses on configuration reading and lossless editing: maintaining zero third-party runtime dependencies and full NativeAOT compatibility, while prioritizing predictable behavior, validated mutations, and reproducible results over expanding abstraction layers or general-purpose object serialization.

Concrete remaining items and acceptance criteria are tracked in [TODO](TODO.md). Operational commands live in [Development Guide](DEVELOPMENT.md) and [Testing Guide](TESTING.md).

## Current Baseline

The core library implements TOML 1.0/1.1 parsing, a unified `TomlNode` path cursor, byte-patch transactions (`TomlEdit`), localized inline-table editing, array-of-tables editing, `Preserve`/`Canonical`/`Format` emission, external conflict detection, atomic file saving, and a built-in reflection-free typed binding layer (`ITomlCodable<T>`, `ITomlCodecProvider<T>`, `TomlCodec`) backed by atomic `TomlEdit` commits.

The verification suite covers xUnit unit tests, deterministic functional fuzzing, coverage-guided SharpFuzz harness support, official `toml-test` decoder/encoder adapters, and a NativeAOT smoke application.

`Tomlite.Generator` provides compile-time `[TomlSerializable]` companion generation (`Read`/`Write`) with zero reflection, supporting `public` and `internal` types, escaped C# keyword identifiers, `[TomlPropertyName]`, `[TomlIgnore]`, `init`-only and `[SetsRequiredMembers]` properties, all 8 TOML/BCL date-time types, reflection-free `enum` `switch` mapping, nullable value types, `List<T>`, nested `[TomlSerializable]` objects, and `[[array_of_tables]]` collections (`T[]` / `List<T>`), all verified by post-generation `CSharpCompilation` diagnostics. It remains an experimental standalone project (`IsPackable=false`) and is not bundled into the core library.

## Milestones

| Milestone | Goal | Exit Criteria |
|---|---|---|
| CI Verification | Cover cross-platform builds and Windows NativeAOT/conformance/SharpFuzz checks in a single workflow | Both `build-and-test` and `aot-and-conformance` jobs pass on clean GitHub runners with traceable logs |
| Generator Reliability | Support rich real-world config shapes with zero reflection and verify generated code compilation | Internal types, keyword escaping, nested tables, arrays of tables, enums, dates, `init`/`[TomlPropertyName]`/`[TomlIgnore]`, and post-generation `CSharpCompilation` checks pass (achieved) |
| Release Readiness | Keep package surface, documentation, examples, and benchmark suite clean and accurate | Public docs, OSS templates, source-reference config, and repository layout reviewed |
| Long-Term Quality Evidence | Accumulate coverage-guided fuzzing corpus and establish reproducible performance baselines | 24–48h fuzzing campaign and multi-run benchmarks recorded with raw logs and environment metadata |

## Future Direction

- **Editing Capabilities**: Evaluate additional structural table operations only when driven by real configuration editing use cases; any addition must preserve clear byte-span ownership, failure semantics, and full re-parse validation before commit.
- **Source Generator**: Evaluate optional `TomlEdit` batching inside generated `Write` (currently sequential writes) and `Dictionary<string, T>` / custom converter hooks based on real-world demand while keeping generated code strictly compile-time static with zero Roslyn or reflection dependencies in the core library. See [Source Generator Guide](GENERATOR.md).
- **Performance & Memory**: Guide optimizations with isolated, reproducible BenchmarkDotNet measurements across parse, pre-resolved query, transactional edit, and render paths without compromising lossless preservation, error reporting, or resource limits.

## Deliberate Design Trade-Offs

- Path-based cursors, concurrent lock-free reads on a stable baseline, per-document write serialization, and caller-coordinated read/write concurrency remain core contracts.
- `Batch` does not become an atomic rollback transaction; `Save` does not create missing parent directories; `Format` does not replace `Preserve` as the default mode.
- Table header deletion/renaming and automatic creation of deeply nested missing keys inside inline tables `{ ... }` remain intentionally unsupported under the lossless byte-span model.

See [Architecture](ARCHITECTURE.md) and [API Reference](API.md) for full details.
