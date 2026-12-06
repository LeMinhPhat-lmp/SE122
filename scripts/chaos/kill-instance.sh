#!/usr/bin/env bash
# Kills one AERS instance of the compose stack abruptly (SIGKILL: no graceful shutdown), waits until the load balancer still
# answers through the survivors, and optionally starts the instance again.
#
# Usage: scripts/chaos/kill-instance.sh <aers-1|aers-2|...> [--restart]
# Exit code: 0 done, 1 the load balancer did not recover, 2 usage or missing prerequisite.
set -euo pipefail
source "$(dirname "${BASH_SOURCE[0]}")/_common.sh"

SERVICE="${1:-}"
RESTART=false
[ -n "$SERVICE" ] || { sed -n '2,7p' "${BASH_SOURCE[0]}" >&2; exit 2; }
[ "${2:-}" != "--restart" ] || RESTART=true
require_docker

echo "== killing $SERVICE"
"${COMPOSE[@]}" kill "$SERVICE"
wait_for "the load balancer to answer /health through a surviving instance" 30 health_ok
echo "The load balancer still answers /health."

if [ "$RESTART" = true ]; then
  echo "== starting $SERVICE again"
  "${COMPOSE[@]}" start "$SERVICE"
  wait_for "$SERVICE to become healthy" 90 service_healthy "$SERVICE"
  echo "$SERVICE is healthy."
fi
