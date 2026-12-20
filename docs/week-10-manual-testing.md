# Week 10–12 manual testing guide (compose stack)

Fifteen checks a human can run in about 30 minutes against the Docker Compose stack (Nginx, `aers-1`, `aers-2`, Redis, PostgreSQL).
Every check has the command, the expected output and the **proof criterion** (what you must be able to show to call it PASS).
Nothing here was executed by the author of this guide (no Docker/.NET in the authoring environment): treat every "expected" as the
contract to verify, and record real output under `note/<run>/` or in the report.

## Setup (once)

```bash
cp deploy/.env.example deploy/.env      # set AERS_REGISTRATION_KEY, POSTGRES_PASSWORD and REDIS_PASSWORD
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.demo.yml --env-file deploy/.env up --build -d
docker compose -f deploy/docker-compose.yml ps          # migrator: exited (0); aers-1, aers-2, lb: healthy/running
export REDIS_PASSWORD="$(sed -n 's/^REDIS_PASSWORD=//p' deploy/.env)"
docker compose --env-file deploy/.env exec -e REDISCLI_AUTH="$REDIS_PASSWORD" redis redis-cli --scan --pattern 'aers:conn:*'

export AERS__BaseUrl=http://localhost:8080/
export AERS__RegistrationKey=<AERS_REGISTRATION_KEY of deploy/.env>
export BASE=http://localhost:8080
aers() { dotnet run --project src/AERS.AgentConsole -- "$@"; }
```

The demo override (`deploy/docker-compose.demo.yml`) sets timeout 8 s, grace 4 s, max depth 3, rate limit 20 per 5 s (contract A91).
Keep an extra terminal for `docker compose logs -f aers-1 aers-2`. Never paste API keys into reports; the evidence scripts redact them.

| # | Check | Time |
|---|---|---|
| 1–2 | Registration and discovery through the load balancer | 3 min |
| 3–7 | Agents, chains, cycle, depth, rate limit | 10 min |
| 8–15 | Revocation, failures, distribution, graceful stop | 17 min |

## 1. Register four cards through the LB

```bash
for card in job-search cv-analysis company-research recommendation; do
  curl -sS -o /tmp/reg-$card.json -w "$card %{http_code}\n" -X POST $BASE/agents/register \
    -H "X-Registration-Key: $AERS__RegistrationKey" -H 'Content-Type: application/json' \
    --data-binary @agents/jobhunt/$card.agent-card.json
done
```

Expected: four lines ending in `201`; each `/tmp/reg-*.json` has `agentId` (UUID) and `apiKey` (`aers_…`).
Proof: four `201` and four distinct `agentId` values.

## 2. Discovery shows four agents

```bash
KEY=$(python3 -c 'import json;print(json.load(open("/tmp/reg-job-search.json"))["apiKey"])')
curl -sS "$BASE/agents?domain=jobhunt" -H "X-Api-Key: $KEY" | python3 -c 'import json,sys;[print(a["name"],[c["name"] for c in a["capabilities"]]) for a in json.load(sys.stdin)["agents"]]'
```

Expected: the four agents with `search_jobs`, `analyze_cv`, `research_company`, `recommend_jobs`.
Proof: all four names with their capability and schemas present in the JSON. Then remove them so that check 3 starts clean:

```bash
for card in job-search cv-analysis company-research recommendation; do
  id=$(python3 -c "import json;print(json.load(open('/tmp/reg-$card.json'))['agentId'])")
  key=$(python3 -c "import json;print(json.load(open('/tmp/reg-$card.json'))['apiKey'])")
  curl -sS -o /dev/null -w "$card deregister %{http_code}\n" -X DELETE $BASE/agents/$id -H "X-Api-Key: $key"
done
```

Expected: four `204`.

## 3. `aers run` ×4 and `aers call` search

Four terminals (or `&`): `aers run company-research`, `aers run cv-analysis`, `aers run job-search`, `aers run recommendation`.

```bash
aers discover --domain jobhunt --online-only
aers call --capability search_jobs --input '{"keywords":["dotnet"],"maxResults":3}' --wait 15
```

Expected: `discover` lists four online agents; `call` exits 0 and prints `completed` with `jobs[]` and `total`.
Proof: exit code 0 and an output that validates against the card (`jobs`, `total`).

## 4. Recommendation chain (A→B→C→D)

```bash
aers call --capability recommend_jobs --input '{"cvText":"C# .NET SQL Docker","keywords":["dotnet"]}' --wait 20
```

Expected: `completed` with `recommendations[]` (`fitScore`, `companyRating`).
Proof: exit 0; `aers inspect <taskId>` of the printed task shows its child tasks (depths 1 and 2) completed.

## 5. Loopback cycle is rejected

```bash
aers scenario jobhunt-loopback
```

Expected: last line `PASS jobhunt-loopback: loopback: recommend_jobs -> search_jobs -> research_company …`.
Proof: the line, exit 0, and in the output the rejection `CYCLE_DETECTED` at the last hop reaching the caller as `UPSTREAM_FAILED`.

