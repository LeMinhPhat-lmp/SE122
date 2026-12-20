#!/usr/bin/env bash
# One command, one dated evidence folder (decision A72).
#
# Usage:  scripts/evidence/run-all.sh [--base-url URL] [--levels 0,1,2,3,4,5,6,7] [--out note]
# Env:    AERS_REGISTRATION_KEY  required for levels 3 and 4 (the key the running server was started with)
#         AERS_PG_CONTAINER, AERS_REDIS_CONTAINER, AERS_API_LOG  optional extras for level 4 (see manual-cases.sh)
# Levels: 0 build, 1 unit tests (no switch), 2 integration tests (AERS_RUN_INTEGRATION_TESTS=1, needs Docker),
#         3 agent simulation (needs a running server), 4 manual cases T1-T13 (needs a running server),
#         5 compose smoke (scripts/deploy/smoke.sh; needs Docker and deploy/docker-compose.yml),
#         6 failure drills (scripts/chaos/run-drill.sh; needs Docker and deploy/docker-compose.yml),
#         7 recursive demo (`aers demo recursive --json`; needs a running server with the demo profile and the demo command).
# Result: <out>/<yyyyMMdd-HHmmss>/ with run-info.json, evidence/raw/*.log and 00..07-*-result.md.
#         A level that cannot run (server stopped, Docker missing) is written as BLOCKED with the reason; levels 0-2 still run.
# Exit code: 0 when every executed level passed, 1 when one failed, 2 usage error. Credentials never reach a log (see common.sh).
set -euo pipefail
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
# shellcheck source=common.sh
source "$SCRIPT_DIR/common.sh"

BASE_URL="${AERS_BASE_URL:-http://localhost:5161}"; LEVELS="0,1,2,3,4,5,6,7"; OUT="$ROOT/note"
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

sanitize_command() {
  local text="$1"
  if [ -n "${AERS_REGISTRATION_KEY:-}" ]; then
    text="${text//"$AERS_REGISTRATION_KEY"/***}"
  fi
  printf '%s' "$text" | sed -E 's/(--registration-key[[:space:]]+)[^[:space:]]+/\1***/g; s/(AERS__RegistrationKey=)[^[:space:]]+/\1***/g'
}

