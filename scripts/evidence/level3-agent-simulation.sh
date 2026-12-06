#!/usr/bin/env bash
# Level 3: agent simulation against a running AERS.
#
# Usage:  scripts/evidence/level3-agent-simulation.sh [--base-url URL]
# Env:    AERS_REGISTRATION_KEY (required).
# Behavior: when the Dummy Agent has the real scenario runner (task T-05: `scenario list` succeeds) it runs `scenario all`;
#           until then it runs the existing S1/S2 serve+call flows. S9 (JobHunt registration and discovery) always runs and
#           prints every registration response (agentId only, never the key) and the discovery result (agent and capability names).
# Output: "SCENARIO <id> START|RESULT <PASS|FAIL> <reason>|END" markers. Exit 0 when no scenario FAILED, 1 otherwise, 2 usage, 3 server down.
set -euo pipefail
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
# shellcheck source=common.sh
source "$SCRIPT_DIR/common.sh"

BASE_URL="${AERS_BASE_URL:-http://localhost:5161}"
while [ $# -gt 0 ]; do
  case "$1" in
    --base-url) BASE_URL="$2"; shift 2 ;;
    *) echo "unknown argument: $1" >&2; exit 2 ;;
  esac
done
BASE_URL="${BASE_URL%/}"
REGISTRATION_KEY="${AERS_REGISTRATION_KEY:-}"
[ -n "$REGISTRATION_KEY" ] || { echo "AERS_REGISTRATION_KEY is required" >&2; exit 2; }
server_up "$BASE_URL" || { echo "server not reachable at $BASE_URL" >&2; exit 3; }
command -v python3 >/dev/null || { echo "python3 is required" >&2; exit 2; }

FAILED=0
export Aers__BaseUrl="$BASE_URL/" Aers__RegistrationKey="$REGISTRATION_KEY"
DUMMY=(dotnet run --project "$ROOT/src/AERS.DummyAgent" --)

if "${DUMMY[@]}" scenario list >/dev/null 2>&1; then
  SCENARIO_TMP="$(mktemp)"
  set +e
  "${DUMMY[@]}" scenario all 2>&1 | redact | tee "$SCENARIO_TMP"
  SCENARIO_EXIT="${PIPESTATUS[0]}"
  set -e
  if [ "$SCENARIO_EXIT" -ne 0 ]; then
    FAILED=1
  fi
  while IFS= read -r line; do
    if [[ "$line" =~ ^(PASS|FAIL|SKIP|UNVERIFIED)[[:space:]]+([a-z0-9-]+):[[:space:]]*(.*)$ ]]; then
      verdict="${BASH_REMATCH[1]}"
      name="${BASH_REMATCH[2]}"
      reason="${BASH_REMATCH[3]}"
      marker SCENARIO "$name" START
      marker SCENARIO "$name" RESULT "$verdict $reason"
      marker SCENARIO "$name" END
    fi
  done < "$SCENARIO_TMP"
  rm -f "$SCENARIO_TMP"
else
  DOMAIN="sim$(head -c 6 /dev/urandom | od -An -tx1 | tr -d ' \n')"
  marker SCENARIO S1-echo START
  "${DUMMY[@]}" serve --name "S1 target" --domain "$DOMAIN" --capability echo 2>&1 | redact &
  SERVE_PID=$!; sleep 6
  if out=$("${DUMMY[@]}" call --domain "$DOMAIN" --capability echo --input '{"message":"hi"}' --timeout 15 2>&1 | redact); then
    echo "$out"; marker SCENARIO S1-echo RESULT PASS "call completed"
  else echo "$out"; marker SCENARIO S1-echo RESULT FAIL "call failed"; FAILED=1; fi
  kill "$SERVE_PID" 2>/dev/null || true; wait "$SERVE_PID" 2>/dev/null || true
  marker SCENARIO S1-echo END
fi

# ---- S9: JobHunt registration and discovery -------------------------------------------------------------------------
marker SCENARIO S9-jobhunt START
S9_OK=1; declare -a S9_IDS=() S9_KEYS=(); FIRST_KEY=""
for card in job-search cv-analysis company-research recommendation; do
  response=$(curl -sS -w '\n%{http_code}' -X POST "$BASE_URL/agents/register" -H "X-Registration-Key: $REGISTRATION_KEY" \
    -H 'Content-Type: application/json' --data-binary "@$ROOT/agents/jobhunt/$card.agent-card.json")
  status=$(echo "$response" | tail -n 1); body=$(echo "$response" | sed '$d')
  if [ "$status" = 201 ]; then
    read -r id key < <(echo "$body" | python3 -c 'import json,sys; d=json.load(sys.stdin); print(d["agentId"], d["apiKey"])')
    S9_IDS+=("$id"); S9_KEYS+=("$key"); [ -n "$FIRST_KEY" ] || FIRST_KEY="$key"
    echo "S9 registered $card: HTTP 201 agentId=$id"
  else echo "S9 registered $card: HTTP $status"; S9_OK=0; fi
done
if [ -n "$FIRST_KEY" ]; then
  # Discovery needs an Agent API key (not the registration key).
  discovery=$(curl -sS -w '\n%{http_code}' "$BASE_URL/agents?domain=jobhunt" -H "X-Api-Key: $FIRST_KEY")
  dstatus=$(echo "$discovery" | tail -n 1)
  echo "S9 discovery: HTTP $dstatus"
  echo "$discovery" | sed '$d' | python3 -c '
import json, sys
for agent in json.load(sys.stdin)["agents"]:
    print("S9 discovered", agent["name"], "capabilities=" + ",".join(c["name"] for c in agent["capabilities"]))'
  names=$(echo "$discovery" | sed '$d' | python3 -c 'import json,sys; print(" ".join(sorted(a["name"] for a in json.load(sys.stdin)["agents"])))')
  [ "$dstatus" = 200 ] || S9_OK=0
  for expected in "Job Search" "CV Analysis" "Company Research" "Recommendation"; do
    echo "$names" | grep -qi "${expected%% *}" || { echo "S9 missing agent matching '$expected'"; S9_OK=0; }
  done
fi
for index in "${!S9_IDS[@]}"; do
  curl -sS -o /dev/null -X DELETE "$BASE_URL/agents/${S9_IDS[$index]}" -H "X-Api-Key: ${S9_KEYS[$index]}" || true
done
if [ "$S9_OK" = 1 ]; then marker SCENARIO S9-jobhunt RESULT PASS "4 registrations (201) and a discovery result with the 4 agents"
else marker SCENARIO S9-jobhunt RESULT FAIL "registration or discovery did not return the expected result"; FAILED=1; fi
marker SCENARIO S9-jobhunt END
exit "$FAILED"
