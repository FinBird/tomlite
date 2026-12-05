#!/usr/bin/env python3
"""Cross-language TOML benchmark orchestrator and README table updater."""

import argparse
import datetime
import hashlib
import importlib.util
import json
import os
import platform
import random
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
        ("Tomlite (Full AST)", f"C# (.NET {versions['dotnet_sdk']})", git_sha, tomlite_cmd, "parse_corpora", "materialize"),
        ("Tomlite (Full AST, ParseOwned)", f"C# (.NET {versions['dotnet_sdk']})", f"{git_sha} (internal)", tomlite_cmd, "parse_corpora", "materialize-owned"),
        ("Tomlite (Index Parse)", f"C# (.NET {versions['dotnet_sdk']})", f"{git_sha} (lazy scalars)", tomlite_cmd, "parse_corpora", "parse"),
        ("Tomlite (Preserve Output)", f"C# (.NET {versions['dotnet_sdk']})", f"{git_sha} (source-span)", tomlite_cmd, "parse_corpora", "lossless"),
        ("Tomlite (`TomlEdit` + `Preserve`)", f"C# (.NET {versions['dotnet_sdk']})", f"{git_sha} (lossless)", tomlite_cmd, "edit", "edit-write"),
    ]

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
                metrics[wl] = {
                    "median_mb_s": round(statistics.median(s["throughput_mb_s"] for s in samples), 2),
                    "mean_mb_s": round(statistics.mean(s["throughput_mb_s"] for s in samples), 2),
                    "median_us": round(statistics.median(s["mean_us"] for s in samples), 2),
                    "bytes": samples[0]["bytes"],
                    "alloc_kb": round(statistics.mean(allocs) / 1024.0, 1) if allocs else None,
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
    lines = [
        f"#### {env['platform']} — `{env['cpu']}`",
        "",
        f"> Runtime / Toolchains: `.NET {env['versions']['dotnet_sdk']}` · Commit `{env['tomlite_commit']}` · `{env['repeats']}` interleaved repeats/case · Metrics are median **MB/s** (higher is better).",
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
        name = f"**{e['runner_id']}**" if e["runner_id"] == "Tomlite (Full AST)" else e["runner_id"]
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
            "| Implementation | Language | Version / Semantics | Throughput (MB/s) | Median Latency |",
            "|---|---|---|---:|---:|",
        ])
        for e in edit_entries:
            m = e["metrics"].get("edit_config")
            if not m:
                continue
            name = f"**{e['runner_id']}**" if e["runner_id"].startswith("Tomlite") else e["runner_id"]
            lines.append(
                f"| {name} | {e['language']} | `{e['version']}` | {m['median_mb_s']:.1f} | {m['median_us']:.1f} μs |"
            )

    lines.append("")
    return "\n".join(lines)


def update_readme_file(readme_path: Path, summaries: list[dict]) -> None:
    content = readme_path.read_text(encoding="utf-8")
    if START_MARKER not in content or END_MARKER not in content:
        raise ValueError(f"Missing markers {START_MARKER} / {END_MARKER} in {readme_path}")

    blocks = [
        START_MARKER,
        "",
        "### Cross-Language TOML Benchmarks (Parse, Lossless Render, & Edit+Write)",
        "",
        "Measured via [run_crosslang_bench.py](benchmarks/run_crosslang_bench.py) across deterministic corpora in randomized interleaved child processes (semantic equivalence against Python `tomllib` verified before timing).",
        "",
        "- **Methodology boundary**: `Tomlite (Full AST)` materializes a complete `Dictionary<string, object>`/`List<object>` tree decoding every key and scalar; `Tomlite (Index Parse)` parses UTF-8 and builds node indexes with lazy scalar decoding; `Tomlite (Preserve Output)` emits preserved UTF-8 source spans (`Preserve`) rather than rebuilding/re-rendering a full CST like Rust `toml_edit` or MoonBit `mbtoml`.",
        "",
    ]
    for s in sorted(summaries, key=lambda x: x["environment"]["platform"]):
        blocks.append(render_platform_block(s))
    blocks.append(END_MARKER)

    before = content.split(START_MARKER, 1)[0]
    after = content.split(END_MARKER, 1)[1]
    new_content = before + "\n".join(blocks) + after
    readme_path.write_text(new_content, encoding="utf-8", newline="\n")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--corpus-dir", type=Path, help="Optional existing corpus dir; generates missing corpora automatically")
    parser.add_argument("--tomlite-dll", type=Path, help="Optional prebuilt Tomlite.Benchmarks.dll")
    parser.add_argument("--moon-native", type=Path)
    parser.add_argument("--moon-wasm", type=Path)
    parser.add_argument("--moonrun", type=Path)
    parser.add_argument("--no-rust", action="store_true")
    parser.add_argument("--no-go", action="store_true")
    parser.add_argument("--no-python", action="store_true")
    parser.add_argument("--repeats", type=int, default=3)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--merge-artifacts", type=Path, help="Directory tree containing platform summary.json files to merge")
    parser.add_argument("--update-readme", type=Path, help="README.md path to update between marker comments")
    args = parser.parse_args()

    if args.merge_artifacts:
        summary_files = sorted(args.merge_artifacts.rglob("summary.json"))
        if not summary_files:
            raise ValueError(f"No summary.json found under {args.merge_artifacts}")
        summaries = [json.loads(p.read_text(encoding="utf-8")) for p in summary_files]
        if args.update_readme:
            update_readme_file(args.update_readme.resolve(), summaries)
            print(f"Updated {args.update_readme} from {len(summaries)} platform summaries.")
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

    env_meta = {
        "platform": platform_label(),
        "os": platform.platform(),
        "architecture": platform.machine(),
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
            print(f"[{rep + 1}/{args.repeats}] {wl:16s} | {runner_id:34s} | {track:17s} | {res['throughput_mb_s']:8.2f} MB/s", flush=True)

    (out_dir / "results.json").write_text(json.dumps(rows, indent=2), encoding="utf-8")
    summary = summarize_results(rows, specs, env_meta)
    (out_dir / "summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")

    if args.update_readme:
        update_readme_file(args.update_readme.resolve(), [summary])
        print(f"Updated {args.update_readme} with {env_meta['platform']} results.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
