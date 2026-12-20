#!/usr/bin/env bash
# Validate dashboard and alert metric names, Prometheus rules, and Prometheus configuration.
#
# Usage: scripts/observability/validate.sh [--help]
# Exit codes: 0 checks passed, 1 validation failed, 3 blocked by a missing prerequisite.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
PROMETHEUS_IMAGE="prom/prometheus@sha256:63805ebb8d2b3920190daf1cb14a60871b16fd38bed42b857a3182bc621f4996"

case "${1:-}" in
  "") ;;
  -h|--help)
    sed -n '2,5p' "${BASH_SOURCE[0]}"
    exit 0
    ;;
  *)
    echo "Usage: scripts/observability/validate.sh [--help]" >&2
    exit 2
    ;;
esac

for tool in python3 docker; do
  command -v "$tool" >/dev/null 2>&1 || { echo "BLOCKED: missing prerequisite $tool" >&2; exit 3; }
done
docker info >/dev/null 2>&1 || { echo "BLOCKED: Docker daemon is unavailable" >&2; exit 3; }

python3 "$ROOT/scripts/observability/check-dashboards.py" --root "$ROOT"
docker run --rm --entrypoint promtool \
  -v "$ROOT/deploy/observability:/etc/prometheus:ro" \
  "$PROMETHEUS_IMAGE" check rules /etc/prometheus/alerts.yml
docker run --rm --entrypoint promtool \
  -v "$ROOT/deploy/observability:/etc/prometheus:ro" \
  "$PROMETHEUS_IMAGE" check config /etc/prometheus/prometheus.yml
