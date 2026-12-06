#!/usr/bin/env bash
# Shared helpers of the chaos scripts (task T-10). Source it; do not run it.
#
# Environment (all optional):
#   AERS_COMPOSE_FILES     compose files separated by ';' (default: deploy/docker-compose.yml;deploy/docker-compose.demo.yml)
#   AERS_COMPOSE_ENV_FILE  --env-file for compose (default: deploy/.env when it exists)
#   AERS_LB_URL            load balancer URL (default http://localhost:${AERS_LB_PORT:-8080})
set -euo pipefail

CHAOS_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
COMPOSE=(docker compose)

IFS=';' read -r -a CHAOS_FILES <<< "${AERS_COMPOSE_FILES:-deploy/docker-compose.yml;deploy/docker-compose.demo.yml}"
for file in "${CHAOS_FILES[@]}"; do
  COMPOSE+=(-f "$CHAOS_ROOT/$file")
done
if [ -n "${AERS_COMPOSE_ENV_FILE:-}" ]; then
  COMPOSE+=(--env-file "$AERS_COMPOSE_ENV_FILE")
elif [ -f "$CHAOS_ROOT/deploy/.env" ]; then
  COMPOSE+=(--env-file "$CHAOS_ROOT/deploy/.env")
fi

LB_URL="${AERS_LB_URL:-http://localhost:${AERS_LB_PORT:-8080}}"

require_docker() {
  command -v docker >/dev/null 2>&1 || { echo "Missing prerequisite: docker" >&2; exit 2; }
  docker compose version >/dev/null 2>&1 || { echo "Missing prerequisite: the docker compose plugin" >&2; exit 2; }
}

# wait_for <description> <timeout seconds> <command...>: polls once per second, fails with a message at the timeout.
wait_for() {
  local description="$1" timeout="$2" deadline
  shift 2
  deadline=$((SECONDS + timeout))
  until "$@" >/dev/null 2>&1; do
    [ "$SECONDS" -lt "$deadline" ] || { echo "Timed out after ${timeout}s waiting for: $description" >&2; return 1; }
    sleep 1
  done
}

health_ok() { [ "$(curl -s -o /dev/null -w '%{http_code}' --max-time 3 "$LB_URL/health" || true)" = "200" ]; }

service_healthy() {
  local id
  id="$("${COMPOSE[@]}" ps -q "$1")"
  [ -n "$id" ] && [ "$(docker inspect -f '{{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}' "$id")" = "healthy" ]
}
