import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from compare_benchmarks import find_results


class BenchmarkGateTests(unittest.TestCase):
    def test_selects_exact_hot_path_report_among_multiple_candidates(self):
        with tempfile.TemporaryDirectory() as temp_dir:
            root = Path(temp_dir)
            other = root / "other-report-full-compressed.json"
            exact = root / "EmberTrace.Benchmarks.HotPathBenchmarks-report-full-compressed.json"
            other.touch()
            exact.touch()
            self.assertEqual(find_results(root), exact)

    def test_duplicate_exact_reports_remain_ambiguous(self):
        with tempfile.TemporaryDirectory() as temp_dir:
            root = Path(temp_dir)
            first = root / "a" / "EmberTrace.Benchmarks.HotPathBenchmarks-report-full-compressed.json"
            second = root / "b" / "EmberTrace.Benchmarks.HotPathBenchmarks-report-full-compressed.json"
            first.parent.mkdir()
            second.parent.mkdir()
            first.touch()
            second.touch()
            with self.assertRaises(ValueError):
                find_results(root)

    def test_paired_limits_and_incomplete_data(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            baseline = root / "baseline.json"
            baseline.write_text(json.dumps(dict(reference="clock", threshold=0.25,
                                                benchmarks={"scope": dict(allocated=0, ratio=1)})))

            def report(name, mean, allocated):
                path = root / name
                path.write_text(json.dumps({"Benchmarks": [
                    {"FullName": "clock", "Statistics": {"Mean": 10}},
                    {"FullName": "scope", "Statistics": {"Mean": mean},
                     "Memory": {"BytesAllocatedPerOperation": allocated}}]}))
                return path

            for time, memory, expected in [(125, 0, 0), (126, 0, 1), (100, 1, 1), (100, None, 1)]:
                with self.subTest(time=time, memory=memory):
                    result = subprocess.run([sys.executable, Path(__file__).with_name("compare_benchmarks.py"),
                                             baseline, report("candidate", time, memory),
                                             "--control", report("control", 100, 0)], capture_output=True)
                    self.assertEqual(expected, result.returncode, result.stderr)
