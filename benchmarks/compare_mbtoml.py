#!/usr/bin/env python3
"""Compare prebuilt runners on mbtoml's pinned, hash-checked UTF-8 corpora."""

import argparse
import datetime
import hashlib
import json
import math
import os
from pathlib import Path
import platform
import random
import statistics
import subprocess
import sys
import tomllib

ROOT = Path(__file__).resolve().parents[1]
UPSTREAM_COMMIT = "8673d5261e4a33dd331c1e820e1d7a56e1d3b4f7"
CORPORA = {
    "small_config": (3113, "fd9f573a934be751cee40b7c680f1e992fe265d17c9cca8c11392817c63d5688", "rk=7,n=173,k=129,t=33,a=20,s=84,i=6,f=2,b=25,dt=3"),
    "medium_lock": (519353, "877f9d8dd70f46481625211e40a85c17db24e4cf3805d3770d0e1f514fa44390", "rk=2,n=16743,k=9302,t=1861,a=1861,s=13020,i=1,f=0,b=0,dt=0"),
    "large_lock": (2205519, "e1560f407de7305fc02cf1be05754399284dd8f030fa629d4c73d696f720667d", "rk=2,n=71103,k=39502,t=7901,a=7901,s=55300,i=1,f=0,b=0,dt=0"),
    "escaped_strings": (152272, "68dd9b530dc37b8c1faa0df4e2552a101c6028bc92f53bc3d7268ae282d42a81", "rk=2,n=1653,k=1652,t=2,a=0,s=1651,i=0,f=0,b=0,dt=0"),
}
TRACKS = ["parse", "parse-owned", "materialize", "materialize-owned", "lossless", "lossless-owned", "lossless-bytes"]


def run(command, input_text=None):
    result = subprocess.run(command, cwd=ROOT, env=os.environ.copy(), capture_output=True,
                            input=input_text, text=True, encoding="utf-8", timeout=180)
    if result.returncode:
        raise RuntimeError(f"Command failed ({result.returncode}): {command!r}\n{result.stdout}\n{result.stderr}")
    return result.stdout


def decode_tagged(value):
    if isinstance(value, list):
        return [decode_tagged(x) for x in value]
    if not isinstance(value, dict):
        raise ValueError(f"Not tagged TOML JSON: {value!r}")
    if set(value) != {"type", "value"} or not isinstance(value["type"], str):
        return {key: decode_tagged(child) for key, child in value.items()}
    tag, text = value["type"], value["value"]
    if tag == "string":
        return text
    if tag == "integer":
        return int(text)
    if tag == "float":
        return float(text)
    if tag == "bool" and text in ("true", "false"):
        return text == "true"
    if tag in ("datetime", "datetime-local"):
        return datetime.datetime.fromisoformat(text)
    if tag == "date-local":
        return datetime.date.fromisoformat(text)
    if tag == "time-local":
        return datetime.time.fromisoformat(text)
    raise ValueError(f"Unknown TOML tag: {value!r}")


