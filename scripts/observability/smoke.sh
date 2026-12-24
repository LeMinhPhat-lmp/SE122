#!/usr/bin/env bash
# Start the AERS monitoring stack, run a recursive task chain, and verify metrics, dashboards, targets, and traces.
#
# Usage: scripts/observability/smoke.sh [--no-build] [--help]
# Exit codes: 0 all checks passed, 1 a check failed, 2 invalid invocation, 3 blocked by a missing prerequisite.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$ROOT"
BASE_COMPOSE="$ROOT/deploy/docker-compose.yml"
OBS_COMPOSE="$ROOT/deploy/docker-compose.observability.yml"
DEMO_COMPOSE="$ROOT/deploy/docker-compose.demo.yml"
LB_URL="http://localhost:8080"
PROMETHEUS_URL="http://127.0.0.1:9090"
GRAFANA_URL="http://127.0.0.1:3000"
JAEGER_URL="http://127.0.0.1:16686"
TEMP_ENV=""
WORK=""
BUILD=true

while [ "$#" -gt 0 ]; do
  case "$1" in
    --no-build) BUILD=false ;;
    -h|--help)
      sed -n '2,5p' "${BASH_SOURCE[0]}"
      exit 0
      ;;
    *)
      echo "Usage: scripts/observability/smoke.sh [--no-build] [--help]" >&2
      exit 2
      ;;
  esac
  shift
done

for tool in docker curl python3 head od tr; do
  command -v "$tool" >/dev/null 2>&1 || { echo "BLOCKED: missing prerequisite $tool" >&2; exit 3; }
done
docker info >/dev/null 2>&1 || { echo "BLOCKED: Docker daemon is unavailable" >&2; exit 3; }
if [ "$BUILD" = false ] && ! docker image inspect aers/api:local >/dev/null 2>&1; then
  echo "BLOCKED: aers/api:local is not built; omit --no-build or build the API image first" >&2
  exit 3
fi

if command -v mise >/dev/null 2>&1; then
  DOTNET=(mise exec -- dotnet)
elif command -v dotnet >/dev/null 2>&1; then
  DOTNET=(dotnet)
else
  echo "BLOCKED: install dotnet or make it available through mise" >&2
  exit 3
fi

if [ -f "$ROOT/deploy/.env" ]; then
  ENV_FILE="$ROOT/deploy/.env"
else
  TEMP_ENV="$(mktemp)"
  {
    printf 'AERS_REGISTRATION_KEY=smoke-%s\n' "$(head -c 24 /dev/urandom | od -An -tx1 | tr -d ' \n')"
    printf 'POSTGRES_PASSWORD=smoke-%s\n' "$(head -c 12 /dev/urandom | od -An -tx1 | tr -d ' \n')"
    printf 'REDIS_PASSWORD=%s\n' "$(head -c 32 /dev/urandom | od -An -tx1 | tr -d ' \n')"
    printf 'GRAFANA_ADMIN_PASSWORD=smoke-%s\n' "$(head -c 12 /dev/urandom | od -An -tx1 | tr -d ' \n')"
  } > "$TEMP_ENV"
  chmod 600 "$TEMP_ENV"
  ENV_FILE="$TEMP_ENV"
fi

env_value() {
  sed -n "s/^$1=//p" "$ENV_FILE" | head -n 1 | tr -d '\r'
}

REGISTRATION_KEY="$(env_value AERS_REGISTRATION_KEY)"
GRAFANA_PASSWORD="$(env_value GRAFANA_ADMIN_PASSWORD)"
if [ -z "$REGISTRATION_KEY" ] || [ -z "$GRAFANA_PASSWORD" ] || [ -z "$(env_value POSTGRES_PASSWORD)" ] || [ -z "$(env_value REDIS_PASSWORD)" ]; then
  echo "FAIL: deploy/.env must set AERS_REGISTRATION_KEY, POSTGRES_PASSWORD, REDIS_PASSWORD, and GRAFANA_ADMIN_PASSWORD" >&2
  exit 2
fi

