#!/usr/bin/env python3
"""Cross-language TOML benchmark orchestrator, SVG generator, and doc/README updater."""

import argparse
import datetime
import hashlib
import html
import importlib.util
import json
import os
import platform
import random
import re
import shutil
import statistics
import subprocess
import sys
import tomllib
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "benchmarks"))
sys.path.insert(0, str(ROOT / "benchmarks" / "crosslang"))
import gen_corpora  # noqa: E402
import compare_mbtoml  # noqa: E402

PARSE_CORPORA = ["small_config", "medium_lock", "large_lock", "escaped_strings"]
START_MARKER = "<!-- BENCHMARK_CROSSLANG_START -->"
END_MARKER = "<!-- BENCHMARK_CROSSLANG_END -->"
HIGHLIGHTS_START = "<!-- BENCHMARK_HIGHLIGHTS_START -->"
HIGHLIGHTS_END = "<!-- BENCHMARK_HIGHLIGHTS_END -->"


def run_cmd(cmd: list[str], cwd: Path = ROOT, timeout: int = 300) -> str:
    proc = subprocess.run(
        cmd,
        cwd=cwd,
        env=os.environ.copy(),
        capture_output=True,
        text=True,
        encoding="utf-8",
        timeout=timeout,
    )
    if proc.returncode != 0:
        raise RuntimeError(
            f"Command failed ({proc.returncode}): {' '.join(cmd)}\nSTDOUT:\n{proc.stdout}\nSTDERR:\n{proc.stderr}"
        )
    return proc.stdout


def detect_cpu() -> str:
    sys_name = platform.system()
    try:
        if sys_name == "Windows":
            out = run_cmd(
                [
                    "powershell",
                    "-NoProfile",
                    "-Command",
                    "(Get-CimInstance Win32_Processor | Select-Object -First 1 -ExpandProperty Name)",
                ]
            ).strip()
            if out:
                return out
        elif sys_name == "Linux":
            for line in Path("/proc/cpuinfo").read_text(encoding="utf-8", errors="ignore").splitlines():
                if line.startswith("model name"):
                    return line.split(":", 1)[1].strip()
        elif sys_name == "Darwin":
            out = run_cmd(["sysctl", "-n", "machdep.cpu.brand_string"]).strip()
            if out:
                return out
    except Exception:
        pass
    return platform.processor() or platform.machine()


def platform_label() -> str:
    sys_name = platform.system()
    arch = platform.machine().lower()
    if arch in ("amd64", "x86_64"):
        arch_label = "x64"
    elif arch in ("arm64", "aarch64"):
        arch_label = "arm64"
    else:
        arch_label = arch
    if sys_name == "Windows":
        return f"Windows ({arch_label})"
    if sys_name == "Darwin":
        return f"macOS ({arch_label})"
    if sys_name == "Linux":
        return f"Linux ({arch_label})"
    return f"{sys_name} ({arch_label})"


def exe_suffix() -> str:
    return ".exe" if platform.system() == "Windows" else ""


def dotnet_rid() -> str:
    sys_name = platform.system()
    arch = platform.machine().lower()
    arch_id = "arm64" if arch in ("arm64", "aarch64") else "x64"
    if sys_name == "Windows":
        return f"win-{arch_id}"
    if sys_name == "Darwin":
        return f"osx-{arch_id}"
    return f"linux-{arch_id}"


