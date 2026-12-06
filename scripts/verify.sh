#!/usr/bin/env bash
# Regression gate (task T-12): build with zero warnings, unit tests, integration tests (when Docker is available),
# architecture tests, design-document checks and the test-id consistency check. One command, one summary line.
#
# Usage:  scripts/verify.sh [--no-integration]
#   --no-integration  skip the Docker-backed tests even when Docker is available
# Output: a last line such as
#           BUILD OK | UNIT 312/312 | IT 140/140 | ARCH ok
#         where IT is "skipped (no Docker)" when integration tests did not run, and any failing part is shown as FAIL.
# Exit code: 0 when every executed part passed, 1 when any part failed, 2 on a missing prerequisite (dotnet, python3).
# Integration tests are never reported as passed when they did not run.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

RUN_IT=true
case "${1:-}" in
  "") ;;
  --no-integration) RUN_IT=false ;;
  -h|--help) sed -n '2,12p' "${BASH_SOURCE[0]}"; exit 0 ;;
  *) echo "unknown argument: $1" >&2; exit 2 ;;
esac
for tool in dotnet python3; do
  command -v "$tool" >/dev/null 2>&1 || { echo "missing prerequisite: $tool" >&2; exit 2; }
done
if [ "$RUN_IT" = true ] && ! { command -v docker >/dev/null 2>&1 && docker info >/dev/null 2>&1; }; then RUN_IT=false; fi

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
FAILED=0

# trx_counts <dir>: prints "<passed>/<total> <failed> <skipped>" for every trx file below the directory.
trx_counts() {
  python3 - "$1" <<'PY'
import glob, sys, xml.etree.ElementTree as ET
ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
total = passed = failed = skipped = 0
for path in glob.glob(sys.argv[1] + "/**/*.trx", recursive=True):
    for result in ET.parse(path).getroot().iter("{%s}UnitTestResult" % ns["t"]):
        total += 1
        outcome = result.get("outcome")
        if outcome == "Passed": passed += 1
        elif outcome == "Failed": failed += 1
        else: skipped += 1
print(f"{passed}/{total} {failed} {skipped}")
PY
}

BUILD="FAIL"
if dotnet build SE122.slnx --nologo -warnaserror > "$WORK/build.log" 2>&1; then
  if grep -Eq '^\s*0 Warning\(s\)' "$WORK/build.log"; then BUILD="OK"; fi
fi
[ "$BUILD" = OK ] || { FAILED=1; tail -n 30 "$WORK/build.log" >&2; }

UNIT="FAIL"; IT="skipped (no Docker)"; ARCH="FAIL"
if [ "$BUILD" = OK ]; then
  env -u AERS_RUN_INTEGRATION_TESTS dotnet test SE122.slnx --no-build --nologo --logger "trx;LogFileName=unit.trx" --results-directory "$WORK/unit" > "$WORK/unit.log" 2>&1 || true
  read -r ratio failed skipped < <(trx_counts "$WORK/unit")
  if [ "$failed" = 0 ]; then UNIT="$ratio"; else UNIT="FAIL $ratio"; FAILED=1; fi

  env -u AERS_RUN_INTEGRATION_TESTS dotnet test test/AERS.UnitTests --no-build --nologo --filter "FullyQualifiedName~ArchitectureTests" \
    --logger "trx;LogFileName=arch.trx" --results-directory "$WORK/arch" > "$WORK/arch.log" 2>&1 || true
  read -r ratio failed skipped < <(trx_counts "$WORK/arch")
  total="${ratio#*/}"
  if [ "$failed" = 0 ] && [ "${total:-0}" -gt 0 ]; then ARCH="ok"; else ARCH="FAIL"; FAILED=1; fi

  if [ "$RUN_IT" = true ]; then
    AERS_RUN_INTEGRATION_TESTS=1 dotnet test SE122.slnx --no-build --nologo --logger "trx;LogFileName=it.trx" --results-directory "$WORK/it" > "$WORK/it.log" 2>&1 || true
    read -r ratio failed skipped < <(trx_counts "$WORK/it")
    if [ "$failed" = 0 ] && [ "$skipped" = 0 ]; then IT="$ratio"; else IT="FAIL $ratio"; FAILED=1; fi
  fi
else
  UNIT="not run"; ARCH="not run"; IT="not run"
fi

DOCS="FAIL"
if scripts/docs/check-design-docs.sh docs/design > "$WORK/docs.log" 2>&1 \
  && dotnet run --project tools/EvidenceReport -c Release -- --check-docs --repo "$ROOT" >> "$WORK/docs.log" 2>&1; then DOCS="ok"; else FAILED=1; tail -n 15 "$WORK/docs.log" >&2; fi

echo "BUILD $BUILD | UNIT $UNIT | IT $IT | ARCH $ARCH | DOCS $DOCS"
exit "$FAILED"
