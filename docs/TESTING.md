# Testing Guide

## Unit Tests

Run from the repository root:

```sh
dotnet build
dotnet test
```

`dotnet test` executes both xUnit suites (`Tomlite.Tests` and `Tomlite.Generator.Tests`) without requiring NativeAOT tools or external test runners. SDK selection follows [global.json](../global.json).

| Test Area | Coverage |
|---|---|
| [Tomlite.Tests/Parsing](../tests/Tomlite.Tests/Parsing) | Lexing, syntax, TOML 1.0/1.1 rules, resource limits, dates, and value encoding |
| [Tomlite.Tests/Query](../tests/Tomlite.Tests/Query) | Path cursors, arrays, lookup caching, trivia spans, and read-side regressions |
| [Tomlite.Tests/Editing](../tests/Tomlite.Tests/Editing) | Transaction planning, patch identity, inline tables, arrays of tables, and read-your-own-writes |
| [Tomlite.Tests/Binding](../tests/Tomlite.Tests/Binding) | `ITomlCodable<T>`, `TomlCodec`, `TomlTableReader`/`TomlTableWriter`, validation, and atomic round-trips |
| [Tomlite.Tests/Render](../tests/Tomlite.Tests/Render) | `Preserve` / `Canonical` / `Format`, span invariants, idempotence, and round-trips |
| [Tomlite.Tests/Save](../tests/Tomlite.Tests/Save) | File baselines, save failure boundaries, conflict detection, disposal, and memory regressions |
| [Tomlite.Tests/Concurrency](../tests/Tomlite.Tests/Concurrency) | Concurrent writes, lock-free reads on stable baselines, and coordination contracts |
| [Tomlite.Generator.Tests](../tests/Tomlite.Generator.Tests) | Source snapshots, `TOML0001`/`TOML0002` diagnostics, post-generation `CSharpCompilation` verification, partial dedup, and compiled end-to-end round-trips |

## Full Release Verification

To run the same cross-platform checks as CI's `build-and-test` job locally:

```sh
dotnet build -c Release -warnaserror
Configuration=Release dotnet format --no-restore --verify-no-changes --severity warn
dotnet test -c Release --no-build --no-restore

dotnet run -c Release --no-build --project examples/Tomlite.QuickStart
dotnet run -c Release --no-build --project examples/Tomlite.Editing
dotnet run -c Release --no-build --project examples/Tomlite.FileEditing

dotnet run -c Release --no-build --project tests/Tomlite.Fuzz -- --selftest 200000 24301
dotnet run -c Release --no-build --project tests/Tomlite.Fuzz -- --gentest 32 40503
dotnet run -c Release --no-build --project tests/Tomlite.Fuzz -- --modes
```

## Functional Fuzzing (`Tomlite.Fuzz`)

No SharpFuzz or native driver is needed for deterministic functional checks:

```sh
dotnet run -c Release --project tests/Tomlite.Fuzz -- --selftest 100000 24301
dotnet run -c Release --project tests/Tomlite.Fuzz -- --gentest 32 40503
dotnet run -c Release --project tests/Tomlite.Fuzz -- --modes
```

- `--selftest`: Mutates built-in seeds deterministically using a fixed seed. Append `--corpus <dir>` to also ingest `.toml` files recursively. Logs separate total inputs from accepted parses.
- `--gentest`: Grammar-generates valid documents and applies random public-API edits (32 rounds cover 8 styles x 4 sizes). On failure, writes the failing input and prints the round number and seed for replay.
- `--modes`: Correctness matrix across input sizes, editing operations, rendering modes, and saves.

### Assertion Scope (`Harness.cs`)

For every accepted input, [Harness.cs](../tests/Tomlite.Fuzz/Harness.cs) verifies:

- `Preserve` output is byte-identical to the input.
- `Canonical` and `Format` outputs re-parse cleanly with equivalent table keys (name-sorted comparison), ordered arrays, and identical scalar lexemes.
- `Canonical` and `Format` are idempotent (`emit(emit(x)) == emit(x)`).

Syntax errors and resource-limit rejections (`TomlSyntaxException` / `TomlResourceLimitException`) are expected for invalid or oversized inputs. Replay a single failing file with an uninstrumented build:

```sh
dotnet run -c Release --project tests/Tomlite.Fuzz -- --check-input path/to/failure.toml
```

## NativeAOT Smoke Test

Standard `dotnet run` runs under JIT. To verify NativeAOT compilation and trimming:

```sh
dotnet publish examples/Tomlite.AotSmoke -c Release -r win-x64 -o artifacts/verify/aot
./artifacts/verify/aot/Tomlite.AotSmoke.exe
```

[Tomlite.AotSmoke.csproj](../examples/Tomlite.AotSmoke/Tomlite.AotSmoke.csproj) enables `PublishAot=true` and treats warnings as errors. Output must include `AOT SMOKE PASS`.

## Official `toml-test` Conformance

`tests/Tomlite.TestDecoder` and `tests/Tomlite.TestEncoder` implement the stdin/stdout protocol for [toml-lang/toml-test](https://github.com/toml-lang/toml-test).

On Windows x64 (Bash, matching `.github/workflows/verify.yml`):

```bash
out="artifacts/official"
mkdir -p "$out/tools"
dotnet publish tests/Tomlite.TestDecoder -c Release -r win-x64 --self-contained false -o "$out/decoder"
dotnet publish tests/Tomlite.TestEncoder -c Release -r win-x64 --self-contained false -o "$out/encoder"

archive="$out/tools/toml-test.gz"
runner="$out/tools/toml-test.exe"
curl -fsSL 'https://github.com/toml-lang/toml-test/releases/download/v2.2.0/toml-test-v2.2.0-windows-amd64.exe.gz' -o "$archive"
echo "90a455788486e7e308e41ea4cb11b0136b71b6e74a1ae086d1aa92b20774cb7e  $archive" | sha256sum -c -
gzip -dc "$archive" > "$runner"

"$runner" test -toml=1.1 -decoder="$out/decoder/Tomlite.TestDecoder.exe" -encoder="$out/encoder/Tomlite.TestEncoder.exe"
"$runner" test -toml=1.0 -decoder="$out/decoder/Tomlite.TestDecoder.exe --toml-version=1.0" -encoder="$out/encoder/Tomlite.TestEncoder.exe"
"$runner" test -toml=1.1 -decoder="$out/decoder/Tomlite.TestDecoder.exe --public-cursor"
```

## Coverage-Guided Fuzzing (SharpFuzz + libFuzzer)

For coverage-guided fuzzing with `SharpFuzz` and `libfuzzer-dotnet`:

1. Publish `tests/Tomlite.Fuzz` into an isolated output directory with `-p:EnableSharpFuzz=true -p:PublishReadyToRun=false -p:UseAppHost=true`.
2. Instrument `Tomlite.dll` in place by running `Tomlite.Fuzz --instrument`.
3. Launch `libfuzzer-dotnet` (pinned Windows SHA-256 and exact CI invocation are in [.github/workflows/verify.yml](../.github/workflows/verify.yml)) pointing to `--target_arg=--libfuzzer`, a seed corpus directory, and `-max_total_time=<seconds>`.
4. Confirm the log records non-zero `stat::number_of_executed_units` and coverage `ft:` features.

Short 60-second runs act as CI smoke checks; a 24–48 hour coverage-guided campaign remains tracked in [TODO](TODO.md). Always replay crash artifacts using an **uninstrumented** build with `--check-input`.
