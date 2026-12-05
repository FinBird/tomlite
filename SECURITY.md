# Security Policy

## Supported Versions

Tomlite is currently in pre-1.0 (`0.1.x`) development. Security fixes are applied to the latest state on the main branch.

## Reporting a Vulnerability

Please **do not** open a public GitHub issue for security vulnerabilities.

Instead, report vulnerabilities privately through GitHub Security Advisories on this repository (once hosted) or contact the maintainers directly. Please include:

- A minimal TOML input or reproduction snippet
- Expected vs. actual behavior
- Affected version/commit and runtime environment (.NET SDK / OS / JIT or NativeAOT)

## Threat Model & Resource Limits

Tomlite is designed to parse untrusted configuration files safely under bounded resources configured via `TomlParseOptions`:

- `MaxFileSize` (default: 1 MiB)
- `MaxDepth` (default: 64, hard cap: 512)
- `MaxTokenLength` (default: 256 KiB)
- `MaxNodeCount` (default: 200,000)

Inputs exceeding these bounds throw `TomlResourceLimitException`, and invalid syntax or malformed UTF-8 throws `TomlSyntaxException`. Unhandled crashes, unbounded allocations/stack growth within default bounds, or out-of-bounds panics are treated as bugs.
