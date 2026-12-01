#!/usr/bin/env bash
# One command, one dated evidence folder (decision A72).
#
# Usage:  scripts/evidence/run-all.sh [--base-url URL] [--levels 0,1,2,3,4] [--out note]
# Env:    AERS_REGISTRATION_KEY  required for levels 3 and 4 (the key the running server was started with)
#         AERS_PG_CONTAINER, AERS_REDIS_CONTAINER, AERS_API_LOG  optional extras for level 4 (see manual-cases.sh)
# Levels: 0 build, 1 unit tests (no switch), 2 integration tests (AERS_RUN_INTEGRATION_TESTS=1, needs Docker),
#         3 agent simulation (needs a running server), 4 manual cases T1-T13 (needs a running server).
# Result: <out>/<yyyyMMdd-HHmmss>/ with run-info.json, evidence/raw/*.log and 00..04-*-result.md.
#         A level that cannot run (server stopped, Docker missing) is written as BLOCKED with the reason; levels 0-2 still run.
# Exit code: 0 when every executed level passed, 1 when one failed, 2 usage error. Credentials never reach a log (see common.sh).
set -euo pipefail
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
# shellcheck source=common.sh
source "$SCRIPT_DIR/common.sh"

BASE_URL="${AERS_BASE_URL:-http://localhost:5161}"; LEVELS="0,1,2,3,4"; OUT="$ROOT/note"
while [ $# -gt 0 ]; do
  case "$1" in
    --base-url) BASE_URL="$2"; shift 2 ;;
    --levels) LEVELS="$2"; shift 2 ;;
    --out) OUT="$2"; shift 2 ;;
    *) echo "unknown argument: $1" >&2; exit 2 ;;
  esac
done
BASE_URL="${BASE_URL%/}"
RUN_ID="$(date -u +%Y%m%d-%H%M%S)"
RUN_DIR="$OUT/$RUN_ID"; RAW="$RUN_DIR/evidence/raw"; STATUS="$RUN_DIR/evidence/status"
mkdir -p "$RAW" "$STATUS"
cd "$ROOT"
selected() { [[ ",$LEVELS," == *",$1,"* ]]; }
COMMANDS=()

# run_level <n> <log-name> <command...>: runs the command, redacts its output into the log, stores the exit code.
run_level() {
  local level="$1" log="$2"; shift 2
  COMMANDS+=("$*")
  set +e
  "$@" 2>&1 | redact > "$RAW/$log"
  echo "${PIPESTATUS[0]}" > "$STATUS/level-$level.exit"
  set -e
}
block() { echo "$2" > "$STATUS/level-$1.blocked"; echo "level $1 BLOCKED: $2"; }

CONTAINER_ENGINE="none"; ENGINE_VERSION=""
if command -v docker >/dev/null 2>&1 && docker info >/dev/null 2>&1; then CONTAINER_ENGINE="docker"; ENGINE_VERSION="$(docker --version)"; fi
SERVER_STATE="stopped"; server_up "$BASE_URL" && SERVER_STATE="running"

selected 0 && run_level 0 level-0_build-test.log dotnet build SE122.slnx --nologo
if selected 1; then
  run_level 1 level-1_unit-test.log env -u AERS_RUN_INTEGRATION_TESTS dotnet test SE122.slnx --nologo \
    --logger "trx;LogFileName=level-1.trx" --results-directory "$RAW/trx-level-1"
fi
if selected 2; then
  if [ "$CONTAINER_ENGINE" = none ]; then block 2 "no container engine available (Docker is required by Testcontainers)"
  else run_level 2 level-2_integration-test.log env AERS_RUN_INTEGRATION_TESTS=1 dotnet test SE122.slnx --nologo \
    --logger "trx;LogFileName=level-2.trx" --results-directory "$RAW/trx-level-2"; fi
fi
if selected 3; then
  if [ "$SERVER_STATE" != running ]; then block 3 "server not reachable at $BASE_URL"
  elif [ -z "${AERS_REGISTRATION_KEY:-}" ]; then block 3 "AERS_REGISTRATION_KEY is not set"
  else run_level 3 level-3-agent-simulation.log "$SCRIPT_DIR/level3-agent-simulation.sh" --base-url "$BASE_URL"; fi
fi
if selected 4; then
  if [ "$SERVER_STATE" != running ]; then block 4 "server not reachable at $BASE_URL"
  elif [ -z "${AERS_REGISTRATION_KEY:-}" ]; then block 4 "AERS_REGISTRATION_KEY is not set"
  else run_level 4 level-4-manual-scenarios.log "$SCRIPT_DIR/manual-cases.sh" --base-url "$BASE_URL"; fi
fi

DIRTY=false; [ -n "$(git status --porcelain 2>/dev/null || true)" ] && DIRTY=true
{
  printf '{\n'
  printf '  "runId": "%s",\n  "dateUtc": "%s",\n' "$RUN_ID" "$(now_utc)"
  printf '  "gitCommit": "%s",\n  "gitDirty": %s,\n' "$(git rev-parse HEAD 2>/dev/null || echo unknown)" "$DIRTY"
  printf '  "os": "%s",\n  "dotnetVersion": "%s",\n' "$(json_escape "$(uname -srm)")" "$(dotnet --version 2>/dev/null || echo unknown)"
  printf '  "containerEngine": "%s",\n  "containerEngineVersion": "%s",\n' "$CONTAINER_ENGINE" "$(json_escape "$ENGINE_VERSION")"
  printf '  "serverBaseUrl": "%s",\n  "server": "%s",\n' "$BASE_URL" "$SERVER_STATE"
  printf '  "serverSettings": "unknown",\n'
  printf '  "env": { "AERS_RUN_INTEGRATION_TESTS": "%s" },\n' "level 2 only"
  printf '  "commands": ['
  for index in "${!COMMANDS[@]}"; do printf '%s"%s"' "$([ "$index" -gt 0 ] && echo ', ')" "$(json_escape "${COMMANDS[$index]}")"; done
  printf ']\n}\n'
} > "$RUN_DIR/run-info.json"

dotnet run --project "$ROOT/tools/EvidenceReport" -c Release -- --run-dir "$RUN_DIR"

if grep -rE 'aers_[A-Za-z0-9_-]{20,}' "$RUN_DIR" >/dev/null 2>&1; then echo "ERROR: a credential-like string was found in $RUN_DIR" >&2; exit 1; fi
echo "evidence written to $RUN_DIR"
for file in "$STATUS"/level-*.exit; do [ -e "$file" ] || continue; [ "$(cat "$file")" = 0 ] || exit 1; done
exit 0
