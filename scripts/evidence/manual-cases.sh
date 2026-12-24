#!/usr/bin/env bash
# Scripted manual cases T1-T13 (docs/archive/week-07-manual-testing.md), driven through AERS.HubProbe.
#
# Usage:  scripts/evidence/manual-cases.sh [--base-url URL] [--only T1,T5]
# Env:    AERS_REGISTRATION_KEY (required), AERS_PG_CONTAINER / AERS_REDIS_CONTAINER (auto-detected by name when unset),
#         AERS_API_LOG (optional API log path; Compose logs are captured automatically when the target is the Compose stack).
# The API must run with: Aers__Tasks__DefaultTaskTimeoutSeconds=15 Aers__Tasks__TimeoutScanIntervalSeconds=2
#                        Aers__Tasks__TargetDisconnectGraceSeconds=8
# Output: "CASE Tn START|RESULT <PASS|FAIL|PARTIAL|BLOCKED> <reason>|END" markers and "EVIDENCE Tn <text>" lines on stdout.
# Exit code: 0 when no case FAILED, 1 otherwise, 2 on usage/configuration errors. Agents it registers are deregistered at the end.
set -euo pipefail
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
# shellcheck source=common.sh
source "$SCRIPT_DIR/common.sh"

BASE_URL="${AERS_BASE_URL:-http://localhost:5161}"
AERS_LEVEL_START="${AERS_LEVEL_START:-$(now_utc)}"
export AERS_LEVEL_START
ONLY=""
while [ $# -gt 0 ]; do
  case "$1" in
    --base-url) BASE_URL="$2"; shift 2 ;;
    --only) ONLY="$2"; shift 2 ;;
    *) echo "unknown argument: $1" >&2; exit 2 ;;
  esac
done
BASE_URL="${BASE_URL%/}"
REGISTRATION_KEY="${AERS_REGISTRATION_KEY:-}"
[ -n "$REGISTRATION_KEY" ] || { echo "AERS_REGISTRATION_KEY is required" >&2; exit 2; }
server_up "$BASE_URL" || { echo "server not reachable at $BASE_URL" >&2; exit 3; }
command -v python3 >/dev/null || { echo "python3 is required" >&2; exit 2; }

PG="${AERS_PG_CONTAINER:-$(find_container postgres)}"
REDIS="${AERS_REDIS_CONTAINER:-$(find_container redis)}"
REDIS_PASSWORD="${REDIS_PASSWORD:-$(sed -n 's/^REDIS_PASSWORD=//p' "$ROOT/deploy/.env" 2>/dev/null | head -n 1)}"
[ -z "$REDIS" ] || [ -n "$REDIS_PASSWORD" ] || { echo "REDIS_PASSWORD is required to inspect the protected Redis container" >&2; exit 2; }
DOMAIN="man$(head -c 6 /dev/urandom | od -An -tx1 | tr -d ' \n')"
WORK="$(mktemp -d)"
PIDS=()
FAILED=0

dotnet build "$ROOT/src/AERS.HubProbe" -v q -nologo >/dev/null
probe() { dotnet "$ROOT/src/AERS.HubProbe/bin/Debug/net10.0/AERS.HubProbe.dll" "$@" 2>&1 | redact; }
sql() { docker exec "$PG" psql -U aers -d aers -At -c "$1"; }
rediscli() { docker exec -e REDISCLI_AUTH="$REDIS_PASSWORD" "$REDIS" redis-cli "$@"; }
have_sql() { [ -n "$PG" ]; }

cleanup() {
  for pid in "${PIDS[@]:-}"; do [ -n "$pid" ] && kill "$pid" 2>/dev/null || true; done
  for name in A B C C2; do
    id_var="ID_$name"; key_var="KEY_$name"
    [ -n "${!id_var:-}" ] && curl -sS -o /dev/null -X DELETE "$BASE_URL/agents/${!id_var}" -H "X-Api-Key: ${!key_var}" || true
  done
  rm -rf "$WORK"
}
trap cleanup EXIT

for name in A B C; do
  read -r id key < <(register_agent "manual-$name" "$DOMAIN" echo)
  printf -v "ID_$name" '%s' "$id"; printf -v "KEY_$name" '%s' "$key"
  echo "REGISTERED manual-$name id=$id domain=$DOMAIN"
done

