#!/usr/bin/env bash
# Smoke test of the compose stack (task T-08): build, start, wait for the load balancer, register an agent through it, call
# GET /agents, prove that both AERS instances answer, prove that the balancer survives the loss of aers-1, tear down.
#
# Usage:
#   scripts/deploy/smoke.sh [--keep] [--no-build] [--demo] [--lb-url URL]
#
#   --keep       leave the stack running (and keep volumes) when the script ends
#   --no-build   start without "--build" (the image aers/api:local must already exist)
#   --demo       also apply deploy/docker-compose.demo.yml (demo server profile)
#   --lb-url     base URL of the load balancer (default http://localhost:${AERS_LB_PORT:-8080})
#
# If deploy/.env does not exist, throw-away values are generated for this run only (nothing is written into the repository).
# Exit code: 0 all checks passed, 1 a check failed, 2 usage or missing prerequisite.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
KEEP=false
BUILD=true
DEMO=false
LB_URL=""

while [ $# -gt 0 ]; do
  case "$1" in
    --keep) KEEP=true ;;
    --no-build) BUILD=false ;;
    --demo) DEMO=true ;;
    --lb-url) shift; LB_URL="${1:?--lb-url needs a value}" ;;
    -h|--help) sed -n '2,15p' "${BASH_SOURCE[0]}"; exit 0 ;;
    *) echo "Unknown argument: $1" >&2; exit 2 ;;
  esac
  shift
done

for tool in docker curl sed grep sort wc; do
  command -v "$tool" >/dev/null 2>&1 || { echo "Missing prerequisite: $tool" >&2; exit 2; }
done

TEMP_ENV=""
TEMP_BODY=""
RESPONSE_FILE=""
COMPOSE=(docker compose -f "$ROOT/deploy/docker-compose.yml")
if [ "$DEMO" = true ]; then
  COMPOSE+=(-f "$ROOT/deploy/docker-compose.demo.yml")
fi

REGISTRATION_KEY=""
if [ -f "$ROOT/deploy/.env" ]; then
  REGISTRATION_KEY="$(sed -n 's/^AERS_REGISTRATION_KEY=//p' "$ROOT/deploy/.env" | head -n 1)"
  [ -n "$REGISTRATION_KEY" ] || { echo "AERS_REGISTRATION_KEY is empty in deploy/.env" >&2; exit 2; }
else
  TEMP_ENV="$(mktemp)"
  REGISTRATION_KEY="smoke-$(head -c 24 /dev/urandom | od -An -tx1 | tr -d ' \n')"
  {
    echo "AERS_REGISTRATION_KEY=$REGISTRATION_KEY"
    echo "POSTGRES_PASSWORD=smoke-$(head -c 12 /dev/urandom | od -An -tx1 | tr -d ' \n')"
    echo "REDIS_PASSWORD=$(head -c 32 /dev/urandom | od -An -tx1 | tr -d ' \n')"
  } > "$TEMP_ENV"
  COMPOSE+=(--env-file "$TEMP_ENV")
fi

if [ -z "$LB_URL" ]; then
  PORT="$(sed -n 's/^AERS_LB_PORT=//p' "$ROOT/deploy/.env" 2>/dev/null | head -n 1 || true)"
  LB_URL="http://localhost:${PORT:-${AERS_LB_PORT:-8080}}"
fi

cleanup() {
  local code=$?
  if [ "$KEEP" = true ]; then
    echo "Stack left running (--keep). Stop it with: docker compose -f deploy/docker-compose.yml down -v"
  else
    "${COMPOSE[@]}" down -v --remove-orphans >/dev/null 2>&1 || true
  fi
  [ -z "$TEMP_ENV" ] || rm -f "$TEMP_ENV"
  [ -z "$TEMP_BODY" ] || rm -f "$TEMP_BODY"
  [ -z "$RESPONSE_FILE" ] || rm -f "$RESPONSE_FILE"
  if [ "$code" -eq 0 ]; then echo "SMOKE PASS"; else echo "SMOKE FAIL (exit $code)" >&2; fi
}
trap cleanup EXIT

fail() { echo "FAIL: $*" >&2; exit 1; }
step() { echo "== $*"; }

# instance_of <path> <api key>: prints "<http status> <X-Aers-Instance>" for one GET through the load balancer.
instance_of() {
  local headers status instance
  headers="$(curl -sS -o /dev/null -D - --max-time 5 -H "X-Api-Key: $2" "$LB_URL$1" 2>/dev/null || true)"
  status="$(printf '%s' "$headers" | sed -n '1s/^HTTP\/[0-9.]* \([0-9]*\).*/\1/p')"
  instance="$(printf '%s' "$headers" | tr -d '\r' | sed -n 's/^[Xx]-[Aa]ers-[Ii]nstance: *//p' | head -n 1)"
  echo "${status:-000} ${instance:-none}"
}

step "build and start the stack"
if [ "$BUILD" = true ]; then
  "${COMPOSE[@]}" up --build -d
else
  "${COMPOSE[@]}" up -d
fi

