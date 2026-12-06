#!/usr/bin/env bash
# Restarts Redis of the compose stack. The compose Redis has no persistence, so connection mappings, liveness keys and counters
# are lost; each AERS instance re-creates its liveness key and re-binds its live connections within one liveness tick.
#
# Usage: scripts/chaos/restart-redis.sh
# Exit code: 0 Redis healthy again and /health answers 200, 1 recovery failed, 2 missing prerequisite.
set -euo pipefail
source "$(dirname "${BASH_SOURCE[0]}")/_common.sh"
require_docker

echo "== restarting redis"
"${COMPOSE[@]}" restart redis
wait_for "redis to become healthy" 60 service_healthy redis
wait_for "the load balancer /health to answer 200 again" 60 health_ok
echo "Redis is back and the instances report healthy."