COMPOSE=(docker compose -p aers-observability-smoke --env-file "$ENV_FILE" -f "$BASE_COMPOSE" -f "$DEMO_COMPOSE" -f "$OBS_COMPOSE")
WORK="$(mktemp -d)"

cleanup() {
  local code=$?
  "${COMPOSE[@]}" down -v --remove-orphans >/dev/null 2>&1 || true
  [ -z "$TEMP_ENV" ] || rm -f "$TEMP_ENV"
  [ -z "$WORK" ] || rm -rf "$WORK"
  if [ "$code" -eq 0 ]; then
    echo "OBSERVABILITY SMOKE PASS"
  else
    echo "OBSERVABILITY SMOKE FAIL (exit $code)" >&2
  fi
}
trap cleanup EXIT

fail() { echo "FAIL: $*" >&2; exit 1; }
http_code() { curl -sS -o /dev/null -w '%{http_code}' --max-time 5 "$1" 2>/dev/null || true; }

step() { echo "== $*"; }

step "validate dashboard metrics and Prometheus configuration"
"$ROOT/scripts/observability/validate.sh"

step "start base, demo, and observability Compose files"
if [ "$BUILD" = true ]; then
  "${COMPOSE[@]}" up --build -d
else
  "${COMPOSE[@]}" up -d
fi

step "wait for the load balancer and monitoring UIs"
deadline=$((SECONDS + 300))
until [ "$(http_code "$LB_URL/health")" = "200" ] \
  && [ "$(http_code "$PROMETHEUS_URL/-/ready")" = "200" ] \
  && [ "$(http_code "$GRAFANA_URL/api/health")" = "200" ] \
  && [ "$(http_code "$JAEGER_URL/api/services")" = "200" ]; do
  [ "$SECONDS" -lt "$deadline" ] || fail "the stack did not become ready within 300 seconds"
  sleep 3
done

step "run the depth-2 recursive demo to emit a multi-span task trace"
if ! AERS__RegistrationKey="$REGISTRATION_KEY" "${DOTNET[@]}" run \
  --project "$ROOT/src/AERS.AgentConsole" --configuration Release -- \
  demo recursive --act 3 --base-url "$LB_URL" --json >"$WORK/demo.json" 2>"$WORK/demo.stderr"; then
  echo "The recursive demo failed; inspect the local smoke run before retrying." >&2
  fail "aers demo recursive --act 3 returned non-zero"
fi

step "verify every configured Prometheus target is up"
deadline=$((SECONDS + 40))
while true; do
  curl -fsS "$PROMETHEUS_URL/api/v1/targets?state=active" > "$WORK/targets.json"
  if python3 - "$WORK/targets.json" <<'PY'
import json
import sys

targets = json.load(open(sys.argv[1], encoding="utf-8"))["data"]["activeTargets"]
expected = {"aers", "redis-exporter", "postgres-exporter", "cadvisor", "prometheus"}
jobs = {target["labels"].get("job") for target in targets}
down = [target for target in targets if target.get("health") != "up"]
aers = [target for target in targets if target["labels"].get("job") == "aers"]
missing = expected - jobs
if not missing and not down and len(aers) >= 2:
    raise SystemExit(0)
PY
  then
    break
  fi
  if [ "$SECONDS" -ge "$deadline" ]; then
    python3 - "$WORK/targets.json" <<'PY'
import json
import sys

targets = json.load(open(sys.argv[1], encoding="utf-8"))["data"]["activeTargets"]
expected = {"aers", "redis-exporter", "postgres-exporter", "cadvisor", "prometheus"}
jobs = {target["labels"].get("job") for target in targets}
down = [target for target in targets if target.get("health") != "up"]
aers = [target for target in targets if target["labels"].get("job") == "aers"]
missing = expected - jobs
print(f"missing jobs={sorted(missing)}, AERS targets={len(aers)}, down={[(t['labels'].get('job'), t['scrapeUrl'], t.get('health')) for t in down]}", file=sys.stderr)
raise SystemExit(1)
PY
    fail "Prometheus targets did not become healthy within 40 seconds"
  fi
  sleep 2