step "wait for the load balancer ($LB_URL/lb-health) and for an instance behind it ($LB_URL/health)"
deadline=$((SECONDS + 180))
until [ "$(curl -s -o /dev/null -w '%{http_code}' --max-time 3 "$LB_URL/lb-health" || true)" = "200" ]; do
  [ "$SECONDS" -lt "$deadline" ] || fail "the load balancer did not become healthy within 180 s"
  sleep 2
done
until [ "$(curl -s -o /dev/null -w '%{http_code}' --max-time 3 "$LB_URL/health" || true)" = "200" ]; do
  [ "$SECONDS" -lt "$deadline" ] || fail "no AERS instance answered /health with 200 within 180 s"
  sleep 2
done

step "verify response headers and a safe 413 body"
HEADERS="$(curl -sS -D - -o /dev/null "$LB_URL/health")"
printf '%s' "$HEADERS" | grep -qi '^X-Content-Type-Options: nosniff' || fail "nosniff response header is missing"
printf '%s' "$HEADERS" | grep -qi '^Cache-Control: no-store' || fail "no-store response header is missing"
SERVER_HEADER="$(printf '%s' "$HEADERS" | sed -n 's/^[Ss]erver: *//p' | tr -d '\r' | head -n 1)"
if printf '%s' "$SERVER_HEADER" | grep -Eqi 'nginx/[0-9]|Kestrel'; then
  fail "the server response exposes a product version: $SERVER_HEADER"
fi
TEMP_BODY="$(mktemp)"
RESPONSE_FILE="$(mktemp)"
head -c 1048577 /dev/zero > "$TEMP_BODY"
STATUS="$(curl -sS -o "$RESPONSE_FILE" -w '%{http_code}' -X POST "$LB_URL/agents/register" \
  -H "X-Registration-Key: $REGISTRATION_KEY" -H 'Content-Type: application/json' --data-binary "@$TEMP_BODY")"
[ "$STATUS" = "413" ] || fail "oversized request returned HTTP $STATUS (expected 413)"
if grep -Eqi 'Exception|Kestrel|nginx/[0-9]' "$RESPONSE_FILE"; then
  fail "oversized request response contains exception details or a server version"
fi
rm -f "$TEMP_BODY" "$RESPONSE_FILE"
TEMP_BODY=""
RESPONSE_FILE=""
echo "PASS: global headers are present and an oversized request receives a sanitized 413"

step "register an agent through the load balancer"
DOMAIN="smoke$(head -c 4 /dev/urandom | od -An -tx1 | tr -d ' \n')"
BODY="{\"agentCard\":{\"name\":\"smoke-agent\",\"domain\":\"$DOMAIN\",\"description\":\"Smoke test agent\",\"ownerRef\":null,\"capabilities\":[{\"name\":\"echo\",\"description\":\"Echo\",\"inputSchema\":{\"type\":\"object\"},\"outputSchema\":{\"type\":\"object\"}}]}}"
RESPONSE_FILE="$(mktemp)"
STATUS="$(curl -sS -o "$RESPONSE_FILE" -w '%{http_code}' -X POST "$LB_URL/agents/register" \
  -H "X-Registration-Key: $REGISTRATION_KEY" -H 'Content-Type: application/json' --data-binary "$BODY")"
[ "$STATUS" = "201" ] || { rm -f "$RESPONSE_FILE"; fail "registration returned HTTP $STATUS (expected 201)"; }
API_KEY="$(sed -n 's/.*"apiKey":"\([^"]*\)".*/\1/p' "$RESPONSE_FILE")"
rm -f "$RESPONSE_FILE"
[ -n "$API_KEY" ] || fail "the registration response had no apiKey"
echo "registered an agent in domain $DOMAIN (api key not printed)"

step "GET /agents through the load balancer"
read -r STATUS INSTANCE <<<"$(instance_of /agents "$API_KEY")"
[ "$STATUS" = "200" ] || fail "GET /agents returned HTTP $STATUS (expected 200)"
echo "GET /agents -> 200, served by $INSTANCE"

step "20 requests: both instances must answer"
SEEN=""
for _ in $(seq 1 20); do
  read -r STATUS INSTANCE <<<"$(instance_of /agents "$API_KEY")"
  [ "$STATUS" = "200" ] || fail "a GET /agents returned HTTP $STATUS"
  SEEN="$SEEN$INSTANCE"$'\n'
done
DISTINCT="$(printf '%s' "$SEEN" | sort -u | grep -vc '^none$' || true)"
printf '%s' "$SEEN" | sort | uniq -c
[ "$DISTINCT" -ge 2 ] || fail "only $DISTINCT distinct X-Aers-Instance value(s) seen; expected 2 (is the header enabled?)"

step "stop aers-1: the load balancer must keep serving GET /agents through aers-2 within 10 s"
"${COMPOSE[@]}" stop aers-1 >/dev/null
deadline=$((SECONDS + 10))
consecutive=0
while [ "$consecutive" -lt 6 ]; do
  [ "$SECONDS" -lt "$deadline" ] || fail "the load balancer did not settle on aers-2 within 10 s"
  read -r STATUS INSTANCE <<<"$(instance_of /agents "$API_KEY")"
  if [ "$STATUS" = "200" ] && [ "$INSTANCE" = "aers-2" ]; then consecutive=$((consecutive + 1)); else consecutive=0; sleep 0.5; fi
done
echo "6 consecutive GETs answered by aers-2"
