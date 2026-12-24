#!/usr/bin/env bash
# Failure drill of the multi-instance stack (task T-10): starts the demo-profile compose stack, runs every multi-instance scenario
# (lb-distribution, scale-smoke, instance-failover, caller-failover, redis-restart), runs the Redis and PostgreSQL chaos scripts,
# collects "docker compose logs --no-color" per service into note/<run>/evidence/raw/, tears the stack down and exits with the result.
#
# Usage: scripts/chaos/run-drill.sh [--no-build] [--run-id ID] [--keep]
#   --no-build   do not pass --build to "docker compose up" (the image aers/api:local must exist)
#   --run-id     name of the folder under note/ (default: drill-<UTC timestamp>)
#   --keep       leave the stack running when the script ends
# If deploy/.env is missing, throw-away values are used for this run only.
# Exit code: 0 every scenario passed, 1 something failed, 2 usage or missing prerequisite (docker, dotnet, curl).
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

BUILD=true
KEEP=false
RUN_ID="drill-$(date -u +%Y%m%dT%H%M%SZ)"
while [ $# -gt 0 ]; do
  case "$1" in
    --no-build) BUILD=false ;;
    --keep) KEEP=true ;;
    --run-id) shift; RUN_ID="${1:?--run-id needs a value}" ;;
    -h|--help) sed -n '2,13p' "${BASH_SOURCE[0]}"; exit 0 ;;
    *) echo "Unknown argument: $1" >&2; exit 2 ;;
  esac
  shift
done

for tool in docker dotnet curl; do
  command -v "$tool" >/dev/null 2>&1 || { echo "Missing prerequisite: $tool" >&2; exit 2; }
done

TEMP_ENV=""
if [ ! -f "$ROOT/deploy/.env" ]; then
  TEMP_ENV="$(mktemp)"
  {
    echo "AERS_REGISTRATION_KEY=drill-$(head -c 24 /dev/urandom | od -An -tx1 | tr -d ' \n')"
    echo "POSTGRES_PASSWORD=drill-$(head -c 12 /dev/urandom | od -An -tx1 | tr -d ' \n')"
    echo "REDIS_PASSWORD=$(head -c 32 /dev/urandom | od -An -tx1 | tr -d ' \n')"
  } > "$TEMP_ENV"
  export AERS_COMPOSE_ENV_FILE="$TEMP_ENV"
fi
ENV_FILE="${AERS_COMPOSE_ENV_FILE:-$ROOT/deploy/.env}"
export AERS_COMPOSE_FILES="${AERS_COMPOSE_FILES:-deploy/docker-compose.yml;deploy/docker-compose.demo.yml}"
export AERS_COMPOSE_DIR="$ROOT"
source "$ROOT/scripts/chaos/_common.sh"

REGISTRATION_KEY="$(sed -n 's/^AERS_REGISTRATION_KEY=//p' "$ENV_FILE" | head -n 1)"
[ -n "$REGISTRATION_KEY" ] || { echo "AERS_REGISTRATION_KEY is empty in $ENV_FILE" >&2; exit 2; }
export AERS_REGISTRATION_KEY="$REGISTRATION_KEY"

EVIDENCE="$ROOT/note/$RUN_ID/evidence"
mkdir -p "$EVIDENCE/raw"
SCENARIO_LOG="$EVIDENCE/raw/scenarios-multi.log"

collect_and_stop() {
  local code=$?
  trap - EXIT
  echo "== collecting logs into $EVIDENCE/raw"
  for service in postgres redis migrator aers-1 aers-2 lb; do
    "${COMPOSE[@]}" logs --no-color "$service" 2>&1 | sed -E 's/aers_[A-Za-z0-9_-]{8,}/aers_<redacted>/g' > "$EVIDENCE/raw/compose-$service.log" || true
  done
  if [ "$KEEP" = true ]; then
    echo "Stack left running (--keep)."
  else
    "${COMPOSE[@]}" down -v --remove-orphans >/dev/null 2>&1 || true
  fi
  [ -z "$TEMP_ENV" ] || rm -f "$TEMP_ENV"
  if [ "$code" -eq 0 ]; then echo "DRILL PASS (evidence: note/$RUN_ID/evidence)"; else echo "DRILL FAIL (exit $code, evidence: note/$RUN_ID/evidence)" >&2; fi
  exit "$code"
}
trap collect_and_stop EXIT

echo "== starting the demo-profile stack"
if [ "$BUILD" = true ]; then "${COMPOSE[@]}" up --build -d; else "${COMPOSE[@]}" up -d; fi
wait_for "the load balancer /health to answer 200" 180 health_ok

echo "== multi-instance scenarios"
export Aers__BaseUrl="$LB_URL/" Aers__RegistrationKey="$REGISTRATION_KEY"
export AERS_COMPOSE_ENV_FILE="$ENV_FILE"
set +e
dotnet run --project "$ROOT/src/AERS.DummyAgent" -c Release -- scenario multi 2>&1 | sed -E 's/aers_[A-Za-z0-9_-]{8,}/aers_<redacted>/g' | tee "$SCENARIO_LOG"
SCENARIOS=${PIPESTATUS[0]}
set -e

echo "== chaos scripts"
CHAOS=0
bash "$ROOT/scripts/chaos/restart-redis.sh" 2>&1 | tee "$EVIDENCE/raw/chaos-restart-redis.log" || CHAOS=1
bash "$ROOT/scripts/chaos/pause-postgres.sh" 2>&1 | tee "$EVIDENCE/raw/chaos-pause-postgres.log" || CHAOS=1

if [ "$SCENARIOS" -ne 0 ] || [ "$CHAOS" -ne 0 ]; then
  echo "scenarios exit code: $SCENARIOS, chaos scripts: $CHAOS" >&2
  exit 1
fi
