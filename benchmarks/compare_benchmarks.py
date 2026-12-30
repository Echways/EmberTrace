#!/usr/bin/env python3
import argparse
import json
import math
import sys
from pathlib import Path


def load_json(path: Path):
    with path.open("r", encoding="utf-8") as f:
        return json.load(f)


def find_results(path: Path) -> Path:
    if path.is_file():
        return path

    candidates = sorted(path.glob("**/*report-full-compressed.json"))
    if not candidates:
        candidates = sorted(path.glob("**/*report-full.json"))
    if len(candidates) > 1:
        preferred_name = (
            "EmberTrace.Benchmarks.HotPathBenchmarks-report-full-compressed.json"
            if candidates[0].name.endswith("-report-full-compressed.json")
            else "EmberTrace.Benchmarks.HotPathBenchmarks-report-full.json"
        )
        preferred = [candidate for candidate in candidates if candidate.name == preferred_name]
        if len(preferred) == 1:
            return preferred[0]
    if len(candidates) != 1:
        raise ValueError(f"Expected one BenchmarkDotNet report under {path}, got {len(candidates)}")
    return candidates[0]


def load_benchmark_records(path: Path):
    data = load_json(path)
    records = []

    for bench in data.get("Benchmarks", []):
        name = bench.get("FullName")
        if not name:
            ns = bench.get("Namespace")
            typ = bench.get("Type")
            method = bench.get("Method")
            if ns and typ and method:
                name = f"{ns}.{typ}.{method}"
        if not name:
            continue

        stats = bench.get("Statistics") or {}
        memory = bench.get("Memory") or {}
        records.append((name, stats.get("Mean"), memory.get("BytesAllocatedPerOperation")))

    return records


def matches(baseline_name: str, case_name: str) -> bool:
    return case_name == baseline_name or case_name.startswith(baseline_name + "(")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("baseline", type=Path)
    parser.add_argument("results", type=Path)
    parser.add_argument("threshold", type=float, nargs="?")
    parser.add_argument("--control", type=Path, help="Same-runner measurement of the pinned revision")
    args = parser.parse_args()
    baseline = load_json(args.baseline)
    results_path = find_results(args.results)
    threshold = args.threshold if args.threshold is not None else baseline["threshold"]
    if not math.isfinite(threshold) or threshold < 0:
        parser.error("threshold must be finite and non-negative")
    control = load_benchmark_records(find_results(args.control)) if args.control else []

    expected = baseline.get("benchmarks", {})
    reference_name = baseline.get("reference")
    if not expected or not reference_name:
        print("Baseline file needs 'reference' and 'benchmarks'.", file=sys.stderr)
        return 2

    records = load_benchmark_records(results_path)
    reference = [mean for name, mean, _ in records if matches(reference_name, name) and mean and math.isfinite(mean) and mean > 0]
    if not reference:
        print(f"Reference benchmark produced no statistics (did it fail to run?): {reference_name}", file=sys.stderr)
        return 1

    clock = min(reference)
    failed = False

    for name, limits in expected.items():
        cases = [(case, mean, allocated) for case, mean, allocated in records if matches(name, case)]
        if not cases:
            print(f"Missing benchmark result: {name}", file=sys.stderr)
            failed = True
            continue

        for case, mean, allocated in sorted(cases, key=lambda c: c[0]):
            if not mean or not math.isfinite(mean) or mean < 0 or allocated is None:
                print(f"Missing or invalid timing or allocation data (did it fail to run?): {case}", file=sys.stderr)
                failed = True
                continue

            if args.control:
                controls = [time for key, time, _ in control if key == case]
                if len(controls) != 1 or not controls[0] or not math.isfinite(controls[0]) or controls[0] < 0:
                    print(f"Missing or invalid control: {case}", file=sys.stderr)
                    failed = True
                    continue
                ratio = mean / controls[0]
                ratio_limit = 1.0 + threshold
            else:
                ratio = mean / clock
                ratio_limit = limits["ratio"] * (1.0 + threshold)
            line = f"{case}: {mean:.1f}ns ratio={ratio:.2f} (limit {ratio_limit:.2f}) allocated={allocated}B (limit {limits['allocated']}B)"

            if ratio > ratio_limit or allocated > limits["allocated"]:
                print(f"Regression: {line}", file=sys.stderr)
                failed = True
            else:
                print(f"OK: {line}")

    return 1 if failed else 0


if __name__ == "__main__":
    raise SystemExit(main())