done

step "verify AERS task metrics were recorded"
deadline=$((SECONDS + 30))
until curl -fsS -G --data-urlencode 'query=sum(aers_tasks_created_total)' \
  "$PROMETHEUS_URL/api/v1/query" > "$WORK/tasks.json" \
  && python3 - "$WORK/tasks.json" <<'PY'
import json
import sys

response = json.load(open(sys.argv[1], encoding="utf-8"))
values = response["data"]["result"]
if response["status"] != "success" or not values or sum(float(item["value"][1]) for item in values) <= 0:
    raise SystemExit(1)
PY
do
  [ "$SECONDS" -lt "$deadline" ] || fail "aers_tasks_created_total stayed absent or zero for 30 seconds"
  sleep 2
done

step "verify Grafana health and provisioned dashboards"
curl -fsS "$GRAFANA_URL/api/health" > "$WORK/grafana-health.json"
python3 - "$WORK/grafana-health.json" <<'PY'
import json
import sys

health = json.load(open(sys.argv[1], encoding="utf-8"))
if health.get("database") != "ok":
    raise SystemExit(f"Grafana database health is not ok: {health.get('database')!r}")
PY
GRAFANA_ADMIN_PASSWORD="$GRAFANA_PASSWORD" python3 - "$WORK/grafana.curl" <<'PY'
import json
import os
import sys

with open(sys.argv[1], "w", encoding="utf-8") as config:
    config.write("user = " + json.dumps("admin:" + os.environ["GRAFANA_ADMIN_PASSWORD"]) + "\n")
PY
chmod 600 "$WORK/grafana.curl"
curl -fsS --config "$WORK/grafana.curl" "$GRAFANA_URL/api/search?type=dash-db" > "$WORK/dashboards.json"
python3 - "$WORK/dashboards.json" <<'PY'
import json
import sys

dashboards = json.load(open(sys.argv[1], encoding="utf-8"))
uids = {dashboard.get("uid") for dashboard in dashboards}
expected = {"aers-overview", "aers-tasks", "aers-infra"}
if not expected <= uids:
    raise SystemExit(f"missing Grafana dashboards: {sorted(expected - uids)}")
PY

step "verify Jaeger has a trace containing at least three spans"
deadline=$((SECONDS + 30))
while true; do
  curl -fsS -G --data-urlencode 'service=aers' --data-urlencode 'lookback=1h' --data-urlencode 'limit=100' \
    "$JAEGER_URL/api/traces" > "$WORK/traces.json"
  if python3 - "$WORK/traces.json" <<'PY'
import json
import sys

traces = json.load(open(sys.argv[1], encoding="utf-8")).get("data", [])
if max((len(trace.get("spans", [])) for trace in traces), default=0) >= 3:
    raise SystemExit(0)
PY
  then
    break
  fi
  [ "$SECONDS" -lt "$deadline" ] || fail "Jaeger did not return a trace with at least three spans within 30 seconds"
  sleep 2
done

step "verify the application and load balancer both hide /metrics"
APP_METRICS_STATUS="$("${COMPOSE[@]}" exec -T aers-1 bash -c \
  'exec 3<>/dev/tcp/127.0.0.1/8080; printf "GET /metrics HTTP/1.1\r\nHost: localhost\r\nX-Forwarded-For: 127.0.0.1\r\nConnection: close\r\n\r\n" >&3; IFS= read -r status <&3; printf "%s\n" "$status"')"
case "$APP_METRICS_STATUS" in
  *" 404 "*) echo "PASS: application returns 404 for /metrics with X-Forwarded-For" ;;
  *) fail "application-level GET /metrics returned an unexpected response: $APP_METRICS_STATUS" ;;
esac

METRICS_STATUS="$(http_code "$LB_URL/metrics")"
[ "$METRICS_STATUS" = "404" ] || fail "GET /metrics through the load balancer returned HTTP $METRICS_STATUS"
echo "PASS: /metrics through the load balancer returns 404 (the existing Nginx rule also blocks it)"

