# Examples

Run all commands from the repository root. The required .NET SDK is pinned in [global.json](../global.json). These projects reference only the core `Tomlite` library with no third-party runtime dependencies.

| Project | Demonstrates | Command |
|---|---|---|
| [Tomlite.QuickStart](Tomlite.QuickStart/Program.cs) | Parsing, strict/default/try reads, and comment-preserving edits | `dotnet run --project examples/Tomlite.QuickStart` |
| [Tomlite.Editing](Tomlite.Editing/Program.cs) | Multi-key transactions, rollback on error, cursor stability across commits, and all 3 write modes | `dotnet run --project examples/Tomlite.Editing` |
| [Tomlite.FileEditing](Tomlite.FileEditing/Program.cs) | Loading, atomic save, external modification conflict detection, and first-time save | `dotnet run --project examples/Tomlite.FileEditing` |
| [Tomlite.AotSmoke](Tomlite.AotSmoke/Program.cs) | Public API round-trip under NativeAOT compilation | See below |

The first three examples print `QUICKSTART PASS`, `EDITING PASS`, and `FILE EDITING PASS` respectively on success, and exit non-zero on assertion failure.

`QuickStart` and `Editing` operate purely in memory. `FileEditing` creates temporary configuration files under the system temp directory and cleans them up on exit without touching user configuration files.

## NativeAOT Smoke Test

Requires a platform C++ native build toolchain (see [Development Guide](../docs/DEVELOPMENT.md)):

```sh
# Windows x64:
dotnet publish examples/Tomlite.AotSmoke -c Release -r win-x64 -o artifacts/aot-smoke
./artifacts/aot-smoke/Tomlite.AotSmoke.exe
```

Expected output includes `AOT SMOKE PASS`. Standard `dotnet run` runs under JIT and does not verify NativeAOT compilation or trimming.

See [API Reference](../docs/API.md) for complete usage contracts and boundaries.