## 6. Depth overflow

```bash
aers scenario depth
```

Expected: `PASS depth: depth limit 3: …`. Proof: exactly one hop rejected with `DEPTH_EXCEEDED` (`maxDepth=3`).

## 7. Rate limit

```bash
aers scenario rate-limit
```

Expected: `PASS rate-limit: rate limit 20 per window: …`. Proof: requests beyond 20 per 5 s answered `RATE_LIMITED` with `retryable:true`.

## 8. Revoke a key and see the connection dropped on the other instance

```bash
aers run company-research --agent-key cr-manual &     # credential kept in ./.aers-agents/
docker compose -f deploy/docker-compose.yml exec redis redis-cli --scan --pattern 'aers:conn:*'
# find its agentId with: aers discover --domain jobhunt --json ; the key of ./.aers-agents/cr-manual is the Agent API key
curl -sS -o /dev/null -w "%{http_code}\n" -X DELETE $BASE/agents/<agentId> -H "X-Api-Key: <that key>"
```

Expected: `204`; the `aers run` process ends with a stop reason (credential revoked / agent deregistered); `docker compose logs`
shows the abort on the instance that held the connection (not necessarily the one that served the DELETE).
Proof: process exit with a stop reason within a few seconds and `aers:conn:<agentId>` gone from Redis.

## 9. Kill `aers-1` mid-task

```bash
aers call --capability recommend_jobs --input '{"cvText":"C# SQL","keywords":["dotnet"]}' --async     # prints taskId
scripts/chaos/kill-instance.sh aers-1 --restart
aers inspect <taskId> --follow
aers call --capability search_jobs --input '{"keywords":["dotnet"]}' --wait 20      # after the kill
```

Expected: the first task ends in `completed`, `TARGET_UNAVAILABLE` or `TASK_TIMEOUT` (A93, all three are allowed; the observed one is the
evidence); the second call completes through the surviving instance.
Proof: first task terminal (never stuck) and second call `completed`. Agents reconnect on their own (look for reconnect lines).

## 10. Restart Redis

```bash
scripts/chaos/restart-redis.sh
aers call --capability search_jobs --input '{"keywords":["dotnet"]}' --wait 30
```

Expected: the call completes within 30 s (mappings repaired within about 5 s per pass; the agents do not need to be restarted).
Proof: `completed` result, and `redis-cli --scan --pattern 'aers:conn:*'` lists the agents again.

## 11. Pause PostgreSQL

```bash
scripts/chaos/pause-postgres.sh 10
```

Expected: the script prints that a registration during the pause did not return `201`, that an agent committed before the pause still
exists afterwards, and that a new registration works after the unpause; exit 0.
Proof: those three lines in the output.

## 12. Both instances hold connections (`Whoami`)

```bash
aers scenario lb-distribution
```

Expected: `PASS lb-distribution: …` listing both `aers-1` and `aers-2` for the health requests and for the hub connections (`Whoami`).
Proof: both instance ids present with at least one connection each.

## 13. `GET /tasks/{id}` through either instance

```bash
aers call --capability search_jobs --input '{"keywords":["dotnet"]}' --wait 15     # note the taskId
for i in 1 2 3 4; do curl -sS -D - -o /dev/null $BASE/tasks/<taskId> -H "X-Api-Key: $KEY" | grep -iE "^HTTP|x-aers-instance"; done
```

The key must belong to the caller or target of that task (use the key of the agent that called it, from `./.aers-agents/`).
Expected: `HTTP/1.1 200` every time, with `X-Aers-Instance` alternating between `aers-1` and `aers-2`.
Proof: `200` from both instance ids with the same `status`.

## 14. `X-Aers-Instance` alternates

```bash
for i in $(seq 1 10); do curl -sS -D - -o /dev/null $BASE/health | grep -i x-aers-instance; done | sort | uniq -c
```

Expected: both `aers-1` and `aers-2` appear (round-robin, roughly even). Proof: two distinct values in the count.

## 15. Graceful `docker compose stop aers-2`, then restart

```bash
docker compose -f deploy/docker-compose.yml stop aers-2
aers call --capability search_jobs --input '{"keywords":["dotnet"]}' --wait 20
curl -sS $BASE/health
docker compose -f deploy/docker-compose.yml start aers-2
sleep 10; for i in 1 2 3 4 5 6; do curl -sS $BASE/health; echo; done
```

Expected: while stopped, the call completes through `aers-1` and `/health` always answers `"instance":"aers-1"`; the logs of `aers-2` show
the liveness key removed and the mappings released before shutdown. After the start, `/health` alternates again.
Proof: `completed` call during the stop, then `aers-2` back in the health answers.

## Clean up

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.demo.yml --env-file deploy/.env down -v
rm -rf ./.aers-agents /tmp/reg-*.json
```