def build_runners(args: argparse.Namespace, work_dir: Path) -> tuple[list[tuple[str, str, str, list[str], str, str]], dict]:
    """Return list of (runner_id, language, version, command_prefix, mode_group, track) and env versions."""
    build_dir = work_dir / "build"
    build_dir.mkdir(parents=True, exist_ok=True)
    versions: dict[str, str] = {
        "python": platform.python_version(),
        "tomlkit": "not installed",
    }

    # 1. Tomlite (.NET)
    if args.tomlite_dll:
        tomlite_dll = args.tomlite_dll.resolve()
    else:
        tomlite_art = build_dir / "tomlite"
        run_cmd(
            [
                "dotnet",
                "build",
                str(ROOT / "benchmarks" / "Tomlite.Benchmarks" / "Tomlite.Benchmarks.csproj"),
                "-c",
                "Release",
                "-warnaserror",
                "--artifacts-path",
                str(tomlite_art),
            ]
        )
        tomlite_dll = tomlite_art / "bin" / "Tomlite.Benchmarks" / "release" / "Tomlite.Benchmarks.dll"
        if not tomlite_dll.exists():
            tomlite_dll = tomlite_art / "bin" / "Tomlite.Benchmarks" / "Release" / "Tomlite.Benchmarks.dll"
    versions["dotnet_sdk"] = run_cmd(["dotnet", "--version"]).strip()
    git_sha = run_cmd(["git", "rev-parse", "--short", "HEAD"]).strip()

    tomlite_cmd = ["dotnet", str(tomlite_dll), "--compare-corpus"]
    specs: list[tuple[str, str, str, list[str], str, str]] = [
        ("Tomlite (JIT, Full AST)", f"C# (.NET {versions['dotnet_sdk']})", git_sha, tomlite_cmd, "parse_corpora", "materialize"),
    ]
    if args.include_owned:
        specs.append(
            ("Tomlite (JIT, Full AST, ParseOwned)", f"C# (.NET {versions['dotnet_sdk']})", f"{git_sha} (internal)", tomlite_cmd, "parse_corpora", "materialize-owned")
        )
    specs.extend([
        ("Tomlite (JIT, Index Parse)", f"C# (.NET {versions['dotnet_sdk']})", f"{git_sha} (lazy scalars)", tomlite_cmd, "parse_corpora", "parse"),
        ("Tomlite (JIT, Preserve Output)", f"C# (.NET {versions['dotnet_sdk']})", f"{git_sha} (source-span)", tomlite_cmd, "parse_corpora", "lossless"),
        ("Tomlite (JIT, `TomlEdit` + `Preserve`)", f"C# (.NET {versions['dotnet_sdk']})", f"{git_sha} (lossless)", tomlite_cmd, "edit", "edit-write"),
        ("Tomlite (JIT, `EditTo` Stream)", f"C# (.NET {versions['dotnet_sdk']})", f"{git_sha} (patch-only UTF-8)", tomlite_cmd, "edit", "edit-stream"),
    ])

    if args.aot or args.aot_exe:
        if args.aot_exe:
            aot_bin = args.aot_exe.resolve()
        else:
            aot_out = build_dir / "aot-probe"
            run_cmd(
                [
                    "dotnet",
                    "publish",
                    str(ROOT / "benchmarks" / "Tomlite.CorpusProbe" / "Tomlite.CorpusProbe.csproj"),
                    "-c",
                    "Release",
                    "-r",
                    dotnet_rid(),
                    "-o",
                    str(aot_out),
                ]
            )
            aot_bin = aot_out / f"Tomlite.CorpusProbe{exe_suffix()}"
        aot_cmd = [str(aot_bin), "--compare-corpus"]
        specs.append(
            ("Tomlite (NativeAOT, Full AST)", "C# (NativeAOT)", git_sha, aot_cmd, "parse_corpora", "materialize")
        )
        if args.include_owned:
            specs.append(
                ("Tomlite (NativeAOT, Full AST, ParseOwned)", "C# (NativeAOT)", f"{git_sha} (internal)", aot_cmd, "parse_corpora", "materialize-owned")
            )
        specs.extend([
            ("Tomlite (NativeAOT, Index Parse)", "C# (NativeAOT)", f"{git_sha} (lazy scalars)", aot_cmd, "parse_corpora", "parse"),
            ("Tomlite (NativeAOT, Preserve Output)", "C# (NativeAOT)", f"{git_sha} (source-span)", aot_cmd, "parse_corpora", "lossless"),
            ("Tomlite (NativeAOT, `TomlEdit` + `Preserve`)", "C# (NativeAOT)", f"{git_sha} (lossless)", aot_cmd, "edit", "edit-write"),
            ("Tomlite (NativeAOT, `EditTo` Stream)", "C# (NativeAOT)", f"{git_sha} (patch-only UTF-8)", aot_cmd, "edit", "edit-stream"),
        ])

    # 2. Rust (toml + toml_edit)
    if not args.no_rust and shutil.which("cargo"):
        versions["rustc"] = run_cmd(["rustc", "--version"]).strip()
        rust_manifest = ROOT / "benchmarks" / "crosslang" / "rust" / "Cargo.toml"
        run_cmd(["cargo", "build", "--release", "--manifest-path", str(rust_manifest)])
        rust_bin = ROOT / "benchmarks" / "crosslang" / "rust" / "target" / "release" / f"tomlite_crosslang_rust{exe_suffix()}"
        if rust_bin.exists():
            specs.extend([
                ("Rust `toml`", f"Rust ({versions['rustc'].split()[1]})", "1.2.3", [str(rust_bin)], "parse_corpora", "parse"),
                ("Rust `toml_edit` (CST)", f"Rust ({versions['rustc'].split()[1]})", "0.25.21", [str(rust_bin)], "parse_corpora", "lossless"),
                ("Rust `toml_edit` (In-Place)", f"Rust ({versions['rustc'].split()[1]})", "0.25.21 (lossless)", [str(rust_bin)], "edit", "edit-write"),
            ])

    # 3. Go (go-toml/v2)
    if not args.no_go and shutil.which("go"):
        versions["go"] = run_cmd(["go", "version"]).strip()
        go_bin = build_dir / f"tomlite_crosslang_go{exe_suffix()}"
        run_cmd(
            [
                "go",
                "build",
                "-C",
                str(ROOT / "benchmarks" / "crosslang" / "go"),
                "-trimpath",
                "-o",
                str(go_bin),
                ".",
            ]
        )
        go_ver = versions["go"].split()[2].removeprefix("go")
        specs.extend([
            ("Go `go-toml/v2`", f"Go ({go_ver})", "v2.4.3", [str(go_bin)], "parse_corpora", "parse"),
            ("Go `go-toml/v2` (Marshal)", f"Go ({go_ver})", "v2.4.3 (lossy)", [str(go_bin)], "edit", "edit-write"),
        ])

    # 4. Python (stdlib tomllib + optional tomlkit)
    if not args.no_python:
        py_runner = ROOT / "benchmarks" / "crosslang" / "python" / "bench.py"
        py_cmd = [sys.executable, "-I", str(py_runner)]
        specs.append(
            ("Python `tomllib`", f"Python {versions['python']}", "stdlib", py_cmd, "parse_corpora", "parse")
        )
        if importlib.util.find_spec("tomlkit") is not None:
            import tomlkit  # type: ignore

            tk_ver = getattr(tomlkit, "__version__", "unknown")
            versions["tomlkit"] = tk_ver
            specs.append(("Python `tomlkit`", f"Python {versions['python']}", tk_ver, py_cmd, "parse_corpora", "lossless"))
            specs.append(("Python `tomlkit` (In-Place)", f"Python {versions['python']}", f"{tk_ver} (lossless)", py_cmd, "edit", "edit-write"))

    # 5. Optional MoonBit (mbtoml)
    if args.moon_native and args.moon_native.exists():
        moon_native_cmd = [str(args.moon_native.resolve())]
        specs.extend([
            ("MoonBit `mbtoml` Native", "MoonBit", "0.1.1", moon_native_cmd, "parse_corpora", "parse"),
            ("MoonBit `mbtoml` Native (CST)", "MoonBit", "0.1.1 (CST)", moon_native_cmd, "parse_corpora", "lossless"),
        ])
    if args.moon_wasm and args.moonrun and args.moon_wasm.exists() and args.moonrun.exists():
        moon_wasm_cmd = [str(args.moonrun.resolve()), str(args.moon_wasm.resolve()), "--"]
        specs.extend([
            ("MoonBit `mbtoml` Wasm", "MoonBit (Wasm)", "0.1.1", moon_wasm_cmd, "parse_corpora", "parse"),
            ("MoonBit `mbtoml` Wasm (CST)", "MoonBit (Wasm)", "0.1.1 (CST)", moon_wasm_cmd, "parse_corpora", "lossless"),
        ])

    return specs, versions


