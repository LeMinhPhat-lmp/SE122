# AERS deployment (Docker Compose)

Brings up PostgreSQL, Redis, a one-shot migrator, two AERS instances (`aers-1`, `aers-2`) and an Nginx load balancer.
Agents connect through the balancer only: `http://localhost:8080`.

```text
agents ──► lb (nginx, :8080) ──► aers-1 ─┐
                             └─► aers-2 ─┼──► redis
                                         └──► postgres        migrator (runs once, before the instances)
```

## Prerequisites

* Docker Engine 24+ with the Compose plugin (`docker compose version`).
* `curl` (for the examples and `scripts/deploy/smoke.sh`).
* Ports `8080` (balancer), `5432` and `6379` (both bound to `127.0.0.1`) free, or change them in `deploy/.env`.

## Start and stop

```bash
cp deploy/.env.example deploy/.env
# edit deploy/.env: set AERS_REGISTRATION_KEY, POSTGRES_PASSWORD, REDIS_PASSWORD and GRAFANA_ADMIN_PASSWORD
# generate AERS_REGISTRATION_KEY with `openssl rand -base64 32` and REDIS_PASSWORD with `openssl rand -hex 32`

docker compose -f deploy/docker-compose.yml up --build -d     # build the image and start everything
docker compose -f deploy/docker-compose.yml ps                # every long-running service should become "healthy"
docker compose -f deploy/docker-compose.yml down              # stop, keep the PostgreSQL volume
docker compose -f deploy/docker-compose.yml down -v           # stop and delete the data (clean slate)
```

Compose refuses to start while `AERS_REGISTRATION_KEY`, `POSTGRES_PASSWORD` or `REDIS_PASSWORD` is empty. `deploy/.env` is git-ignored.
Redis requires authentication and uses a bounded 256 MiB `allkeys-lru` cache. The AERS instances, migrator and load balancer run
read-only with dropped Linux capabilities and no-new-privileges; writable temporary paths use tmpfs.
The containers run with `ASPNETCORE_ENVIRONMENT=Production`: the host also refuses to start without a registration key (decision A10),
and migrations are applied only by the `migrator` service (decisions A9, A87).

## Demo profile

The failure acts of `aers demo recursive` and the scenarios need short timeouts and a recursion depth of 3. Layer the demo override:

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.demo.yml up --build -d
```

| Setting | Production-like (default) | Demo profile |
|---|---|---|
| `Aers__Tasks__DefaultTaskTimeoutSeconds` | 300 | 8 |
| `Aers__Tasks__TimeoutScanIntervalSeconds` | 5 | 1 |
| `Aers__Tasks__TargetDisconnectGraceSeconds` | 30 | 4 |
| `Aers__Policy__MaxRecursionDepth` | 5 | 3 |
| `Aers__Policy__RateLimit__WindowSeconds` | 60 | 5 |
| `Aers__Policy__RateLimit__MaxTasksPerWindow` | 100 | 20 |

## Logs per instance

```bash
docker compose -f deploy/docker-compose.yml logs -f aers-1
docker compose -f deploy/docker-compose.yml logs -f aers-2
docker compose -f deploy/docker-compose.yml logs -f lb        # one access line per request, with the instance that answered
docker compose -f deploy/docker-compose.yml logs migrator     # result of the migration run
```

A balancer access line looks like `... "GET /agents HTTP/1.1" 200 ... upstream=172.18.0.6:8080 instance=aers-2 rt=0.004 ...`.

## Register an agent through the balancer

```bash
KEY=<the AERS_REGISTRATION_KEY of deploy/.env>
curl -sS -X POST http://localhost:8080/agents/register \
  -H "X-Registration-Key: $KEY" -H 'Content-Type: application/json' \
  -d '{"agentCard":{"name":"demo-agent","domain":"demo","description":"Demo","ownerRef":null,
       "capabilities":[{"name":"echo","description":"Echo","inputSchema":{"type":"object"},"outputSchema":{"type":"object"}}]}}'
# 201 {"agentId":"...","apiKey":"aers_..."}   (the api key is shown once)
```

Use the returned key as `X-Api-Key` for every later request, for example `curl -H "X-Api-Key: aers_..." http://localhost:8080/agents`.

## Which instance served me?

Every HTTP response carries `X-Aers-Instance` (disable with `Aers__Instance__ExposeHeader=false`):

```bash
curl -s -o /dev/null -D - -H "X-Api-Key: $API_KEY" http://localhost:8080/agents | grep -i x-aers-instance
curl -s http://localhost:8080/health          # includes status, instance, and assembly version
curl -s http://localhost:8080/health/live     # process liveness only
curl -s http://localhost:8080/health/ready    # dependencies and instance liveness
```

