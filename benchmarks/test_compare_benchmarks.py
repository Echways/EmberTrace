import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


class BenchmarkGateTests(unittest.TestCase):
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
