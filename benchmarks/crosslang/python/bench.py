#!/usr/bin/env python3
"""Python TOML benchmark runner (stdlib tomllib + optional tomlkit)."""

import json
import math
import platform
import statistics
import sys
import time
import tomllib
from pathlib import Path

try:
    import tomlkit  # type: ignore
except ImportError:
    tomlkit = None


def fast_digest(doc: dict) -> int:
    acc = len(doc)
    for v in doc.values():
        if isinstance(v, (dict, list)):
            acc += len(v)
        else:
            acc += 1
    return acc


def measure(op):
    warm_iters = 0
    sink = 0
    warm_start = time.perf_counter()
    while True:
        sink += op()
        warm_iters += 1
        if warm_iters >= 3 and (time.perf_counter() - warm_start) >= 1.0:
            break

    est_us = ((time.perf_counter() - warm_start) * 1e6) / warm_iters
    batch = max(1, math.ceil(55_000 / max(est_us, 1.0)))
    samples = []
    total_iters = 0
    for _ in range(10):
        start = time.perf_counter()
        iters = 0
        while True:
            for _ in range(batch):
                sink += op()
            iters += batch
            if (time.perf_counter() - start) >= 0.055:
                break
        elapsed_us = (time.perf_counter() - start) * 1e6
        samples.append(elapsed_us / iters)
        total_iters += iters
    return total_iters, samples, sink


def main() -> int:
    if len(sys.argv) != 3:
        print("Usage: bench.py <parse|lossless|edit-write> <file>", file=sys.stderr)
        return 2
    track = sys.argv[1]
    raw = Path(sys.argv[2]).read_bytes()
    text = raw.decode("utf-8")

    if track == "parse":
        library = f"tomllib (Python {platform.python_version()})"
        total_iters, samples, sink = measure(lambda: fast_digest(tomllib.loads(text)))
    elif track == "lossless":
        if tomlkit is None:
            print("tomlkit is not installed", file=sys.stderr)
            return 3
        library = f"tomlkit {getattr(tomlkit, '__version__', 'unknown')}"
        if tomlkit.dumps(tomlkit.parse(text)) != text:
            raise ValueError("tomlkit lossless round-trip mismatch")
        total_iters, samples, sink = measure(lambda: len(tomlkit.dumps(tomlkit.parse(text))))
    elif track == "edit-write":
        if tomlkit is None:
            print("tomlkit is not installed", file=sys.stderr)
            return 3
        library = f"tomlkit {getattr(tomlkit, '__version__', 'unknown')}"

        def edit_op() -> int:
            doc = tomlkit.parse(text)
            doc["app"]["version"] = "2.1.0-patched"
            doc["server"]["port"] = 9443
            doc["server"]["cache"]["cluster_mode"] = True
            return len(tomlkit.dumps(doc))

        total_iters, samples, sink = measure(edit_op)
    else:
        print(f"Unknown track: {track}", file=sys.stderr)
        return 2

    mean_us = statistics.mean(samples)
    stdev_us = statistics.stdev(samples)
    payload = {
        "language": f"Python {platform.python_version()}",
        "library": library,
        "track": track,
        "bytes": len(raw),
        "samples": len(samples),
        "total_iters": total_iters,
        "mean_us": mean_us,
        "stdev_us": stdev_us,
        "throughput_mb_s": len(raw) / mean_us,
        "sink": sink,
        "samples_us": samples,
        "os": platform.platform(),
        "architecture": platform.machine(),
    }
    print(json.dumps(payload))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
