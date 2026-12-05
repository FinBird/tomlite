#!/usr/bin/env python3
"""Generate deterministic UTF-8 TOML benchmark corpora for cross-language runs."""

import argparse
from pathlib import Path


def generate_small_config() -> str:
    lines = [
        "# Deterministic benchmark corpus: small_config.toml (~3 KB)",
        "# Valid TOML 1.0.0 with comments, inline tables, arrays, numbers, datetimes, multiline strings.",
        "",
        "[package]",
        'name = "tomlite-benchmark-service"',
        'version = "0.1.0"',
        'edition = "2024"',
        'license = "Apache-2.0"',
        'description = """',
        "Multi-line service manifest exercising comments, dotted keys,",
        'escaped quotes \\"like this\\", and realistic dependency tables.',
        '"""',
        'authors = ["Alice <alice@example.com>", "Bob <bob@example.com>"]',
        'keywords = ["toml", "parser", "config", "nativeaot", "crosslang"]',
        "publish = false",
        "created_at = 2026-03-15T09:30:45.123456Z",
        "release_date = 2026-12-01",
        "daily_window = 08:15:30",
        "",
        "[package.metadata.limits]",
        "max_connections = 65_536",
        "hex_mask = 0xDEAD_BEEF",
        "octal_mode = 0o755",
        "binary_flags = 0b1010_0101",
        "timeout_secs = 12.5",
        "backoff_factor = 1.75e0",
        "allow_retry = true",
        "",
        "[features]",
        'default = ["http", "metrics", "tls"]',
        'http = ["dep:hyper", "dep:tokio"]',
        'metrics = ["dep:prometheus"]',
        'tls = ["dep:rustls"]',
        'full = ["http", "metrics", "tls", "tracing"]',
        "",
        "[dependencies]",
    ]
    for i in range(40):
        if i % 3 == 0:
            lines.append(
                f'dep_{i:02d} = {{ version = "1.{i % 10}.{i % 5}", features = ["feat_{i % 6}", "opt_{i % 4}"], optional = false }}'
            )
        elif i % 3 == 1:
            lines.append(f'dep_{i:02d} = "0.{i + 1}.0" # pinned minor')
        else:
            lines.append(f'dep_{i:02d} = {{ version = "2.{i % 8}.1", default-features = false }}')
    lines.append("")
    return "\n".join(lines)


def generate_lockfile(package_count: int, label: str) -> str:
    lines = [
        f"# Deterministic lockfile corpus: {label} ({package_count} packages)",
        "version = 4",
        "",
    ]
    for i in range(package_count):
        lines.extend([
            "[[package]]",
            f'name = "pkg-{i:04d}"',
            f'version = "1.{i % 20}.{i % 10}"',
            'source = "registry+https://github.com/rust-lang/crates.io-index"',
            f'checksum = "{i:064x}"',
            "dependencies = [",
            f' "core-{(i + 1) % package_count:04d}",',
            f' "util-{(i + 7) % package_count:04d}",',
            "]",
            "",
        ])
    return "\n".join(lines)


def generate_escaped_strings(entry_count: int = 1650) -> str:
    lines = [
        "# Deterministic escape-heavy corpus",
        "[strings]",
    ]
    for i in range(entry_count):
        lines.append(
            f'item_{i:04d} = "line\\t{i}\\npath=C:\\\\data\\\\dir_{i % 32}\\"quoted\\"\\u0041"'
        )
    lines.append("")
    return "\n".join(lines)


def generate_edit_config() -> str:
    lines = [
        "# edit-config-marker: comment-preserving edit + write corpus (~15 KB)",
        "# Preserving comments and inline formatting is required on lossless edits.",
        "",
        "[app]",
        'name = "Tomlite Gateway"          # service display name',
        'version = "1.0.0"                 # target key edited during benchmark',
        'environment = "production"',
        "workers = 16",
        "",
        "[server]",
        'host = "0.0.0.0"                  # bind address',
        "port = 8080                       # target key edited during benchmark",
        "timeout_ms = 3000",
        'allowed_methods = ["GET", "POST", "PUT"]',
        "",
        "[server.cache]",
        'backend = "redis"',
        "cluster_mode = false              # target key edited during benchmark",
        "ttl_seconds = 300",
        "",
    ]
    for i in range(60):
        lines.extend([
            f"# Service shard {i:02d}",
            f"[services.svc_{i:02d}]",
            f'endpoint = "https://svc-{i:02d}.internal:8443/v1"',
            f"weight = {10 + (i % 90)}",
            f"enabled = {'true' if i % 4 != 0 else 'false'}",
            f'tags = ["zone-{i % 3}", "tier-{(i % 2) + 1}"]',
            "",
        ])
    return "\n".join(lines)


def ensure_corpora(out_dir: Path, force: bool = False, only_edit: bool = False) -> None:
    out_dir.mkdir(parents=True, exist_ok=True)
    builders: dict[str, tuple[callable, tuple]] = {
        "edit_config.toml": (generate_edit_config, ()),
    }
    if not only_edit:
        builders.update({
            "small_config.toml": (generate_small_config, ()),
            "medium_lock.toml": (generate_lockfile, (1860, "medium_lock")),
            "large_lock.toml": (generate_lockfile, (7900, "large_lock")),
            "escaped_strings.toml": (generate_escaped_strings, (1650,)),
        })

    for filename, (fn, fn_args) in builders.items():
        target = out_dir / filename
        if force or not target.exists():
            target.write_bytes(fn(*fn_args).encode("utf-8"))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out-dir", type=Path, required=True)
    parser.add_argument("--force", action="store_true")
    parser.add_argument("--only-edit", action="store_true")
    args = parser.parse_args()
    ensure_corpora(args.out_dir.resolve(), force=args.force, only_edit=args.only_edit)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