def verify_tomlite_against_python(tomlite_cmd: list[str], corpus_dir: Path) -> dict[str, dict]:
    manifests: dict[str, dict] = {}
    for name in PARSE_CORPORA:
        path = (corpus_dir / f"{name}.toml").resolve()
        raw = path.read_bytes()
        digest = hashlib.sha256(raw).hexdigest()
        tagged = json.loads(run_cmd([*tomlite_cmd, "verify", str(path)]))
        compare_mbtoml.compare_values(compare_mbtoml.decode_tagged(tagged), tomllib.loads(raw.decode("utf-8")))
        manifests[name] = {"bytes": len(raw), "sha256": digest}
        print(f"Verified exact TOML semantics vs Python tomllib: {name} ({len(raw):,} B)", flush=True)
    edit_path = (corpus_dir / "edit_config.toml").resolve()
    edit_raw = edit_path.read_bytes()
    manifests["edit_config"] = {"bytes": len(edit_raw), "sha256": hashlib.sha256(edit_raw).hexdigest()}
    return manifests


def summarize_results(rows: list[dict], specs: list[tuple[str, str, str, list[str], str, str]], env: dict) -> dict:
    grouped: dict[tuple[str, str, str], list[dict]] = {}
    for row in rows:
        key = (row["runner_id"], row["track"], row["workload"])
        grouped.setdefault(key, []).append(row)

    entries = []
    seen = set()
    for runner_id, language, version, _, group, track in specs:
        if (runner_id, track) in seen:
            continue
        seen.add((runner_id, track))
        workloads = PARSE_CORPORA if group == "parse_corpora" else ["edit_config"]
        metrics = {}
        for wl in workloads:
            samples = grouped.get((runner_id, track, wl), [])
            if samples:
                allocs = [s["allocated_bytes_per_op"] for s in samples if "allocated_bytes_per_op" in s]
                us_values = [s.get("median_us", s["mean_us"]) for s in samples]
                min_values = [s["min_us"] for s in samples if "min_us" in s]
                p90_values = [s["p90_us"] for s in samples if "p90_us" in s]
                metrics[wl] = {
                    "median_mb_s": round(statistics.median(s["throughput_mb_s"] for s in samples), 2),
                    "mean_mb_s": round(statistics.mean(s["throughput_mb_s"] for s in samples), 2),
                    "median_us": round(statistics.median(us_values), 2),
                    "min_us": round(min(min_values), 2) if min_values else None,
                    "p90_us": round(statistics.median(p90_values), 2) if p90_values else None,
                    "bytes": samples[0]["bytes"],
                    "alloc_kb": round(statistics.mean(allocs) / 1024.0, 1) if allocs else None,
                    "is_aot": samples[0].get("is_aot"),
                    "process_architecture": samples[0].get("architecture"),
                }
        entries.append({
            "runner_id": runner_id,
            "language": language,
            "version": version,
            "group": group,
            "track": track,
            "metrics": metrics,
        })

    return {
        "environment": env,
        "entries": entries,
    }


