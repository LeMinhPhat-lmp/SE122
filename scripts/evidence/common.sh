#!/usr/bin/env bash
# Shared helpers for the evidence scripts. Source it; do not run it.
#
# Rules enforced here:
#   * every line written to a log passes through `redact`, so no API key (aers_...) can reach a log or a report;
#   * markers are printed on their own lines and are the only input the report generator trusts.
set -euo pipefail

redact() { sed -u -E 's/aers_[A-Za-z0-9_-]{8,}/aers_<redacted>/g'; }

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

# register <name> <domain> <capability>: registers an agent and prints "<agentId> <apiKey>" (the caller must not echo the key).
register_agent() {
  local name="$1" domain="$2" capability="$3" body
  body=$(printf '{"agentCard":{"name":"%s","domain":"%s","description":"evidence agent","ownerRef":null,"capabilities":[{"name":"%s","description":"evidence capability","inputSchema":{"type":"object"},"outputSchema":{"type":"object"}}]}}' "$name" "$domain" "$capability")
  curl -sS -X POST "$BASE_URL/agents/register" -H "X-Registration-Key: $REGISTRATION_KEY" -H 'Content-Type: application/json' --data-binary "$body" \
    | python3 -c 'import json,sys; d=json.load(sys.stdin); print(d["agentId"], d["apiKey"])'
}