def compare_values(actual, expected, path="root"):
    if type(actual) is not type(expected):
        raise ValueError(f"Type mismatch at {path}: {type(actual)} != {type(expected)}")
    if isinstance(expected, dict):
        if actual.keys() != expected.keys():
            raise ValueError(f"Keys differ at {path}")
        for key in expected:
            compare_values(actual[key], expected[key], f"{path}.{key}")
    elif isinstance(expected, list):
        if len(actual) != len(expected):
            raise ValueError(f"Array lengths differ at {path}")
        for i, (a, b) in enumerate(zip(actual, expected)):
            compare_values(a, b, f"{path}[{i}]")
    elif isinstance(expected, float) and math.isnan(expected):
        if not math.isnan(actual):
            raise ValueError(f"NaN mismatch at {path}")
    elif actual != expected or (isinstance(expected, float) and expected == 0
                               and math.copysign(1, actual) != math.copysign(1, expected)):
        raise ValueError(f"Value mismatch at {path}: {actual!r} != {expected!r}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--corpus-dir", type=Path, required=True)
    parser.add_argument("--tomlite", type=Path, required=True, help="Built Tomlite.Benchmarks.dll")
    parser.add_argument("--baseline-tomlite", type=Path, help="Unmodified build for interleaved A/B measurements")
    parser.add_argument("--tracks", nargs="+", choices=TRACKS, default=TRACKS, help="Tomlite tracks to measure")
    parser.add_argument("--moon-native", type=Path)
    parser.add_argument("--moon-decoder", type=Path, help="Upstream toml_test executable for exact value verification")
    parser.add_argument("--moon-wasm", type=Path)
    parser.add_argument("--moonrun", type=Path)
    parser.add_argument("--rust", type=Path)
    parser.add_argument("--go", type=Path)
    parser.add_argument("--python-runner", type=Path, help="Reviewed upstream py_bench/bench.py")
    parser.add_argument("--repeats", type=int, default=3)
    parser.add_argument("--verify-only", action="store_true")
    parser.add_argument("--output", type=Path, required=True, help="New output directory; never overwritten")
    args = parser.parse_args()
    if args.repeats < 1:
        parser.error("--repeats must be positive")
    if bool(args.moon_wasm) != bool(args.moonrun):
        parser.error("--moon-wasm and --moonrun must be supplied together")
    args.output = args.output.resolve()
    args.output.mkdir(parents=True, exist_ok=False)
    tomlite = ["dotnet", str(args.tomlite.resolve()), "--compare-corpus"]
    baseline = ["dotnet", str(args.baseline_tomlite.resolve()), "--compare-corpus"] if args.baseline_tomlite else None
    manifests = []
    for name, (size, expected_hash, _) in CORPORA.items():
        path = (args.corpus_dir / f"{name}.toml").resolve()
        raw = path.read_bytes()
        digest = hashlib.sha256(raw).hexdigest()
        if len(raw) != size or digest != expected_hash:
            raise ValueError(f"Upstream corpus drift: {path} ({len(raw)} bytes, SHA-256 {digest})")
        tagged = json.loads(run([*tomlite, "verify", str(path)]))
        compare_values(decode_tagged(tagged), tomllib.loads(raw.decode("utf-8")))
        if baseline:
            baseline_tagged = json.loads(run([*baseline, "verify", str(path)]))
            compare_values(decode_tagged(tagged), decode_tagged(baseline_tagged))
        if args.rust:
            oracle = json.loads(run([str(args.rust.resolve()), "oracle-decode", str(path)]))
            compare_values(decode_tagged(tagged), decode_tagged(oracle))
        if args.moon_decoder:
            for mode in ("decode", "lossless"):
                oracle = json.loads(run([str(args.moon_decoder.resolve()), mode, "--spec", "1.0"], raw.decode("utf-8")))
                compare_values(decode_tagged(tagged), decode_tagged(oracle))
        manifests.append({"name": name, "bytes": size, "sha256": digest, "path": str(path),
                          "tomlite_vs_baseline_values": "PASS" if baseline else "NOT RUN",
                          "tomlite_vs_python_values": "PASS", "tomlite_vs_rust_values": "PASS" if args.rust else "NOT RUN",
                          "tomlite_vs_moon_parse_and_lossless_values": "PASS" if args.moon_decoder else "NOT RUN"})
        print(f"Verified all keys, types and scalar values: {name}", flush=True)

    cases = [("Tomlite", track, tomlite) for track in args.tracks]
    if baseline:
        cases.extend(("Tomlite baseline", track, baseline) for track in args.tracks)
    if args.moon_native:
        cases.extend(("MoonBit Native", track, [str(args.moon_native.resolve())]) for track in ("parse", "lossless"))
    if args.moon_wasm:
        cases.extend(("MoonBit Wasm", track, [str(args.moonrun.resolve()), str(args.moon_wasm.resolve()), "--"])
                     for track in ("parse", "lossless"))
    if args.rust:
        cases.extend(("Rust", track, [str(args.rust.resolve())]) for track in ("parse", "lossless"))
    if args.go:
        cases.append(("Go", "parse", [str(args.go.resolve())]))
    if args.python_runner:
        cases.append(("Python", "parse", [sys.executable, "-I", str(args.python_runner.resolve())]))
    metadata = {
        "upstream_source_commit": UPSTREAM_COMMIT,
        "tomlite_commit": run(["git", "rev-parse", "HEAD"]).strip(),
        "tomlite_worktree": run(["git", "status", "--short"]),
        "utc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
        "os": platform.platform(), "cpu": platform.processor(), "python": sys.version,
        "dotnet_sdk": run(["dotnet", "--version"]).strip(),
        "dotnet_tiered_compilation": os.environ.get("DOTNET_TieredCompilation", "default"),
        "runner_commands": cases, "corpora": manifests, "repeats": args.repeats,
        "file_sha256": {str(path): hashlib.sha256(path.read_bytes()).hexdigest()
                        for path in {Path(__file__).resolve(),
                                     ROOT / "benchmarks/Tomlite.Benchmarks/ExternalCorpusProbe.cs",
                                     *(Path(token) for _, _, command in cases for token in command if Path(token).is_file())}},
        "missing_runners": [label for label, available in [("MoonBit Native", args.moon_native),
                            ("MoonBit Wasm", args.moon_wasm), ("Rust", args.rust), ("Go", args.go),
                            ("Python benchmark", args.python_runner)] if not available],
    }
    (args.output / "metadata.json").write_text(json.dumps(metadata, indent=2), encoding="utf-8")
    rows = []
    if args.verify_only:
        return
    rng = random.Random(20261206)
    for repeat in range(args.repeats):
        jobs = [(name, label, track, command) for name in CORPORA for label, track, command in cases]
        rng.shuffle(jobs)
        for name, label, track, command in jobs:
            path = str((args.corpus_dir / f"{name}.toml").resolve())
            raw = run([*command, track, path])
            result = json.loads(raw)
            if result["bytes"] != CORPORA[name][0] or result["track"] != track:
                raise ValueError(f"Wrong input/track: {label} {name} {track}")
            if "lossless" in track:
                if result["lossless_ok"] is not True:
                    raise ValueError(f"Lossless verification failed: {label} {name} {track}")
            elif result["audit_digest"] != CORPORA[name][2]:
                raise ValueError(f"AST count mismatch: {label} {name} {track}: {result['audit_digest']}")
            mean, stdev, throughput = (result[key] for key in ("mean_us", "stdev_us", "throughput_mb_s"))
            if not (math.isfinite(mean) and mean > 0 and math.isfinite(stdev) and stdev >= 0
                    and math.isfinite(throughput) and throughput > 0 and result["sink"] > 0):
                raise ValueError(f"Invalid timing/sink: {label} {name} {track}")
            row = {"repeat": repeat + 1, "workload": name, "runner": label, **result}
            rows.append(row)
            filename = f"{repeat + 1}-{name}-{label.replace(' ', '_')}-{track}.json"
            (args.output / filename).write_text(json.dumps(row, indent=2), encoding="utf-8")
            print(f"{repeat + 1}/{args.repeats} {name:16} {label:15} {track:18} {throughput:9.2f} MB/s", flush=True)
    (args.output / "results.json").write_text(json.dumps(rows, indent=2), encoding="utf-8")
    print("\nMedian MB/s across independent processes (per-process results retained):")
    for label, track, _ in cases:
        numbers = [statistics.median(r["throughput_mb_s"] for r in rows
                                    if r["runner"] == label and r["track"] == track and r["workload"] == name)
                   for name in CORPORA]
        print(f"{label:15} {track:18}" + "".join(f" {value:9.2f}" for value in numbers))


if __name__ == "__main__":
    main()