Over the hub, the diagnostic method `Whoami()` returns `{ "instanceId": "...", "connectionId": "..." }`; `AersAgentConnection.GetServerInstanceAsync()`
calls it. Neither is part of the task protocol.

## Run the scenarios and the demo against the balancer

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.demo.yml up --build -d
dotnet run --project src/AERS.AgentConsole -- demo recursive --base-url http://localhost:8080 --registration-key "$KEY"
dotnet run --project src/AERS.AgentConsole -- scenario all --base-url http://localhost:8080 --registration-key "$KEY"   # needs task T-05
```

`aers scenario` is the real scenario runner of task T-05; this repository snapshot has only `demo recursive`, so the second command works once T-05 is merged.

Clients connect with WebSockets only and without the negotiate request (`AersAgentConnectionOptions.WebSocketsOnly`, default `true`).
That is what makes round-robin without sticky sessions work. A client that uses long polling or negotiates would need sticky sessions.

## Add a third instance

See the comment at the top of `deploy/docker-compose.yml`: copy the `aers-2` block as `aers-3` (fixed id `aers-3`), add the server line to
`deploy/nginx/nginx.conf`, add the dependency to `lb`, then `up -d aers-3` and `restart lb`.

## Smoke test

```bash
scripts/deploy/smoke.sh            # build, start, check, tear down (uses throw-away secrets when deploy/.env is missing)
scripts/deploy/smoke.sh --keep     # leave the stack running afterwards
scripts/deploy/smoke.sh --demo     # with the demo profile
```

It registers an agent through the balancer, calls `GET /agents`, proves that both instances answer (20 requests), stops `aers-1` and
requires the balancer to keep serving through `aers-2` within 10 seconds. Exit code 0 means every check passed.

## Monitoring stack

Set `GRAFANA_ADMIN_PASSWORD` in `deploy/.env`, then layer the observability and demo files over the base stack:

```bash
docker compose --env-file deploy/.env \
  -f deploy/docker-compose.yml \
  -f deploy/docker-compose.demo.yml \
  -f deploy/docker-compose.observability.yml up --build -d
```

Grafana is at `http://127.0.0.1:3000`, Prometheus at `http://127.0.0.1:9090`, and Jaeger at `http://127.0.0.1:16686`. All require local host access; Grafana requires the configured admin password. Prometheus discovers AERS instances from `deploy/observability/targets/aers.json`. The complete panel, alert, and task-trace runbooks are in [`docs/final/10-Monitoring-Guide.md`](../docs/final/10-Monitoring-Guide.md).

Run the validators and live smoke check with:

```bash
scripts/observability/validate.sh
scripts/observability/smoke.sh
# If aers/api:local is already built: scripts/observability/smoke.sh --no-build
```

## Behavior to know

* `/hubs/` is proxied **without** retry on another upstream. If an instance dies, the agent's connection closes; the agent reconnects through the
  balancer and lands on a live instance, where its connection is bound again. Other paths retry once on connection errors and 502/503. Nginx never
  replays `POST` to another upstream, so heartbeats and registrations are not duplicated.
* Nginx resolves the instance names when it starts. After you **recreate** an instance container (new IP), run
  `docker compose -f deploy/docker-compose.yml restart lb`. Stopping and starting a container normally keeps its address.
* Only `lb` is published to the network. PostgreSQL and Redis are bound to `127.0.0.1` for the operator.
* The image health check uses `bash` and `/dev/tcp` against `GET /health` (the `aspnet` image has neither curl nor wget).
* Instance ids are fixed (`aers-1`, `aers-2`), never random: the startup purge of stale connection mappings relies on them.

## Cleanup

```bash
docker compose -f deploy/docker-compose.yml down -v --remove-orphans
docker image rm aers/api:local
```

## Development compose & Dockerfile layout

* **Server image:** `src/AERS/Dockerfile` (built with solution root context and `.dockerignore`). The legacy root `Dockerfile` (which referenced an obsolete `AERS.Api` path) and root `docker-compose.dev.yml` were removed in R-11.
* **Local backing services only:** use `src/AERS/docker-compose.dev.yml` (`docker compose -f src/AERS/docker-compose.dev.yml up -d`) when running `API` directly via `dotnet run`.
* **Full multi-instance stack:** use `deploy/docker-compose.yml` (with optional `-f deploy/docker-compose.demo.yml`).