def render_platform_block(summary: dict) -> str:
    env = summary["environment"]
    proc_arch = env.get("process_architecture", env.get("architecture", ""))
    lines = [
        f"#### {env['platform']} — `{env['cpu']}`",
        "",
        f"> Runtime / Toolchains: `.NET {env['versions']['dotnet_sdk']}` (`{proc_arch}`) · Commit `{env['tomlite_commit']}` · `{env['repeats']}` interleaved repeats/case · Convergent warmup + GC isolation · Metrics use per-run **median** latency / **MB/s** (higher is better).",
        "",
        "**1. Full AST Parse & Index vs. Materialization (MB/s)**",
        "",
        "| Implementation | Language | Version | `small_config` | `medium_lock` | `large_lock` | `escaped_strings` |",
        "|---|---|---|---:|---:|---:|---:|",
    ]

    parse_entries = [
        e for e in summary["entries"]
        if e["group"] == "parse_corpora" and e["track"] != "lossless"
    ]
    for e in parse_entries:
        m = e["metrics"]
        vals = [f"{m[w]['median_mb_s']:.1f}" if w in m else "—" for w in PARSE_CORPORA]
        name = f"**{e['runner_id']}**" if "Full AST)" in e["runner_id"] else e["runner_id"]
        lines.append(f"| {name} | {e['language']} | `{e['version']}` | " + " | ".join(vals) + " |")

    lines.extend([
        "",
        "**2. Unmodified Lossless Parse + Output (`Preserve` Source-Span vs. Full CST Re-Render, MB/s)**",
        "",
        "| Implementation | Language | Version | `small_config` | `medium_lock` | `large_lock` | `escaped_strings` |",
        "|---|---|---|---:|---:|---:|---:|",
    ])
    lossless_entries = [e for e in summary["entries"] if e["group"] == "parse_corpora" and e["track"] == "lossless"]
    for e in lossless_entries:
        m = e["metrics"]
        vals = [f"{m[w]['median_mb_s']:.1f}" if w in m else "—" for w in PARSE_CORPORA]
        name = f"**{e['runner_id']}**" if e["runner_id"].startswith("Tomlite") else e["runner_id"]
        lines.append(f"| {name} | {e['language']} | `{e['version']}` | " + " | ".join(vals) + " |")

    edit_entries = [e for e in summary["entries"] if e["group"] == "edit"]
    if edit_entries:
        lines.extend([
            "",
            "**3. In-Place Edit + Write (`edit_config.toml` ~8.9 KB, 3 Key Updates + Output)**",
            "",
            "| Implementation | Language | Version / Semantics | Throughput (MB/s) | Median (P90) Latency |",
            "|---|---|---|---:|---:|",
        ])
        for e in edit_entries:
            m = e["metrics"].get("edit_config")
            if not m:
                continue
            name = f"**{e['runner_id']}**" if e["runner_id"].startswith("Tomlite") else e["runner_id"]
            lat = f"{m['median_us']:.1f} μs"
            if m.get("p90_us") is not None:
                lat += f" ({m['p90_us']:.1f} μs)"
            lines.append(
                f"| {name} | {e['language']} | `{e['version']}` | {m['median_mb_s']:.1f} | {lat} |"
            )

    lines.append("")
    return "\n".join(lines)