# serve_bg <agent A|B|C> <label> <probe serve options...>; waits for the CONNECTED line.
serve_bg() {
  local agent="$1" label="$2"; shift 2
  local key_var="KEY_$agent" log="$WORK/serve-$label.log"
  dotnet "$ROOT/src/AERS.HubProbe/bin/Debug/net10.0/AERS.HubProbe.dll" serve --url "$BASE_URL" --key "${!key_var}" "$@" >"$log" 2>&1 &
  LAST_PID=$!; PIDS+=("$LAST_PID")
  for _ in $(seq 1 50); do grep -q CONNECTED "$log" 2>/dev/null && return 0; sleep 0.2; done
  echo "serve $label did not connect" >&2; return 1
}
call_as() { # call_as <agent> <target id> <extra probe args...>
  local agent="$1" target="$2"; shift 2; local key_var="KEY_$agent"
  probe call --url "$BASE_URL" --key "${!key_var}" --target "$target" --capability echo --input '{"message":"hi"}' "$@"
}
latest_task() { sql "select id from tasks where caller_agent_id='$1' order by created_at desc limit 1"; }

case_begin() { marker CASE "$1" START; }
case_end() { marker CASE "$1" END; }
result() { marker CASE "$1" RESULT "$2 $3"; [ "$2" = FAIL ] && FAILED=1 || true; }
evidence() { local id="$1"; shift; printf 'EVIDENCE %s %s\n' "$id" "$*" | redact; }
selected() { [ -z "$ONLY" ] || [[ ",$ONLY," == *",$1,"* ]]; }
need_sql() { have_sql || { result "$1" BLOCKED "no PostgreSQL container found (set AERS_PG_CONTAINER)"; case_end "$1"; return 1; }; }
stop_serving() { for pid in "${PIDS[@]:-}"; do kill "$pid" 2>/dev/null || true; done; PIDS=(); sleep 1; }

run_case() { selected "$1" || return 0; case_begin "$1"; "case_$1" || result "$1" FAIL "case script error"; case_end "$1"; stop_serving; }

