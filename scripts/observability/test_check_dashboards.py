#!/usr/bin/env python3
"""Focused tests for the dashboard metric validator."""

from __future__ import annotations

import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
VALIDATOR = ROOT / "scripts" / "observability" / "check-dashboards.py"


class DashboardValidatorTests(unittest.TestCase):
    def setUp(self) -> None:
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name)
        observability = self.root / "deploy" / "observability"
        (observability / "grafana" / "dashboards").mkdir(parents=True)
        (observability / "metrics-catalog.txt").write_text(
            "name | unit | labels\n"
            "aers.tasks.created | 1 | \n",
            encoding="utf-8",
        )
        (observability / "external-metrics.txt").write_text("up\n", encoding="utf-8")
        (observability / "alerts.yml").write_text(
            "groups:\n  - name: test\n    rules:\n"
            "      - alert: TestAlert\n        expr: up == 1\n",
            encoding="utf-8",
        )
        self.dashboard = observability / "grafana" / "dashboards" / "fixture.json"

    def tearDown(self) -> None:
        self.temporary.cleanup()

    def run_validator(self) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            [sys.executable, str(VALIDATOR), "--root", str(self.root)],
            capture_output=True,
            text=True,
            check=False,
        )

    def test_accepts_catalog_and_allowlisted_metrics(self) -> None:
        self.dashboard.write_text(
            '{"panels":[{"targets":[{"expr":"sum(rate(aers_tasks_created_total[5m])) + up"}]}]}',
            encoding="utf-8",
        )
        result = self.run_validator()
        self.assertEqual(0, result.returncode, result.stderr)

    def test_rejects_unknown_metric(self) -> None:
        for metric in ("aers_unknown_total", "instance"):
            with self.subTest(metric=metric):
                self.dashboard.write_text(
                    json.dumps({"panels": [{"targets": [{"expr": metric}]}]}),
                    encoding="utf-8",
                )
                result = self.run_validator()
                self.assertNotEqual(0, result.returncode)
                self.assertIn(metric, result.stderr)

    def test_reports_malformed_dashboard_json(self) -> None:
        self.dashboard.write_text('{"panels":[', encoding="utf-8")
        result = self.run_validator()
        self.assertNotEqual(0, result.returncode)
        self.assertIn("invalid dashboard JSON", result.stderr)


if __name__ == "__main__":
    unittest.main()
