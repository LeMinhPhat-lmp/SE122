#!/usr/bin/env python3
"""Verify that dashboard and alert expressions reference registered or allowlisted metrics."""

from __future__ import annotations

import argparse
import fnmatch
import json
import re
import sys
from pathlib import Path
from typing import Iterable


COUNTERS = {
    "aers.agents.registered",
    "aers.agents.deregistered",
    "aers.auth.failures",
    "aers.policy.rejections",
    "aers.tasks.created",
    "aers.tasks.terminal",
    "aers.relay.failures",
    "aers.results.redelivered",
    "aers.hub.messages",
    "aers.throttle.rejections",
}
HISTOGRAMS = {
    "aers.task.lifetime",
    "aers.task.dispatch.duration",
    "aers.task.depth",
}
PROMQL_KEYWORDS = {
    "and",
    "bool",
    "group_left",
    "group_right",
    "ignoring",
    "inf",
    "NaN",
    "offset",
    "on",
    "or",
    "unless",
    "by",
    "without",
}
IDENTIFIER = re.compile(r"[A-Za-z_:][A-Za-z0-9_:]*")
STRING = re.compile(r'"(?:\\.|[^"\\])*"')


class ValidationError(Exception):
    pass


def catalog_metrics(path: Path) -> set[str]:
    metrics: set[str] = set()
    for line_number, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
        if not line.strip() or line.lstrip().startswith("#") or line.startswith("name |"):
            continue
        columns = [column.strip() for column in line.split("|")]
        if len(columns) != 3:
            raise ValidationError(f"{path}:{line_number}: expected name | unit | labels")
        name, unit, _labels = columns
        prom_name = name.replace(".", "_")
        if name in COUNTERS:
            metrics.add(f"{prom_name}_total")
        elif name in HISTOGRAMS:
            if unit == "s":
                prom_name = f"{prom_name}_seconds"
            metrics.update(f"{prom_name}_{suffix}" for suffix in ("bucket", "sum", "count"))
        else:
            metrics.add(prom_name)
    if not metrics:
        raise ValidationError(f"{path}: no metric descriptors found")
    return metrics


def allowed_metrics(path: Path) -> set[str]:
    return {
        line.strip()
        for line in path.read_text(encoding="utf-8").splitlines()
        if line.strip() and not line.lstrip().startswith("#")
    }


def expression_metrics(expression: str) -> set[str]:
    source = STRING.sub('""', expression)
    source = re.sub(r"\blabel_values\(\s*([^,]+),\s*[A-Za-z_][A-Za-z0-9_]*\s*\)", r"\1", source)
    source = re.sub(r"\b(?:by|without|on|ignoring|group_left|group_right)\s*\([^)]*\)", " ", source)
    source = re.sub(r"\b\d+(?:\.\d+)?(?:ms|s|m|h|d|w|y)\b", " ", source)
    names: set[str] = set()
    index = 0
    brace_depth = 0
    bracket_depth = 0
    while index < len(source):
        if source[index] == "[":
            bracket_depth += 1
            index += 1
            continue
        if source[index] == "]":
            bracket_depth = max(0, bracket_depth - 1)
            index += 1
            continue
        if source[index] == "{":
            brace_depth += 1
            index += 1
            continue
        if source[index] == "}":
            brace_depth = max(0, brace_depth - 1)
            index += 1
            continue
        match = IDENTIFIER.match(source, index)
        if match is None:
            index += 1
            continue
        token = match.group()
        next_index = match.end()
        index = next_index
        if brace_depth or bracket_depth or (match.start() > 0 and source[match.start() - 1] == "$"):
            continue
        while next_index < len(source) and source[next_index].isspace():
            next_index += 1
        if token in PROMQL_KEYWORDS or (next_index < len(source) and source[next_index] == "("):
            continue
        names.add(token)
    return names


def dashboard_expressions(directory: Path) -> Iterable[tuple[str, str]]:
    files = sorted(directory.glob("*.json"))
    if not files:
        raise ValidationError(f"{directory}: no dashboard JSON files found")
    for path in files:
        try:
            dashboard = json.loads(path.read_text(encoding="utf-8"))
        except (OSError, json.JSONDecodeError) as error:
            raise ValidationError(f"{path}: invalid dashboard JSON: {error}") from error

        def visit(value: object) -> Iterable[str]:
            if isinstance(value, dict):
                expression = value.get("expr")
                if isinstance(expression, str):
                    yield expression
                for child in value.values():
                    yield from visit(child)
            elif isinstance(value, list):
                for child in value:
                    yield from visit(child)

        for expression in visit(dashboard):
            yield str(path), expression


def alert_expressions(path: Path) -> Iterable[tuple[str, str]]:
    try:
        lines = path.read_text(encoding="utf-8").splitlines()
    except OSError as error:
        raise ValidationError(f"{path}: {error}") from error
    found = False
    for line_number, line in enumerate(lines, 1):
        match = re.match(r"^\s*expr:\s*(.*?)\s*$", line)
        if not match:
            continue
        expression = match.group(1)
        if expression in {"|", "|-", ">", ">-"}:
            raise ValidationError(f"{path}:{line_number}: alert expressions must be single-line")
        if len(expression) >= 2 and expression[0] == expression[-1] and expression[0] in {"'", '"'}:
            expression = expression[1:-1]
        found = True
        yield f"{path}:{line_number}", expression
    if not found:
        raise ValidationError(f"{path}: no alert expressions found")


def validate(root: Path) -> list[str]:
    observability = root / "deploy" / "observability"
    catalog = catalog_metrics(observability / "metrics-catalog.txt")
    allowlist = allowed_metrics(observability / "external-metrics.txt")
    patterns = catalog | allowlist
    issues: list[str] = []
    expressions = list(dashboard_expressions(observability / "grafana" / "dashboards"))
    expressions.extend(alert_expressions(observability / "alerts.yml"))
    for source, expression in expressions:
        for name in sorted(expression_metrics(expression)):
            if not any(fnmatch.fnmatchcase(name, pattern) for pattern in patterns):
                issues.append(f"{source}: unknown metric {name!r} in {expression!r}")
    return issues


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--root",
        type=Path,
        default=Path(__file__).resolve().parents[2],
        help="repository or fixture root (default: repository root)",
    )
    arguments = parser.parse_args()
    try:
        issues = validate(arguments.root.resolve())
    except (OSError, ValidationError) as error:
        print(f"dashboard validation failed: {error}", file=sys.stderr)
        return 1
    if issues:
        print("\n".join(issues), file=sys.stderr)
        return 1
    print("Dashboard and alert metric references are valid.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