def _split_platform_blocks(inner_markdown: str) -> list[tuple[str, str]]:
    """Parses '#### <Platform Label> — ...' sections inside BENCHMARK_CROSSLANG markers."""
    parts = re.split(r"(?=^#### )", inner_markdown.strip(), flags=re.MULTILINE)
    blocks: list[tuple[str, str]] = []
    for p in parts:
        p = p.strip()
        if not p.startswith("#### "):
            continue
        first_line = p.splitlines()[0]
        plat = first_line[5:].split(" — ", 1)[0].strip()
        blocks.append((plat, p + "\n"))
    return blocks


def update_crosslang_markdown(target_path: Path, summaries: list[dict], heading_level: str = "###") -> None:
    content = target_path.read_text(encoding="utf-8")
    if START_MARKER not in content or END_MARKER not in content:
        raise ValueError(f"Missing markers {START_MARKER} / {END_MARKER} in {target_path}")

    before = content.split(START_MARKER, 1)[0]
    mid = content.split(START_MARKER, 1)[1].split(END_MARKER, 1)[0]
    after = content.split(END_MARKER, 1)[1]

    by_platform = dict(_split_platform_blocks(mid))
    for s in summaries:
        plat = s["environment"]["platform"]
        by_platform[plat] = render_platform_block(s)

    blocks = [
        START_MARKER,
        "",
        f"{heading_level} Cross-Language TOML Benchmarks (Parse, Lossless Render, & Edit+Write)",
        "",
        "Measured via [benchmarks/run_crosslang_bench.py](../benchmarks/run_crosslang_bench.py) across deterministic corpora in randomized interleaved child processes (semantic equivalence against Python `tomllib` verified before timing).",
        "",
        "- **Methodology boundary**: `Tomlite (Full AST)` materializes a complete `Dictionary<string, object>`/`List<object>` tree decoding every key and scalar; `Tomlite (Index Parse)` parses UTF-8 and builds node indexes with lazy scalar decoding; `Tomlite (Preserve Output)` emits preserved UTF-8 source spans (`Preserve`), while `EditTo` streams validated patches directly into an `IBufferWriter<byte>` without a second full document re-parse.",
        "",
    ]
    for plat in sorted(by_platform):
        blocks.append(by_platform[plat].rstrip())
        blocks.append("")
    blocks.append(END_MARKER)

    new_content = before + "\n".join(blocks) + after
    target_path.write_text(new_content, encoding="utf-8", newline="\n")


def update_readme_highlights(readme_path: Path, summaries: list[dict]) -> None:
    content = readme_path.read_text(encoding="utf-8")
    if HIGHLIGHTS_START not in content or HIGHLIGHTS_END not in content:
        return

    primary = next(
        (s for s in summaries if "Windows" in s["environment"]["platform"]),
        summaries[0],
    )
    env = primary["environment"]
    entries = {(e["runner_id"], e["track"]): e for e in primary["entries"]}

    def metric(rid: str, track: str, wl: str, field: str = "median_mb_s") -> str:
        e = entries.get((rid, track))
        if not e or wl not in e["metrics"]:
            return "—"
        val = e["metrics"][wl].get(field)
        return f"{val:.1f}" if val is not None else "—"

    rows = [
        ("Tomlite (JIT, Index Parse)", "parse", "Index Parse (lazy scalars)"),
        ("Tomlite (JIT, Full AST)", "materialize", "Full AST materialize"),
        ("Tomlite (NativeAOT, Full AST)", "materialize", "NativeAOT Full AST"),
        ("Tomlite (JIT, Preserve Output)", "lossless", "Lossless render (Preserve)"),
        ("Rust `toml`", "parse", "Full deserialize (`1.2.3`)"),
        ("Go `go-toml/v2`", "parse", "Map unmarshal (`v2.4.3`)"),
        ("Python `tomllib`", "parse", "Stdlib parser"),
    ]

    lines = [
        HIGHLIGHTS_START,
        "",
        f"> **Cross-Language Snapshot** (`{env['platform']}` · `{env['cpu']}` · Commit `{env['tomlite_commit']}` · Median **MB/s**, higher is better):",
        "",
        "| Implementation | Mode | `small_config` | `large_lock` | `escaped_strings` | `edit_config` (μs) |",
        "|---|---|---:|---:|---:|---:|",
    ]
    for rid, track, label in rows:
        if (rid, track) not in entries:
            continue
        edit_us = "—"
        if rid == "Tomlite (JIT, Index Parse)":
            edit_us = metric("Tomlite (JIT, `EditTo` Stream)", "edit-stream", "edit_config", "median_us")
        elif rid == "Tomlite (JIT, Preserve Output)":
            edit_us = metric("Tomlite (JIT, `TomlEdit` + `Preserve`)", "edit-write", "edit_config", "median_us")
        elif rid == "Tomlite (NativeAOT, Full AST)":
            edit_us = metric("Tomlite (NativeAOT, `TomlEdit` + `Preserve`)", "edit-write", "edit_config", "median_us")
        elif rid == "Go `go-toml/v2`":
            edit_us = metric("Go `go-toml/v2` (Marshal)", "edit-write", "edit_config", "median_us")
        elif rid == "Rust `toml`":
            edit_us = metric("Rust `toml_edit` (In-Place)", "edit-write", "edit_config", "median_us")
        lines.append(
            f"| {rid} | {label} | {metric(rid, track, 'small_config')} | {metric(rid, track, 'large_lock')} | {metric(rid, track, 'escaped_strings')} | {edit_us} |"
        )
    lines.extend(["", HIGHLIGHTS_END])

    before = content.split(HIGHLIGHTS_START, 1)[0]
    after = content.split(HIGHLIGHTS_END, 1)[1]
    readme_path.write_text(before + "\n".join(lines) + after, encoding="utf-8", newline="\n")


