#!/usr/bin/env bash
# Shared helpers for the evidence scripts. Source it; do not run it.
#
# Rules enforced here:
#   * every line written to a log passes through `redact`, so no API key (aers_...) can reach a log or a report;
#   * markers are printed on their own lines and are the only input the report generator trusts.
set -euo pipefail

redact() {
  sed -u -E 's/aers_[A-Za-z0-9_-]{8,}/aers_<redacted>/g' |
    python3 -c 'import os,sys
secret=os.environ.get("AERS_REGISTRATION_KEY", "")
for line in sys.stdin:
    sys.stdout.write(line.replace(secret, "<redacted>") if secret else line)'
}

now_utc() { date -u +%Y-%m-%dT%H:%M:%SZ; }

json_escape() { printf '%s' "$1" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g' -e ':a;N;$!ba;s/\n/\\n/g'; }

# marker <KIND> <id> <START|END|RESULT> [text]   e.g. marker CASE T1 RESULT "PASS reason"
marker() { printf '%s %s %s%s\n' "$1" "$2" "$3" "${4:+ $4}"; }

# http_status <curl args...>: prints only the HTTP status code.
http_status() { curl -sS -o /dev/null -w '%{http_code}' "$@"; }

server_up() { [ "$(http_status --max-time 5 "$1/health" 2>/dev/null || true)" = "200" ]; }

# Container helpers (empty result when Docker or the container is not available).
find_container() {
  command -v docker >/dev/null 2>&1 || return 0
  docker ps --format '{{.Names}}' 2>/dev/null | grep -i -m1 "$1" || true
}

# Capture API logs only when BASE_URL points at the running Compose load balancer.
capture_compose_api_logs() {
  local compose_file="$ROOT/deploy/docker-compose.yml"
  local services published_port base_port since log_path
  command -v docker >/dev/null 2>&1 || return 0
  services="$(docker compose -f "$compose_file" ps --status running --services 2>/dev/null)" || return 0
  grep -Fxq aers-1 <<<"$services" && grep -Fxq aers-2 <<<"$services" || return 0
  published_port="$(docker compose -f "$compose_file" port lb 8080 2>/dev/null | sed -nE 's/.*:([0-9]+)$/\1/p' | head -n 1)"
  base_port="$(python3 -c 'from urllib.parse import urlparse; import sys; parsed=urlparse(sys.argv[1]); print(parsed.port or (443 if parsed.scheme == "https" else 80))' "$BASE_URL")"
  [ -n "$published_port" ] && [ "$published_port" = "$base_port" ] || return 0

  since="${AERS_LEVEL_START:-$(now_utc)}"
  if [ -n "${AERS_EVIDENCE_RAW:-}" ]; then
    log_path="$AERS_EVIDENCE_RAW/api-compose.log"
  else
    log_path="${AERS_API_LOG:-${WORK:-$ROOT/tmp}/api-compose.log}"
  fi
  mkdir -p "$(dirname "$log_path")"
  docker compose -f "$compose_file" logs --no-color --since "$since" aers-1 aers-2 2>&1 | redact > "$log_path"
  AERS_API_LOG="$log_path"
  export AERS_API_LOG
}

# register <name> <domain> <capability>: registers an agent and prints "<agentId> <apiKey>" (the caller must not echo the key).
register_agent() {
  local name="$1" domain="$2" capability="$3" output_schema="${4:-{\"type\":\"object\"}}" body
  body=$(printf '{"agentCard":{"name":"%s","domain":"%s","description":"evidence agent","ownerRef":null,"capabilities":[{"name":"%s","description":"evidence capability","inputSchema":{"type":"object"},"outputSchema":%s}]}}' "$name" "$domain" "$capability" "$output_schema")
  curl -sS -X POST "$BASE_URL/agents/register" -H "X-Registration-Key: $REGISTRATION_KEY" -H 'Content-Type: application/json' --data-binary "$body" \
    | python3 -c 'import json,sys; d=json.load(sys.stdin); print(d["agentId"], d["apiKey"])'
}