case_T1() {
  serve_bg B t1 --behavior silent
  out=$(call_as A "$ID_B" --wait 25); evidence T1 "$(echo "$out" | tail -n 3 | tr '\n' ' ')"
  if echo "$out" | grep -q TASK_TIMEOUT; then
    have_sql && evidence T1 "row: $(sql "select status, \"Error\"->>'code' from tasks where caller_agent_id='$ID_A' order by created_at desc limit 1")"
    result T1 PASS "caller received failed TASK_TIMEOUT"
  else result T1 FAIL "no TASK_TIMEOUT in the call output"; fi
}
case_T2() {
  have_sql || { result T2 BLOCKED "needs PostgreSQL evidence (set AERS_PG_CONTAINER)"; return 0; }
  serve_bg B t2 --behavior slow --delay-ms 3000
  call_as A "$ID_B" --wait 0 >/dev/null; sleep 6
  task=$(latest_task "$ID_A"); evidence T2 "task=$task acknowledged_at before watch: '$(sql "select acknowledged_at from tasks where id='$task'")'"
  out=$(timeout 5 dotnet "$ROOT/src/AERS.HubProbe/bin/Debug/net10.0/AERS.HubProbe.dll" watch --url "$BASE_URL" --key "$KEY_A" 2>&1 | redact || true)
  evidence T2 "watch output: $(echo "$out" | grep -c 'task.result') task.result line(s)"
  if [ -n "$task" ] && echo "$out" | grep -q "$task" && [ -z "$(sql "select acknowledged_at from tasks where id='$task'")" ]; then result T2 PASS "result redelivered on connect, still unacknowledged without auto-ack"
  else result T2 FAIL "no redelivery observed"; fi
  echo "$task" > "$WORK/t2-task"
}
case_T3() {
  have_sql || { result T3 BLOCKED "needs PostgreSQL (task id lookup)"; return 0; }
  [ -f "$WORK/t2-task" ] || { result T3 BLOCKED "needs the task of T2 (run T2 first)"; return 0; }
  done_task=$(cat "$WORK/t2-task")
  forbidden=$(probe ack --url "$BASE_URL" --key "$KEY_B" --task "$done_task")
  unknown=$(probe ack --url "$BASE_URL" --key "$KEY_A" --task "$(cat /proc/sys/kernel/random/uuid)")
  serve_bg B t3 --behavior silent; call_as A "$ID_B" --wait 0 >/dev/null
  working=$(probe ack --url "$BASE_URL" --key "$KEY_A" --task "$(latest_task "$ID_A")")
  ok=$(probe ack --url "$BASE_URL" --key "$KEY_A" --task "$done_task")
  evidence T3 "forbidden/unknown/working/valid outputs captured"
  if echo "$forbidden" | grep -q TASK_ACCESS_FORBIDDEN && echo "$unknown" | grep -q TASK_NOT_FOUND && echo "$working" | grep -q TASK_STATE_CONFLICT && echo "$ok" | grep -q '"accepted":true'; then
    result T3 PASS "TASK_ACCESS_FORBIDDEN, TASK_NOT_FOUND, TASK_STATE_CONFLICT, then a valid ack"
  else result T3 FAIL "unexpected ack outputs"; fi
}
case_T4() {
  serve_bg B t4 --behavior reconnect --reconnect-after-ms 3000
  out=$(call_as A "$ID_B" --wait 15); evidence T4 "$(echo "$out" | tail -n 2 | tr '\n' ' ')"
  if echo "$out" | grep -q completed && ! echo "$out" | grep -q TARGET_UNAVAILABLE; then result T4 PASS "target reconnected in time and answered"
  else result T4 FAIL "task did not complete"; fi
}
case_T5() {
  need_sql T5 || return 0
  serve_bg B t5 --behavior silent; call_as A "$ID_B" --wait 0 >/dev/null; sleep 0.5; kill "$LAST_PID" 2>/dev/null || true
  sleep 14
  row=$(sql "select status, \"Error\"->>'code', \"Error\"->>'retryable' from tasks where caller_agent_id='$ID_A' order by created_at desc limit 1")
  evidence T5 "row: $row"
  [ -n "$REDIS" ] && evidence T5 "disconnected set: $(rediscli ZRANGE aers:disconnected 0 -1 | tr '\n' ' ')"
  if echo "$row" | grep -q 'TARGET_UNAVAILABLE'; then result T5 PASS "failed TARGET_UNAVAILABLE after the grace period"; else result T5 FAIL "unexpected row: $row"; fi
}
case_T6() {
  need_sql T6 || return 0
  serve_bg C t6c --behavior slow --delay-ms 12000; serve_bg B t6b --behavior forward --forward-target "$ID_C"
  call_as A "$ID_B" --wait 20 >/dev/null || true
  later=$(sql "select count(*) from tasks c join tasks p on c.parent_task_id=p.id where c.caller_agent_id='$ID_B' and c.deadline_at > p.deadline_at")
  bound=$(sql "select count(*) from tasks c join tasks p on c.parent_task_id=p.id where c.caller_agent_id='$ID_B' and c.deadline_at <= p.deadline_at")
  evidence T6 "children bound by parent: $bound, children with a later deadline: $later"
  if [ "$later" = 0 ] && [ "$bound" -ge 1 ]; then result T6 PASS "child deadline never later than the parent"; else result T6 FAIL "deadline rule violated or no child created"; fi
}
case_T7() {
  serve_bg B t7 --behavior echo
  out=$(call_as A "$ID_B" --repeat 105 --wait 0); limited=$(echo "$out" | grep -c RATE_LIMITED || true)
  evidence T7 "RATE_LIMITED acks: $limited"; [ -n "$REDIS" ] && evidence T7 "keys: $(rediscli --scan --pattern "aers:ratelimit:$ID_A:*" | tr '\n' ' ')"
  if [ "$limited" -ge 1 ]; then result T7 PASS "acks beyond the limit were rejected with RATE_LIMITED"; else result T7 FAIL "no RATE_LIMITED observed (window may have been reused: wait 60 s and rerun)"; fi
}
case_T8() {
  [ -n "$REDIS" ] || { result T8 BLOCKED "no Redis container found (set AERS_REDIS_CONTAINER)"; return 0; }
  serve_bg B t8 --behavior echo
  docker stop "$REDIS" >/dev/null; sleep 2
  out=$(call_as A "$ID_B" --wait 0 || true); evidence T8 "with Redis stopped: $(echo "$out" | tail -n 2 | tr '\n' ' ')"
  docker start "$REDIS" >/dev/null; sleep 5
  after=$(call_as A "$ID_B" --wait 5 || true); evidence T8 "after restart: $(echo "$after" | tail -n 2 | tr '\n' ' ')"
  # With Redis down the hub refuses the connection (no mapping can be stored); both outcomes are the documented fail-closed behavior.
  if { echo "$out" | grep -q 'INTERNAL_ERROR\|CONNECT FAILED\|InternalServerError'; } && ! echo "$after" | grep -q 'INTERNAL_ERROR\|CONNECT FAILED\|InternalServerError'; then result T8 PASS "fail-closed during the outage, working after the restart"
  else result T8 FAIL "unexpected behavior during or after the outage"; fi
}
case_T9() {
  need_sql T9 || return 0
  serve_bg C t9c --behavior forward --forward-target "$ID_A"; serve_bg B t9b --behavior forward --forward-target "$ID_C"
  call_as A "$ID_B" --wait 10 >/dev/null || true
  n=$(sql "select count(*) from audit_events where event_type='policy.rejected' and agent_id='$ID_C' and details->>'errorCode'='CYCLE_DETECTED'")
  evidence T9 "CYCLE_DETECTED audit rows for C: $n"
  if [ "$n" -ge 1 ]; then result T9 PASS "the child call back to A was rejected and audited"; else result T9 FAIL "no CYCLE_DETECTED audit row"; fi
}
case_T10() {
  need_sql T10 || return 0
  serve_bg C t10c --behavior echo; serve_bg B t10b --behavior orphan-root --forward-target "$ID_C"
  call_as A "$ID_B" --wait 10 >/dev/null || true
  n=$(sql "select count(*) from audit_events where event_type='task.created' and agent_id='$ID_B' and details->>'orphanSuspect'='true'")
  evidence T10 "orphanSuspect rows for B: $n"
  if [ "$n" -ge 1 ]; then result T10 PASS "root task created while working carries orphanSuspect"; else result T10 FAIL "no orphanSuspect flag"; fi
}
case_T11() {
  serve_bg B t11 --behavior echo
  status=$(http_status -X DELETE "$BASE_URL/agents/$ID_B" -H "X-Api-Key: $KEY_B"); sleep 2
  reconnect=$(probe call --url "$BASE_URL" --key "$KEY_B" --target "$ID_A" --capability echo --input '{}' --wait 0 || true)
  rest=$(http_status "$BASE_URL/agents" -H "X-Api-Key: $KEY_B")
  evidence T11 "DELETE=$status, REST with revoked key=$rest, reconnect: $(echo "$reconnect" | head -n 1)"
  if [ "$status" = 204 ] && [ "$rest" = 401 ] && echo "$reconnect" | grep -q 'CONNECT FAILED'; then result T11 PASS "revoked key cannot connect or call REST"; else result T11 FAIL "revocation incomplete"; fi
  ID_B=""   # already deregistered
}
case_T12() {
  before=""; have_sql && before=$(sql "select count(*) from audit_events")
  bad=0; for _ in $(seq 1 30); do [ "$(http_status "$BASE_URL/agents" -H 'X-Api-Key: aers_wrongwrongwrongwrongwrongwrongwrongwrong')" = 401 ] && bad=$((bad + 1)); done
  evidence T12 "$bad of 30 wrong-key requests returned 401"
  [ "$bad" = 30 ] || { result T12 FAIL "not every wrong key was rejected"; return 0; }
  have_sql && [ "$(sql "select count(*) from audit_events")" != "$before" ] && { result T12 FAIL "audit_events changed"; return 0; }
  capture_compose_api_logs
  if [ -n "${AERS_API_LOG:-}" ] && [ -f "$AERS_API_LOG" ]; then
    lines=$(grep -Ec '"EventId":\{"Id":1100,"Name":"auth.failed"|Authentication failed:' "$AERS_API_LOG" || true)
    leaked=$(grep -c 'wrongwrongwrong' "$AERS_API_LOG" || true)
    evidence T12 "log lines: $lines, lines containing the key: $leaked"
    if [ "$leaked" != 0 ]; then result T12 FAIL "key found in the log"
    elif [ "$lines" -gt 0 ]; then result T12 PASS "authentication warning observed and no key in the log"
    else result T12 FAIL "no authentication warning in the captured log"; fi
  else result T12 PARTIAL "responses and database verified; set AERS_API_LOG to verify the log lines"; fi
}
case_T13() {
  read -r id key < <(register_agent "manual-typed" "$DOMAIN" typed '{"type":"string"}'); ID_C2="$id"; KEY_C2="$key"
  serve_bg C2 t13 --behavior echo
  out=$(probe call --url "$BASE_URL" --key "$KEY_A" --target "$ID_C2" --capability typed --input '{"message":"hi"}' --wait 5 || true)
  evidence T13 "$(echo "$out" | tail -n 2 | tr '\n' ' ')"
  echo "$out" | grep -q '"status":"completed"' || { result T13 FAIL "typed task did not complete"; return 0; }
  capture_compose_api_logs
  if [ -n "${AERS_API_LOG:-}" ] && [ -f "$AERS_API_LOG" ]; then
    if grep -Eq '"EventId":\{"Id":1305,"Name":"task.result_rejected"|OUTPUT_SCHEMA_VIOLATION|Task result was rejected or failed output validation|violates the outputSchema' "$AERS_API_LOG"; then
      result T13 PASS "completed task and outputSchema warning"
    else result T13 FAIL "no outputSchema warning in the captured log"; fi
  else result T13 PARTIAL "set AERS_API_LOG and register a capability whose outputSchema the echo output violates"; fi
}

for id in T1 T2 T3 T4 T5 T6 T7 T8 T9 T10 T11 T12 T13; do run_case "$id"; done
exit "$FAILED"