def _svg_bar_panel(
    title: str,
    rows: list[tuple[str, float, str, bool]],
    y_start: int,
    unit: str,
    max_val: float,
    bar_x: int = 290,
    max_bar_w: int = 330,
) -> tuple[list[str], int]:
    out = [
        f'  <text x="24" y="{y_start}" font-family="-apple-system,BlinkMacSystemFont,\'Segoe UI\',Roboto,sans-serif" font-size="13" font-weight="700" fill="#1e293b">{html.escape(title)}</text>'
    ]
    y = y_start + 30
    scale = max_bar_w / max(max_val, 1e-6)
    for label, val, note, is_tomlite in rows:
        w = max(8, int(round(val * scale)))
        fill = "#2563eb" if is_tomlite else "#94a3b8"
        lbl_weight = "700" if is_tomlite else "500"
        lbl_fill = "#0f172a" if is_tomlite else "#334155"
        val_fill = "#1d4ed8" if is_tomlite else "#475569"
        suffix = f" {unit}" + (f" ({note})" if note else "")
        out.append(f'  <text x="24" y="{y}" font-family="-apple-system,BlinkMacSystemFont,\'Segoe UI\',Roboto,sans-serif" font-size="12.5" font-weight="{lbl_weight}" fill="{lbl_fill}">{html.escape(label)}</text>')
        out.append(f'  <rect x="{bar_x}" y="{y - 14}" width="{w}" height="18" rx="4" fill="{fill}" />')
        out.append(f'  <text x="{bar_x + w + 10}" y="{y}" font-family="-apple-system,BlinkMacSystemFont,\'Segoe UI\',Roboto,sans-serif" font-size="12" font-weight="{lbl_weight}" fill="{val_fill}">{val:.1f}{html.escape(suffix)}</text>')
        y += 28
    return out, y


