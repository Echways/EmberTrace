import contextlib
import io
import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import audit_packages


def report(packages=None):
    return {
        "version": 1,
        "projects": [{
            "path": "Example.csproj",
            "frameworks": [{
                "framework": "net8.0",
                "topLevelPackages": packages or [],
                "transitivePackages": [],
            }],
        }],
    }


class AuditPackagesTests(unittest.TestCase):
    def run_audit(self, vulnerable, deprecated=None):
        with tempfile.TemporaryDirectory() as directory:
            paths = []
            for name, value in (("vulnerable", vulnerable), ("deprecated", deprecated)):
                if value is None:
                    paths.append(str(Path(directory) / "missing"))
                    continue
                path = Path(directory) / f"{name}.json"
                path.write_text(value if isinstance(value, str) else json.dumps(value))
                paths.append(str(path))
            args = ["audit_packages.py", "--vulnerable", paths[0],
                    "--deprecated", paths[1], "--fail-on", "moderate"]
            output = io.StringIO()
            with patch("sys.argv", args), contextlib.redirect_stdout(output):
                result = audit_packages.main()
            return result, output.getvalue()

    def test_clean_dotnet_report_passes(self):
        result, output = self.run_audit({"version": 1, "projects": [{"path": "a.csproj"}]}, report())
        self.assertEqual(result, 0)
        self.assertIn("No known advisories", output)

    def test_invalid_empty_and_incomplete_reports_fail_closed(self):
        for content in ("", "{", '{"version": 1, "projects": []}',
                        '{"version": 1, "projects": [{"frameworks":[]}]}'):
            with self.subTest(content=content):
                result, output = self.run_audit(content, report())
                self.assertEqual(result, 1)
                self.assertIn("Audit report error", output)

    def test_collection_error_and_unknown_severity_fail_closed(self):
        for data in (dict(report(), logs=[{"level": "error"}]),
                     report([{"id": "A", "vulnerabilities": [{"severity": "new"}]}])):
            self.assertEqual(self.run_audit(data, report())[0], 1)

    def test_missing_deprecated_report_fails_closed(self):
        result, output = self.run_audit(report())
        self.assertEqual(result, 1)
        self.assertIn("Audit report error", output)


if __name__ == "__main__":
    unittest.main()
