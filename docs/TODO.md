# TODO

This file tracks concrete remaining work and its acceptance criteria. It does not record historical completion logs or treat intentional API boundaries as bugs.

See [Roadmap](ROADMAP.md) for overall direction and [API Reference](API.md) for the current public contract.

## GitHub CI First Run

- [x] Trigger the [Verify workflow](../.github/workflows/verify.yml) on GitHub and observe a clean runner pass.
  Acceptance: both `build-and-test` (`ubuntu-latest`, `windows-latest`, and `macos-latest`) and `aot-and-conformance` (`windows-latest`) succeed end-to-end, confirming SDK resolution, NativeAOT toolchain, pinned tool downloads/SHA-256 verification, official `toml-test` 1.0/1.1/public-cursor suites, and the 60s SharpFuzz smoke test. Preserve the CI run log.
  Verified in [`Verify` run #47571067812](https://github.com/FinBird/tomlite/actions/runs/47571067812) and [`Auto Format` run #47571067946](https://github.com/FinBird/tomlite/actions/runs/47571067946).

## Long-Running Fuzzing & Formal Benchmarks

- [ ] Complete a 24–48 hour coverage-guided fuzzing campaign using SharpFuzz / libFuzzer, retaining the initial/incremental corpus, any crash inputs, and logs.
  Record commit hash, environment, driver version, time budget, and execution statistics; short smoke runs do not replace long-running coverage-guided fuzzing. If any failure is found, add a minimal regression test, fix it, and re-verify. See [Testing Guide](TESTING.md).
- [ ] Publish reproducible benchmark results with raw multi-run data.
  Pin commit, SDK, hardware, power/GC/PGO settings, competitor versions, and input hashes, and report variance. Separate Parse, Query, Edit, Preserve, Canonical, and Format workloads, separate cumulative allocations from retained heap, and do not conflate lossless and lossy operations. See [Benchmarks](../benchmarks/README.md).