def generate_charts(summaries: list[dict], assets_dir: Path) -> None:
    assets_dir.mkdir(parents=True, exist_ok=True)
    primary = next(
        (s for s in summaries if "Windows" in s["environment"]["platform"]),
        summaries[0],
    )
    env = primary["environment"]
    entries = primary["entries"]

    def collect(group: str, track_filter, wl: str, field: str = "median_mb_s", exclude_substr: str = "ParseOwned") -> list[tuple[str, float, str, bool]]:
        res = []
        for e in entries:
            if e["group"] != group or not track_filter(e["track"]):
                continue
            if exclude_substr and exclude_substr in e["runner_id"]:
                continue
            m = e["metrics"].get(wl)
            if not m or m.get(field) is None:
                continue
            rid = e["runner_id"].replace("`", "")
            note = "lazy" if e["track"] == "parse" and e["runner_id"].startswith("Tomlite") else ""
            if "EditTo" in rid:
                note = "stream UTF-8"
            res.append((rid, float(m[field]), note, e["runner_id"].startswith("Tomlite")))
        return res

    # Chart 1: crosslang-parse.svg
    large_rows = collect("parse_corpora", lambda t: t != "lossless", "large_lock", "median_mb_s")
    escaped_rows = collect("parse_corpora", lambda t: t != "lossless", "escaped_strings", "median_mb_s")
    max_parse = max([r[1] for r in large_rows + escaped_rows] or [100.0])

    body1: list[str] = [
        f'  <text x="24" y="34" font-family="-apple-system,BlinkMacSystemFont,\'Segoe UI\',Roboto,sans-serif" font-size="16" font-weight="700" fill="#0f172a">Cross-Language Parse Throughput — {html.escape(env["platform"])}</text>',
        f'  <text x="24" y="54" font-family="-apple-system,BlinkMacSystemFont,\'Segoe UI\',Roboto,sans-serif" font-size="12" fill="#64748b">{html.escape(env["cpu"])} · Commit {html.escape(env["tomlite_commit"])} · Median MB/s (higher is better)</text>',
    ]
    p1, y = _svg_bar_panel("A. Large Lockfile Parse (large_lock.toml)", large_rows, 84, "MB/s", max_parse)
    body1.extend(p1)
    body1.append(f'  <line x1="24" y1="{y}" x2="756" y2="{y}" stroke="#e2e8f0" stroke-width="1" />')
    p2, y = _svg_bar_panel("B. Escaped Strings Parse (escaped_strings.toml)", escaped_rows, y + 26, "MB/s", max_parse)
    body1.extend(p2)
    h1 = y + 16
    svg1 = (
        f'<svg xmlns="http://www.w3.org/2000/svg" width="780" height="{h1}" viewBox="0 0 780 {h1}" role="img" aria-label="Cross-language TOML parse throughput">\n'
        f'  <rect x="0.5" y="0.5" width="779" height="{h1 - 1}" rx="10" fill="#ffffff" stroke="#e2e8f0" />\n'
        + "\n".join(body1)
        + "\n</svg>\n"
    )
    (assets_dir / "crosslang-parse.svg").write_text(svg1, encoding="utf-8", newline="\n")

    # Chart 2: crosslang-edit-lossless.svg
    lossless_rows = collect("parse_corpora", lambda t: t == "lossless", "escaped_strings", "median_mb_s")
    edit_rows = [r for r in collect("edit", lambda _: True, "edit_config", "median_us") if "Python" not in r[0]]
    max_lossless = max([r[1] for r in lossless_rows] or [100.0])
    max_edit = max([r[1] for r in edit_rows] or [100.0])

    body2: list[str] = [
        f'  <text x="24" y="34" font-family="-apple-system,BlinkMacSystemFont,\'Segoe UI\',Roboto,sans-serif" font-size="16" font-weight="700" fill="#0f172a">Lossless Round-Trip &amp; In-Place Edit — {html.escape(env["platform"])}</text>',
        f'  <text x="24" y="54" font-family="-apple-system,BlinkMacSystemFont,\'Segoe UI\',Roboto,sans-serif" font-size="12" fill="#64748b">{html.escape(env["cpu"])} · Python tomlkit (~10,000+ us on edit_config) omitted from bar scale</text>',
    ]
    p3, y2 = _svg_bar_panel("A. Unmodified Lossless Parse + Output (escaped_strings, MB/s, higher is better)", lossless_rows, 84, "MB/s", max_lossless)
    body2.extend(p3)
    body2.append(f'  <line x1="24" y1="{y2}" x2="756" y2="{y2}" stroke="#e2e8f0" stroke-width="1" />')
    p4, y2 = _svg_bar_panel("B. In-Place Edit + Write Latency (edit_config.toml, median us, lower is better)", edit_rows, y2 + 26, "us", max_edit)
    body2.extend(p4)
    h2 = y2 + 16
    svg2 = (
        f'<svg xmlns="http://www.w3.org/2000/svg" width="780" height="{h2}" viewBox="0 0 780 {h2}" role="img" aria-label="Cross-language TOML lossless and edit latency">\n'
        f'  <rect x="0.5" y="0.5" width="779" height="{h2 - 1}" rx="10" fill="#ffffff" stroke="#e2e8f0" />\n'
        + "\n".join(body2)
        + "\n</svg>\n"
    )
    (assets_dir / "crosslang-edit-lossless.svg").write_text(svg2, encoding="utf-8", newline="\n")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--corpus-dir", type=Path, help="Optional existing corpus dir; generates missing corpora automatically")
    parser.add_argument("--tomlite-dll", type=Path, help="Optional prebuilt Tomlite.Benchmarks.dll")
    parser.add_argument("--aot", action="store_true", help="Also publish and benchmark NativeAOT Tomlite.CorpusProbe")
    parser.add_argument("--aot-exe", type=Path, help="Optional prebuilt Tomlite.CorpusProbe NativeAOT executable")
    parser.add_argument("--include-owned", action="store_true", help="Include internal ParseOwned tracks")
    parser.add_argument("--moon-native", type=Path)
    parser.add_argument("--moon-wasm", type=Path)
    parser.add_argument("--moonrun", type=Path)
    parser.add_argument("--no-rust", action="store_true")
    parser.add_argument("--no-go", action="store_true")
    parser.add_argument("--no-python", action="store_true")
    parser.add_argument("--repeats", type=int, default=3)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--merge-artifacts", type=Path, help="Directory tree containing platform summary.json files to merge")
    parser.add_argument("--update-readme", type=Path, help="README.md path to update compact benchmark highlights")
    parser.add_argument("--update-benchmarks-doc", type=Path, help="docs/BENCHMARKS.md path to update cross-language benchmark tables")
    parser.add_argument("--update-charts", type=Path, help="Directory to write generated SVG charts (crosslang-parse.svg, crosslang-edit-lossless.svg)")
    args = parser.parse_args()

    if args.merge_artifacts:
        summary_files = sorted(args.merge_artifacts.rglob("summary.json"))
        if not summary_files:
            raise ValueError(f"No summary.json found under {args.merge_artifacts}")
        summaries = [json.loads(p.read_text(encoding="utf-8")) for p in summary_files]
        if args.update_benchmarks_doc:
            update_crosslang_markdown(args.update_benchmarks_doc.resolve(), summaries)
            print(f"Updated {args.update_benchmarks_doc} from {len(summaries)} platform summaries.")
        if args.update_charts:
            generate_charts(summaries, args.update_charts.resolve())
            print(f"Generated SVG charts in {args.update_charts}.")
        if args.update_readme:
            update_readme_highlights(args.update_readme.resolve(), summaries)
            print(f"Updated {args.update_readme} highlights from {len(summaries)} platform summaries.")
        return 0

    if not args.output:
        parser.error("--output is required unless --merge-artifacts is specified")

    out_dir = args.output.resolve()
    out_dir.mkdir(parents=True, exist_ok=True)

    if args.corpus_dir:
        corpus_dir = args.corpus_dir.resolve()
        gen_corpora.ensure_corpora(corpus_dir, force=False, only_edit=True)
        for req in PARSE_CORPORA:
            if not (corpus_dir / f"{req}.toml").exists():
                gen_corpora.ensure_corpora(corpus_dir, force=False, only_edit=False)
                break
    else:
        corpus_dir = out_dir / "corpora"
        gen_corpora.ensure_corpora(corpus_dir, force=False, only_edit=False)

    specs, versions = build_runners(args, out_dir)
    tomlite_cmd = specs[0][3]
    manifests = verify_tomlite_against_python(tomlite_cmd, corpus_dir)
    probe_sample = json.loads(run_cmd([*tomlite_cmd, "parse", str((corpus_dir / "small_config.toml").resolve())]))

    env_meta = {
        "platform": platform_label(),
        "os": platform.platform(),
        "architecture": platform.machine(),
        "process_architecture": probe_sample.get("architecture", platform.machine()),
        "cpu": detect_cpu(),
        "tomlite_commit": run_cmd(["git", "rev-parse", "--short", "HEAD"]).strip(),
        "utc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
        "repeats": args.repeats,
        "versions": versions,
        "corpora": manifests,
    }
    (out_dir / "environment.json").write_text(json.dumps(env_meta, indent=2), encoding="utf-8")

    rng = random.Random(20261206)
    rows: list[dict] = []
    for rep in range(args.repeats):
        jobs: list[tuple[str, str, str, str, list[str]]] = []
        for runner_id, _lang, _ver, cmd, group, track in specs:
            workloads = PARSE_CORPORA if group == "parse_corpora" else ["edit_config"]
            for wl in workloads:
                jobs.append((wl, runner_id, track, group, cmd))
        rng.shuffle(jobs)
        for wl, runner_id, track, _group, cmd in jobs:
            path = str((corpus_dir / f"{wl}.toml").resolve())
            raw_json = run_cmd([*cmd, track, path])
            res = json.loads(raw_json)
            row = {"repeat": rep + 1, "workload": wl, "runner_id": runner_id, **res}
            rows.append(row)
            print(f"[{rep + 1}/{args.repeats}] {wl:16s} | {runner_id:42s} | {track:15s} | {res['throughput_mb_s']:8.2f} MB/s", flush=True)

    (out_dir / "results.json").write_text(json.dumps(rows, indent=2), encoding="utf-8")
    summary = summarize_results(rows, specs, env_meta)
    (out_dir / "summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")

    if args.update_benchmarks_doc:
        update_crosslang_markdown(args.update_benchmarks_doc.resolve(), [summary])
        print(f"Updated {args.update_benchmarks_doc} with {env_meta['platform']} results.")
    if args.update_charts:
        generate_charts([summary], args.update_charts.resolve())
        print(f"Generated SVG charts in {args.update_charts}.")
    if args.update_readme:
        update_readme_highlights(args.update_readme.resolve(), [summary])
        print(f"Updated {args.update_readme} highlights.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
