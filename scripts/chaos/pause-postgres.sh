#!/usr/bin/env bash
# Pauses PostgreSQL (docker pause) for a while and proves two things (contract A93):
#   1. during the pause, requests fail (500/503 or time out) - they never report success for uncommitted work;
#   2. nothing committed before the pause is lost, and the system works again after "docker unpause".
#
# Usage: scripts/chaos/pause-postgres.sh [seconds paused, default 8]
# Needs the stack to be running with AERS_REGISTRATION_KEY available (deploy/.env or the environment).
# Exit code: 0 both properties hold, 1 a property failed, 2 usage or missing prerequisite.
set -euo pipefail
source "$(dirname "${BASH_SOURCE[0]}")/_common.sh"
require_docker
command -v curl >/dev/null 2>&1 || { echo "Missing prerequisite: curl" >&2; exit 2; }

PAUSE="${1:-8}"
KEY="${AERS_REGISTRATION_KEY:-}"
if [ -z "$KEY" ] && [ -f "$CHAOS_ROOT/deploy/.env" ]; then
  KEY="$(sed -n 's/^AERS_REGISTRATION_KEY=//p' "$CHAOS_ROOT/deploy/.env" | head -n 1)"
fi
[ -n "$KEY" ] || { echo "AERS_REGISTRATION_KEY is not set" >&2; exit 2; }

POSTGRES_ID="$("${COMPOSE[@]}" ps -q postgres)"
[ -n "$POSTGRES_ID" ] || { echo "The postgres container is not running" >&2; exit 2; }

paused=false
cleanup() { [ "$paused" = false ] || docker unpause "$POSTGRES_ID" >/dev/null 2>&1 || true; }
trap cleanup EXIT

register() {
  local name="$1" out="$2"
  curl -sS -o "$out" -w '%{http_code}' --max-time 6 -X POST "$LB_URL/agents/register" \
    -H "X-Registration-Key: $KEY" -H 'Content-Type: application/json' \
    --data-binary "{\"agentCard\":{\"name\":\"$name\",\"domain\":\"pause$$\",\"description\":\"pause drill\",\"ownerRef\":null,\"capabilities\":[{\"name\":\"echo\",\"description\":\"e\",\"inputSchema\":{\"type\":\"object\"},\"outputSchema\":{\"type\":\"object\"}}]}}" \
    || echo "000"
}

echo "== registering an agent before the pause (must be committed)"
BEFORE_OUT="$(mktemp)"
[ "$(register before "$BEFORE_OUT")" = "201" ] || { echo "FAIL: registration before the pause did not return 201" >&2; exit 1; }
BEFORE_ID="$(sed -n 's/.*"agentId":"\([^"]*\)".*/\1/p' "$BEFORE_OUT")"
BEFORE_KEY="$(sed -n 's/.*"apiKey":"\([^"]*\)".*/\1/p' "$BEFORE_OUT")"
rm -f "$BEFORE_OUT"
[ -n "$BEFORE_ID" ] && [ -n "$BEFORE_KEY" ] || { echo "FAIL: no agentId/apiKey in the response" >&2; exit 1; }

echo "== pausing postgres for ${PAUSE}s"
docker pause "$POSTGRES_ID" >/dev/null
paused=true
DURING_OUT="$(mktemp)"
DURING="$(register during "$DURING_OUT")"
rm -f "$DURING_OUT"
echo "registration during the pause: HTTP $DURING (expected 000/500/503, never 201)"
[ "$DURING" != "201" ] || { echo "FAIL: a registration succeeded while the database was paused" >&2; exit 1; }
sleep "$PAUSE"

echo "== unpausing postgres"
docker unpause "$POSTGRES_ID" >/dev/null
paused=false
wait_for "the load balancer /health to answer 200 again" 60 health_ok

echo "== the agent committed before the pause must still exist"
wait_for "GET /agents/$BEFORE_ID to return 200" 30 \
  bash -c "[ \"\$(curl -s -o /dev/null -w '%{http_code}' --max-time 5 -H 'X-Api-Key: $BEFORE_KEY' '$LB_URL/agents/$BEFORE_ID')\" = 200 ]"

echo "== a new registration works again"
AFTER_OUT="$(mktemp)"
AFTER="$(register after "$AFTER_OUT")"
rm -f "$AFTER_OUT"
[ "$AFTER" = "201" ] || { echo "FAIL: registration after the unpause returned HTTP $AFTER" >&2; exit 1; }
echo "PAUSE DRILL PASS"
