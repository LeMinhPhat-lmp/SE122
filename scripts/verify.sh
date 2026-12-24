#!/usr/bin/env bash
# Regression gate (task T-12): build with zero warnings, unit tests, integration tests (when Docker is available),
# architecture tests, design-document checks and the test-id consistency check. One command, one summary line.
#
# Usage:  scripts/verify.sh [--no-integration]
#   --no-integration  skip the Docker-backed tests even when Docker is available
# Output: a last line such as
#           BUILD OK | UNIT 312/312 | IT 140/140 | ARCH ok | DOCS ok | AUDIT ok
#         where UNIT reports <passed>/<passed+failed> (skipped Docker tests are validated against A71 and printed separately),
#         IT is "skipped (no Docker)" when integration tests did not run, DOCS checks design docs and the test matrix,
#         and any failing part is shown as FAIL.
# Exit code: 0 when every executed part passed, 1 when any part failed (including any non-A71 skip reason),
#            2 on a missing prerequisite (dotnet, python3).
# Integration tests are never reported as passed when they did not run.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

RUN_IT=true
case "${1:-}" in
  "") ;;
  --no-integration) RUN_IT=false ;;
  -h|--help) sed -n '2,14p' "${BASH_SOURCE[0]}"; exit 0 ;;
  *) echo "unknown argument: $1" >&2; exit 2 ;;
esac
for tool in dotnet python3; do
  command -v "$tool" >/dev/null 2>&1 || { echo "missing prerequisite: $tool" >&2; exit 2; }
done
if [ "$RUN_IT" = true ] && ! { command -v docker >/dev/null 2>&1 && docker info >/dev/null 2>&1; }; then RUN_IT=false; fi

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
FAILED=0

ALLOWED_SKIP_REASON="Set AERS_RUN_INTEGRATION_TESTS=1 to run Docker-backed tests."

# trx_counts <dir>: prints "<passed>/<executed> <failed> <skipped> <bad_skips>" for every trx file below the directory.
# Any skipped test whose Output/ErrorInfo/Message does not match ALLOWED_SKIP_REASON is reported to stderr and increments bad_skips.
trx_counts() {
  python3 - "$1" "$ALLOWED_SKIP_REASON" <<'PY'
import glob, sys, xml.etree.ElementTree as ET
ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
allowed = sys.argv[2]
passed = failed = skipped = bad_skips = 0
for path in sorted(glob.glob(sys.argv[1] + "/**/*.trx", recursive=True)):
    for result in ET.parse(path).getroot().iter("{%s}UnitTestResult" % ns["t"]):
        outcome = result.get("outcome")
        if outcome == "Passed":
            passed += 1
        elif outcome == "Failed":
            failed += 1
        else:
            skipped += 1
            msg_el = result.find("t:Output/t:ErrorInfo/t:Message", ns)
            reason = (msg_el.text or "").strip() if msg_el is not None else ""
            if reason != allowed:
                bad_skips += 1
                name = result.get("testName", "<unknown>")
                print(f"disallowed skip reason on {name}: {reason!r}", file=sys.stderr)
executed = passed + failed
print(f"{passed}/{executed} {failed} {skipped} {bad_skips}")
PY
}

BUILD="FAIL"
if dotnet build SE122.slnx --nologo -warnaserror > "$WORK/build.log" 2>&1; then
  if grep -Eq '^\s*0 Warning\(s\)' "$WORK/build.log"; then BUILD="OK"; fi
fi
[ "$BUILD" = OK ] || { FAILED=1; tail -n 30 "$WORK/build.log" >&2; }

UNIT="FAIL"; IT="skipped (no Docker)"; ARCH="FAIL"
if [ "$BUILD" = OK ]; then
  env -u AERS_RUN_INTEGRATION_TESTS dotnet test SE122.slnx --no-build --nologo --logger "trx" --results-directory "$WORK/unit" > "$WORK/unit.log" 2>&1 || true
  read -r ratio failed skipped bad_skips < <(trx_counts "$WORK/unit")
  if [ "$skipped" -gt 0 ]; then
    echo "unit run skipped $skipped Docker-backed test(s) (A71 switch reason verified: $((skipped - bad_skips))/$skipped)" >&2
  fi
  if [ "$failed" = 0 ] && [ "$bad_skips" = 0 ] && [ "${ratio#*/}" -gt 0 ]; then
    UNIT="$ratio"
  else
    UNIT="FAIL $ratio"
    FAILED=1
  fi

  env -u AERS_RUN_INTEGRATION_TESTS dotnet test test/AERS.UnitTests --no-build --nologo --filter "FullyQualifiedName~ArchitectureTests" \
    --logger "trx" --results-directory "$WORK/arch" > "$WORK/arch.log" 2>&1 || true
  read -r ratio failed skipped bad_skips < <(trx_counts "$WORK/arch")
  executed="${ratio#*/}"
  if [ "$failed" = 0 ] && [ "$skipped" = 0 ] && [ "${executed:-0}" -gt 0 ]; then ARCH="ok"; else ARCH="FAIL"; FAILED=1; fi

  if [ "$RUN_IT" = true ]; then
    AERS_RUN_INTEGRATION_TESTS=1 dotnet test SE122.slnx --no-build --nologo --logger "trx" --results-directory "$WORK/it" > "$WORK/it.log" 2>&1 || true
    read -r ratio failed skipped bad_skips < <(trx_counts "$WORK/it")
    if [ "$failed" = 0 ] && [ "$skipped" = 0 ] && [ "${ratio#*/}" -gt 0 ]; then
      IT="$ratio"
    else
      IT="FAIL $ratio"
      FAILED=1
    fi
  fi
else
  UNIT="not run"; ARCH="not run"; IT="not run"
fi

DOCS="FAIL"
if scripts/docs/check-design-docs.sh docs/design > "$WORK/docs.log" 2>&1 \
  && dotnet run --project tools/EvidenceReport --no-build -- --check-docs --repo "$ROOT" >> "$WORK/docs.log" 2>&1; then DOCS="ok"; else FAILED=1; tail -n 15 "$WORK/docs.log" >&2; fi

AUDIT="FAIL"
if audit_output="$("$ROOT/scripts/security/audit-packages.sh" 2>&1)"; then
  AUDIT="$(printf '%s\n' "$audit_output" | tail -n 1 | sed 's/^AUDIT //')"
else
  audit_code=$?
  printf '%s\n' "$audit_output" >&2
  AUDIT="FAIL"
  FAILED=1
  [ "$audit_code" -ne 3 ] || echo "package audit was blocked (exit code 3)" >&2
fi

echo "BUILD $BUILD | UNIT $UNIT | IT $IT | ARCH $ARCH | DOCS $DOCS | AUDIT $AUDIT"
exit "$FAILED"
