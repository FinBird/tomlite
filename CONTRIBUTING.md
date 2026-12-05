# Contributing to Tomlite

Thank you for your interest in contributing to Tomlite!

## Prerequisites

- **.NET SDK**: Install the version specified in [global.json](global.json). Run `dotnet --version` at the repository root to verify the active SDK.
- **NativeAOT** (optional, for publishing `examples/Tomlite.AotSmoke`): Requires the platform's C++ native build toolchain (e.g., Visual Studio "Desktop development with C++" workload on Windows, or `clang`/`zlib` on Linux).

## Development Workflow

Run all commands from the repository root:

```sh
dotnet build
dotnet test
```

### Code Style & Formatting

[Directory.Build.props](Directory.Build.props) enables `EnforceCodeStyleInBuild` and nullable reference types, and [.editorconfig](.editorconfig) defines formatting rules (LF line endings, UTF-8, 4-space indentation for C#).

Before opening a pull request, verify formatting and analyzers under `Release`:

```sh
dotnet build -c Release -warnaserror
Configuration=Release dotnet format --no-restore --verify-no-changes --severity warn
```

(In PowerShell: `$env:Configuration = 'Release'; dotnet format --no-restore --verify-no-changes --severity warn`)

### Verification Checklist

Before submitting changes:

1. Run `dotnet build -c Release -warnaserror` and `dotnet test -c Release --no-build --no-restore`.
2. Run the sample apps (`Tomlite.QuickStart`, `Tomlite.Editing`, `Tomlite.FileEditing`) if you changed public APIs or editing/saving behavior.
3. For parser, editing, or rendering changes, run the functional fuzz checks:
   ```sh
   dotnet run -c Release --project tests/Tomlite.Fuzz -- --selftest 200000 24301
   dotnet run -c Release --project tests/Tomlite.Fuzz -- --gentest 32 40503
   dotnet run -c Release --project tests/Tomlite.Fuzz -- --modes
   ```
4. For editing regressions, assert both read-back semantics and preservation of untouched bytes/comments.
5. Keep changes focused and preserve existing public API contracts documented in [docs/API.md](docs/API.md).
