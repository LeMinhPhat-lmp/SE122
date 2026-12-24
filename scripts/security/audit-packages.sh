#!/usr/bin/env bash
# Audit restored direct and transitive NuGet packages for known vulnerabilities.
#
# Usage: scripts/security/audit-packages.sh [--help]
# Exit:  0 no High/Critical findings (Moderate/Low are warnings), 1 High/Critical found, 3 restore/audit blocked.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

case "${1:-}" in
  "") ;;
  -h|--help) sed -n '2,6p' "${BASH_SOURCE[0]}"; exit 0 ;;
  *) echo "unknown argument: $1" >&2; exit 2 ;;
esac

if ! command -v dotnet >/dev/null 2>&1; then
  echo "AUDIT BLOCKED: dotnet is not available; run through mise."
  exit 3
fi
if ! command -v python3 >/dev/null 2>&1; then
  echo "AUDIT BLOCKED: python3 is required to parse the audit report."
  exit 3
fi

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
if ! dotnet list "$ROOT/SE122.slnx" package --vulnerable --include-transitive --format json >"$WORK/audit.json" 2>"$WORK/audit.err"; then
  echo "AUDIT BLOCKED: dotnet package restore/audit failed (offline or unavailable package sources)."
  exit 3
fi

set +e
python3 - "$WORK/audit.json" <<'PY'
import json
import sys

try:
    with open(sys.argv[1], encoding="utf-8") as source:
        report = json.load(source)
except (OSError, json.JSONDecodeError) as error:
    print(f"AUDIT BLOCKED: dotnet returned invalid vulnerability JSON ({error}).")
    sys.exit(3)

findings = set()
restore_failed = False

def visit(value):
    global restore_failed
    if isinstance(value, dict):
        for key, item in value.items():
            if key.lower() in {"restoresuccess", "restore_success"} and item is False:
                restore_failed = True
            if key.lower() in {"restorestatus", "restore_status"} and str(item).lower() in {"failed", "error"}:
                restore_failed = True
        vulnerabilities = value.get("vulnerabilities")
        if isinstance(vulnerabilities, list):
            package = value.get("id") or value.get("name") or "(unknown package)"
            version = value.get("resolvedVersion") or value.get("version") or "(unknown version)"
            for vulnerability in vulnerabilities:
                if isinstance(vulnerability, dict):
                    severity = str(vulnerability.get("severity", "Unknown")).capitalize()
                    advisory = vulnerability.get("advisoryurl") or vulnerability.get("advisoryUrl") or ""
                    findings.add((severity, str(package), str(version), str(advisory)))
        for item in value.values():
            visit(item)
    elif isinstance(value, list):
        for item in value:
            visit(item)

visit(report)
if restore_failed:
    print("AUDIT BLOCKED: at least one project restore failed.")
    sys.exit(3)

high = sorted(item for item in findings if item[0] in {"High", "Critical"})
warnings = sorted(item for item in findings if item[0] in {"Moderate", "Low"})
for severity, package, version, advisory in high + warnings:
    print(f"{severity}: {package} {version}" + (f" {advisory}" if advisory else ""))
if high:
    print(f"AUDIT FAIL: {len(high)} High/Critical advisory(s).")
    sys.exit(1)
if warnings:
    print(f"AUDIT WARN {len(warnings)}")
    sys.exit(0)
print("AUDIT ok")
PY
audit_code=$?
set -e
exit "$audit_code"