# run_level <n> <log-name> <command...>: runs the command, redacts its output into the log, stores the exit code.
run_level() {
  local level="$1" log="$2"; shift 2
  COMMANDS+=("$(sanitize_command "$*")")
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
    --logger "trx" --results-directory "$RAW/trx-level-1"
fi
if selected 2; then
  if [ "$CONTAINER_ENGINE" = none ]; then block 2 "no container engine available (Docker is required by Testcontainers)"
  else run_level 2 level-2_integration-test.log env AERS_RUN_INTEGRATION_TESTS=1 dotnet test SE122.slnx --nologo \
    --logger "trx" --results-directory "$RAW/trx-level-2"; fi
fi
if selected 3; then
  if [ "$SERVER_STATE" != running ]; then block 3 "server not reachable at $BASE_URL"
  elif [ -z "${AERS_REGISTRATION_KEY:-}" ]; then block 3 "AERS_REGISTRATION_KEY is not set"
  else run_level 3 level-3-agent-simulation.log "$SCRIPT_DIR/level3-agent-simulation.sh" --base-url "$BASE_URL"; fi
fi
# Run level 7 while the demo-profile server at BASE_URL is still up (levels 5 and 6 manage and tear down the compose stack).
if selected 7; then
  if [ "$SERVER_STATE" != running ]; then block 7 "server not reachable at $BASE_URL. Run: dotnet run --project src/AERS.AgentConsole -- demo recursive --json"
  elif [ -z "${AERS_REGISTRATION_KEY:-}" ]; then block 7 "AERS_REGISTRATION_KEY is not set. Run: dotnet run --project src/AERS.AgentConsole -- demo recursive --json"
  elif [ ! -d "$ROOT/src/AERS.AgentConsole/Demo" ]; then block 7 "the demo command is not present in src/AERS.AgentConsole (task T-06). Run: dotnet run --project src/AERS.AgentConsole -- demo recursive --json"
  else
    COMMANDS+=("$(sanitize_command "AERS__RegistrationKey=*** dotnet run --project $ROOT/src/AERS.AgentConsole -c Release -- demo recursive --json --base-url $BASE_URL")")
    set +e
    AERS__RegistrationKey="$AERS_REGISTRATION_KEY" dotnet run --project "$ROOT/src/AERS.AgentConsole" -c Release -- demo recursive --json --base-url "$BASE_URL" 2>&1 | redact > "$RAW/level-7-recursive-demo.log"
    echo "${PIPESTATUS[0]}" > "$STATUS/level-7.exit"
    set -e
  fi
fi
if selected 4; then
  if [ "$SERVER_STATE" != running ]; then block 4 "server not reachable at $BASE_URL"
  elif [ -z "${AERS_REGISTRATION_KEY:-}" ]; then block 4 "AERS_REGISTRATION_KEY is not set"
  else
    AERS_LEVEL_START="$(now_utc)"
    AERS_EVIDENCE_RAW="$RAW"
    export AERS_LEVEL_START AERS_EVIDENCE_RAW
    run_level 4 level-4-manual-scenarios.log "$SCRIPT_DIR/manual-cases.sh" --base-url "$BASE_URL"
    unset AERS_LEVEL_START AERS_EVIDENCE_RAW
  fi
fi

# Levels 5 and 6 print one STEP marker from their exit code; the raw log keeps the full output of the script. A level whose
# prerequisite is missing is BLOCKED with the exact command for the owner, never PASS.
step_level() {
  local level="$1" id="$2" log="$3"; shift 3
  COMMANDS+=("$*")
  set +e
  { marker STEP "$id" START; "$@"; code=$?; if [ "$code" = 0 ]; then marker STEP "$id" RESULT PASS "exit code 0"; else marker STEP "$id" RESULT FAIL "exit code $code"; fi; marker STEP "$id" END; } 2>&1 | redact > "$RAW/$log"
  if grep -q "^STEP $id RESULT PASS" "$RAW/$log"; then echo 0 > "$STATUS/level-$level.exit"; else echo 1 > "$STATUS/level-$level.exit"; fi
  set -e
}

if selected 5; then
  if [ "$CONTAINER_ENGINE" = none ]; then block 5 "no container engine available. Run: scripts/deploy/smoke.sh"
  elif [ ! -f "$ROOT/deploy/docker-compose.yml" ] || [ ! -x "$ROOT/scripts/deploy/smoke.sh" ]; then block 5 "deploy/docker-compose.yml or scripts/deploy/smoke.sh is missing (task T-08). Run: scripts/deploy/smoke.sh"
  else step_level 5 compose-smoke level-5-compose-smoke.log "$ROOT/scripts/deploy/smoke.sh"; fi
fi
if selected 6; then
  if [ "$CONTAINER_ENGINE" = none ]; then block 6 "no container engine available. Run: scripts/chaos/run-drill.sh"
  elif [ ! -f "$ROOT/deploy/docker-compose.yml" ]; then block 6 "deploy/docker-compose.yml is missing (task T-08). Run: scripts/chaos/run-drill.sh"
  else step_level 6 failure-drill level-6-failure-drill.log "$ROOT/scripts/chaos/run-drill.sh" --run-id "drill-$RUN_ID"; fi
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
# Docs consistency: every test id mentioned in docs/*.md must exist in test/ (a failure is part of the exit code below).
DOCS_OK=true
dotnet run --project "$ROOT/tools/EvidenceReport" -c Release -- --check-docs --repo "$ROOT" 2>&1 | redact > "$RAW/docs-check.log" || true
grep -q "docs consistent" "$RAW/docs-check.log" || DOCS_OK=false

if grep -rE 'aers_[A-Za-z0-9_-]{8,}' "$RUN_DIR" >/dev/null 2>&1; then echo "ERROR: a credential-like string was found in $RUN_DIR" >&2; exit 1; fi
if [ -n "${AERS_REGISTRATION_KEY:-}" ] && grep -rF -- "$AERS_REGISTRATION_KEY" "$RUN_DIR" >/dev/null 2>&1; then echo "ERROR: the registration key was found in $RUN_DIR" >&2; exit 1; fi
echo "evidence written to $RUN_DIR"
$DOCS_OK || { echo "ERROR: docs mention test ids that no test defines (see $RAW/docs-check.log)" >&2; exit 1; }
for file in "$STATUS"/level-*.exit; do [ -e "$file" ] || continue; [ "$(cat "$file")" = 0 ] || exit 1; done
exit 0
