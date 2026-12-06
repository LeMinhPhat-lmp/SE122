# Week 10–12 implementation notes (T-01 … T-12)

## T-01 — Test baseline repair

### What was built

* Shared integration fixture helper `test/AERS.UnitTests/Harness/TestAgents.cs` (`RegisterAsync`, `RegisterWithAsync`, `UniqueDomain`) producing valid `AgentCardSubmission` payloads with non-empty capabilities (resolves F2, decision A70).
* Single integration switch `AERS_RUN_INTEGRATION_TESTS=1` enforced by `[DockerFact]` (`test/AERS.UnitTests/Harness/DockerFactAttribute.cs`) with the exact skip reason `Set AERS_RUN_INTEGRATION_TESTS=1 to run Docker-backed tests.` (decision A71).
* Implemented all 30 `AsyncIntegrationTests` (`IT_W7_01…30`) and 30 `SecurityIntegrationTests` (`IT_W8_01…30`), removing all placeholder skips (resolves F3).
* Removed the duplicate `IRateLimiter` registration in `src/AERS/Infrastructure/Extensions/DependencyInjection.cs` and retargeted `AERS.DummyAgent` and `AERS.DummyAgent.Core` to `net10.0` (F6).

### Differences found / assumptions

* `AERS.AgentClient` initially remained on `net8.0` after T-01 (tracked in remediation R-12).
* Integration fixtures override timeout/grace/depth/rate-limit settings to small values (`DefaultTaskTimeoutSeconds=2`, `TimeoutScanIntervalSeconds=1`, `TargetDisconnectGraceSeconds=2`, `MaxRecursionDepth=3`, `RateLimit=5/5s`) so tests never wait for production defaults.

### How to verify

```bash
dotnet build SE122.slnx -warnaserror
dotnet test SE122.slnx
AERS_RUN_INTEGRATION_TESTS=1 dotnet test SE122.slnx
```

### Not built or run

* None — unit tests (`333/333`), integration tests (`520/520`, `note/20261206-123103/02-integration-test-result.md`), and `scripts/verify.sh` all ran and passed.

## T-02 — Reproducible evidence runner

### What was built

* `scripts/evidence/run-all.sh`, `common.sh`, `level3-agent-simulation.sh`, `manual-cases.sh`: runs levels 0–4 (later extended to 0–7 in T-12) into a dated folder `note/<yyyyMMdd-HHmmss>/` containing `run-info.json`, `evidence/raw/*.log`, `evidence/status/level-*.exit|blocked`, and normalized markdown reports `00…07-*-result.md` (decision A72).
* `tools/EvidenceReport` and `tools/EvidenceReport.Tests`: parses build logs, VSTest `.trx` files, `SCENARIO`/`CASE`/`STEP` markers, and the recursive demo JSON output; enforces secret redaction via `SecretScanner` and consistency checks via `DocChecks`.

### Differences found / assumptions

* `run-all.sh` passes the registration key to Level 7 via `AERS__RegistrationKey` in the child environment only and replaces any key occurrences in `run-info.json` with `***` (hardened in R-09).
* A level is marked `PASS` only when direct log evidence exists; missing prerequisites produce `BLOCKED` with the exact reproduction command.

### How to verify

```bash
dotnet test tools/EvidenceReport.Tests/EvidenceReport.Tests.csproj
scripts/evidence/run-all.sh --levels 0,1
```

### Not built or run

* Levels 0–3 and 5–7 all passed in `note/20261206-123103/`; Level 4 (`04-manual-test-result.md`) passed T1–T11 with T12–T13 `PARTIAL` (require `AERS_API_LOG` to assert API log lines).

## T-03 — JobHunt reference agents library

### What was built

`src/AERS.ReferenceAgents` (`net10.0`, references only `AERS.AgentClient`) with four deterministic agents:

| Key | Capability | Behavior |
|---|---|---|
| `company-research` | `research_company` | Fixture lookup (case-insensitive). Unknown company completes with `industry:"Unknown"`, `sizeBand:"small"`, `rating:0`. `Loopback Industries` first calls `recommend_jobs` (cycle trigger, A77) and fails with `UPSTREAM_FAILED` if the child fails. |
| `job-search` | `search_jobs` | Keyword overlap (tag equality or title substring), optional location (aliases such as `HCMC`), sort by match count desc then `jobId`, truncate to `maxResults` (default 10). Then up to 3 distinct companies are researched sequentially and appended to the job `summary`. |
| `cv-analysis` | `analyze_cv` | Skill extraction from `skills.json` with word-boundary matching. With a job description that mentions known skills: share of those skills found. Otherwise: CV skills / 10, capped at 100. |
| `recommendation` | `recommend_jobs` | Discovers `search_jobs` and `analyze_cv` by capability, runs both as parallel child tasks (`Task.WhenAll`), ranks by `0.6 * cvScore + 0.4 * keywordMatchPercent` (1 decimal), ties by `jobId`. |

Supporting types: `IReferenceAgent`, `AgentCallContext` (frozen signature), `TraceCollector`, `ReferenceAgentCatalog.All`, `JobHuntFixtures`.
Cards are the files under `agents/jobhunt/` embedded as resources; fixtures are in `src/AERS.ReferenceAgents/Fixtures`.

### Differences between the contract (1.5/A75) and the real cards (cards win)

| Topic | Contract text | Implemented (card) |
|---|---|---|
| `analyze_cv` input | `requiredSkills[]` | `jobDescription`; required skills are the fixture skills found in it |
| `search_jobs` output | `companySummaries`, `enrichmentFailures` | Not in the card (`additionalProperties:false`). Company info is appended to `jobs[].summary`; enrichment failures are not counted |
| `research_company` output | `found`, `company`, `size` | `companyName`, `industry`, `sizeBand`, `summary`, `rating`; unknown company uses defaults |
| `recommend_jobs` | `limit`, output `cvScore`, `reasons[]` | `maxResults` (default 5), output `fitScore`, `companyRating` only |
| `search_jobs.maxResults` | 1..50 | 1..20 |

### Assumptions / contract conflict resolved

* A78 says a failed enrichment child is tolerated, while A82/T-05/T-06 require the Loopback cycle to reach the root as `UPSTREAM_FAILED`. Resolution (D10-09): Job Search tolerates ordinary enrichment failures (timeout, unavailable, validation, thrown exceptions) but **never swallows a protection rejection**: `CYCLE_DETECTED`, `DEPTH_EXCEEDED`, or `UPSTREAM_FAILED` whose `childCode` is one of those.
* Recommendation reads job tags and company rating from the shared fixtures by `jobId`/name (the card output of Job Search has no tags or ratings).
* `childTaskId` in `UPSTREAM_FAILED.details`: `AgentCallContext.CallChild` returns only a `TaskOutcome`, so the host's `CallChild` implementation calls `TraceCollector.NoteChildTask(parentTaskId, capability, childTaskId)` (`null` when rejected). Without a trace the value is `null`.
* Client-side error codes: `CAPABILITY_NOT_FOUND` (discovery found nobody; produced by the agent, not the server), `CHILD_CALL_FAILED` (unexpected exception from `CallChild`).
* Capability lookups are cached per handler (one host); on `AGENT_NOT_FOUND`/`TARGET_UNAVAILABLE` the cache entry is refreshed and the call is retried once only when discovery returns a different agent.

### How to verify

```bash
dotnet build SE122.slnx
dotnet test --filter "FullyQualifiedName~AERS.UnitTests.JobHunt|FullyQualifiedName~ReferenceAgentContractTests"
```

### Not built or run

* None for unit tests (all run in-process via `InProcessMesh`).

## T-04 — AgentHost, acknowledgements and console client (`aers`)

### What was built

* `src/AERS.AgentClient/Hosting/AgentHost.cs`, `AgentHostOptions.cs`, `InputSchemaValidator.cs`: reusable lifecycle (register-or-resume via `ICredentialStore`, hub connect with auto-reconnect and `WebSocketsOnly` default, structured `LifecycleObserver` events + `ILogger` info logs for `registered`/`resumed`, `connected`, `heartbeat ok`, and `invocation <shortId> <capability> -> completed|failed`, local JSON Schema Draft 2020-12 input validation returning `failed`/`VALIDATION_ERROR` before invoking the handler, unhandled handler exceptions caught and answered `failed`/`INTERNAL_ERROR` with a generic message without leaking stack traces, missing capability handlers answered `failed`/`CAPABILITY_NOT_FOUND`, heartbeat loop retrying transient `TaskCanceledException`/`TimeoutException`/`HttpRequestException` with `1 s → 2 s → 5 s` backoff before resetting to `HeartbeatInterval` on success, stopping and closing the hub connection immediately in `EndAsync` on 401 `"credential revoked"` or 404 `"agent deregistered"`, graceful drain on stop without deregistering unless `DeregisterOnStop=true`).
* `AersAgentConnection`: publishes terminal `task.result` onto `TaskHandle` (scheduling caller continuations on `handle.Completion`) and invokes `ResultReceived` synchronously **before** queuing `task.ack` asynchronously (`AutoAcknowledge=true`, avoiding receive-loop deadlocks; callers needing post-business-logic ack can handle inside `ResultReceived` or disable `AutoAcknowledge`); re-acks duplicates after reconnect so redelivery storms stop (closes F5 / D-ACK); implements `GetServerInstanceAsync` (`Whoami`).
* `src/AERS.AgentConsole` (assembly `aers`, unified CLI in `Cli/` and `Commands/`): dispatches `run`, `discover`, `call`, `watch`, `inspect`, `scenario`, `demo recursive`. Configuration order: `appsettings.json` → environment (`AERS__BaseUrl`, `AERS__RegistrationKey`, `AERS__ApiKey`, `AERS__Domain`) → flags (`--base-url`, alias `--url`). Exit codes per A80: 0 success/PASS, 1 task failed or scenario FAIL, 2 usage/config error, 3 server unreachable or auth failure.

### Command cheat sheet and example outputs

```bash
# Host a reference agent (resumes credential in ./.aers-agents/)
aers run company-research --agent-key cr-manual --base-url http://localhost:8080 --registration-key "$AERS__RegistrationKey"
# [Company Research Agent] registered id=584bd65e-5040-4823-bd44-9ed32146061c
# [Company Research Agent] connected
# [Company Research Agent] running in domain jobhunt; press Ctrl+C to stop
# [Company Research Agent] heartbeat ok
# [Company Research Agent] invocation cff77c28 research_company -> completed in 59 ms

# Discover online agents (works with --api-key / AERS__ApiKey alone)
aers discover --domain jobhunt --online-only --json
# { "agents": [ { "name": "Company Research", "domain": "jobhunt", ... } ], "nextCursor": null }

# Call a capability synchronously or asynchronously
aers call --capability research_company --input '{"companyName":"Acme"}' --wait 15
# discovered Company Research (<uuid>) offering research_company
# task <taskId> submitted (status working)
# status completed
# { "companyName": "Acme", "industry": "...", "sizeBand": "...", "summary": "...", "rating": 4.4 }

aers call --capability recommend_jobs --input-file payload.json --async
# task <taskId> submitted (status working)

# Watch or inspect a task (use --follow to walk UPSTREAM_FAILED.details.childTaskId)
aers watch <taskId> --timeout 60
aers inspect <taskId> --follow --agent-key cr-manual
```

### Differences found / assumptions

* Against the real server, `DELETE /agents/{id}` revokes credentials and sets `DeletedAt` atomically, so `ApiKeyAuthenticationHandler` returns `401` (`"credential revoked"`) before `AgentRegistryService.HeartbeatAsync` can return `404`. `IT_W10_10` verifies both the real `DELETE` and the host's `404` (`"agent deregistered"`) stop path; `IT_W10_11` verifies direct credential revocation (`401` -> `"credential revoked"`).
* Local schema validation in `AgentHost` (`IT_W10_12`) is exercised over the real hub by resuming an identity whose registered schema is open with a stricter local card schema.

### How to verify

```bash
dotnet test --filter "FullyQualifiedName~AgentHostTests|FullyQualifiedName~AgentConsoleCliTests"
AERS_RUN_INTEGRATION_TESTS=1 dotnet test --filter "FullyQualifiedName~AgentHostIntegrationTests"
```

### Not built or run

* None — `AgentHostTests`, `AgentConsoleCliTests`, `AgentHostIntegrationTests` (`IT_W10_01…12`), and live `aers run company-research` / `discover` / `call` / `inspect` against the demo-profile Compose stack all ran and passed.

## T-05 — Real scenario runner

### What was built

* `src/AERS.DummyAgent.Core/Scenarios/`: `ScenarioRunner`, `ScenarioCli`, `ScenarioCatalog`, `ScenarioRun`, `AsyncScenarios` (named `RedeliveryQuietPeriod` = 1.5 s since `GET /tasks/{id}` does not expose `acknowledged_at`), `RecursionScenarios`, `PolicyScenarios`, `JobHuntScenarios`, `MultiInstanceScenarios`, and `DockerComposeAuditProbe`. `RunDry` was removed (decision A81).
* Reachable from both `aers scenario <name|list|all|multi>` and `dummy-agent scenario <name|list|all|multi>`.
* Exit codes: `0` all passed, `1` any scenario failed, `2` usage error, compose/Docker unavailable (`SKIP`), or missing audit probe for `orphan-root` (`UNVERIFIED`, never `PASS`). When the Compose stack is running, `DockerComposeAuditProbe` verifies `orphanSuspect` directly against PostgreSQL `audit_events`.
* `aers scenario all` prints one `PASS`/`FAIL`/`SKIP`/`UNVERIFIED` line per scenario followed by a formatted summary table; `scripts/evidence/level3-agent-simulation.sh` and `EvidenceReport` (`ScenarioLogParser`) emit and validate all 18 scenario rows individually in `03-agent-simulation-result.md` (Level 3 is `PASS` only when all 18 scenarios + `S9-jobhunt` pass).
* Unit tests (`ScenarioRunnerTests` with in-memory `FakeAersServer`) cover real PASS and fault-injected FAIL paths for 17 of the 18 single-instance scenarios without Docker (`child-deadline` remains in `[DockerFact] IT_W10_25_ChildDeadline` because of its 3 s wall-clock child delay and server timeout-worker scan clamping).

### Scenario table (`ScenarioCatalog.All` — 18 scenarios)

| # | Name | Group | What it verifies |
|---|---|---|---|
| 1 | `async-ab` | Async (W7) | A submits to B; result arrives asynchronously and persists |
| 2 | `caller-offline` | Async (W7) | Offline caller receives redelivered result once and acks it |
| 3 | `timeout` | Async (W7) | Silent target expires with `TASK_TIMEOUT` |
| 4 | `target-reconnect` | Async (W7) | Target drops and returns within grace, still completes |
| 5 | `target-vanishes` | Async (W7) | Target never returns → `TARGET_UNAVAILABLE`, retryable |
| 6 | `child-deadline` | Async (W7) | Child deadline never exceeds parent deadline |
| 7 | `chain-abc` | Recursion (W6) | A→B→C parent/root/depth linkage |
| 8 | `cycle` | Policy (W8) | C calls back to A → `CYCLE_DETECTED` |
| 9 | `self-call` | Policy (W8) | A calls A → `CYCLE_DETECTED` |
| 10 | `depth` | Policy (W8) | Probing hits `DEPTH_EXCEEDED` at server limit |
| 11 | `rate-limit` | Policy (W8) | Burst hits `RATE_LIMITED` and recovers in next window |
| 12 | `cross-domain` | Policy (W8) | Cross-domain call/read rejected `DOMAIN_FORBIDDEN` |
| 13 | `revoked-key` | Policy (W8) | Deregistration revokes key, aborts hub, stops host |
| 14 | `orphan-root` | Policy (W8) | Busy target starting root task gets `orphanSuspect` audit hint |
| 15 | `jobhunt-register` | JobHunt (W10) | Four cards register and discover with exact schemas |
| 16 | `jobhunt-search` | JobHunt (W10) | `search_jobs` schema-valid, deterministic, enriched |
| 17 | `jobhunt-recommend` | JobHunt (W10) | `recommend_jobs` parallel fan-out, schema-valid, deterministic |
| 18 | `jobhunt-loopback` | JobHunt (W10) | `Loopback Industries` cycle propagates as `UPSTREAM_FAILED` |

Week 12 multi-instance catalog (`ScenarioCatalog.MultiInstance` — 5 scenarios, `aers scenario multi`): `lb-distribution`, `scale-smoke`, `instance-failover`, `caller-failover`, `redis-restart`.

### Differences found / assumptions

* `aers scenario list` works offline without requiring `AERS__RegistrationKey`.

### How to verify

```bash
dotnet test --filter "FullyQualifiedName~ScenarioRunnerTests"
dotnet run --project src/AERS.AgentConsole -- scenario list
AERS_RUN_INTEGRATION_TESTS=1 dotnet test --filter "FullyQualifiedName~ScenarioIntegrationTests"
aers scenario all   # against a running demo-profile server
```

### Not built or run

* None — `ScenarioRunnerTests`, `ScenarioIntegrationTests` (`IT_W10_20…39`), and live `scenario all` (18/18 PASS, `note/20261206-123103/03-agent-simulation-result.md`) all ran and passed.

## T-06 — Recursive end-to-end demo (`aers demo recursive`)

### What was built

* `src/AERS.AgentConsole/Demo/`: `RecursiveDemoCommand`, `RecursiveDemoRunner`, `AgentFactory`, `DemoRenderer`, `TraceTreeBuilder`, `TimelineBuilder`, `DemoModels`, `UpstreamDetails`.
* Runs 7 verdict rows across 5 labelled acts (`1`, `2`, `3`, `4`, `5a`, `5b`, `5c`), emitting either colored text (timeline + client-side ASCII task tree + verdict table) or typed JSON (`--json`).
* Profile guard probes `details.maxDepth` before acts 3–5 and exits 2 if the server is not configured with the demo profile.

### Differences found / assumptions

* "Child ends no later than parent" (act 5b) compares `completedAt` with a 1.5 s tolerance because the timeout worker may expire both tasks in the same scan tick.
* Act 5c uses `caller → chain → dropping agent`; the dropping agent is the middle of the three agents.
* `AgentHost` now sends `task.ack` (T-04 merged), so results are acknowledged during the demo.

### How to verify

```bash
dotnet test --filter "FullyQualifiedName~RecursiveDemoUnitTests"
AERS_RUN_INTEGRATION_TESTS=1 dotnet test --filter "FullyQualifiedName~RecursiveDemoIntegrationTests"
aers demo recursive --base-url http://localhost:8080 --registration-key <key> --json
```

### Not built or run

* None — `RecursiveDemoUnitTests`, `RecursiveDemoIntegrationTests` (`IT_W11_01…08`), and live `aers demo recursive --json` (7/7 PASS, `note/20261206-123103/07-recursive-demo-result.md`) all ran and passed.

## T-07 — Recursive test matrix and dumb-relay proof

### What was built

* **Recursive integration matrix** (`test/AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs`, `ChainHarness.cs`, `IT_W11_20…45`): verifies chains of length 2–4, parallel fan-out concurrency and independent completion, cycle detection (`A→A`, `A→B→A`, `A→B→C→A`, `A→B→C→B`, `A→B→B`), non-cycles (diamond/sequential reuse), exact depth boundary (`MaxRecursionDepth=3` allowed vs depth 4 rejected), `UPSTREAM_FAILED` propagation and enrichment fault tolerance vs protection rejections, deep timeout monotonicity, mid-chain reconnect within grace, root caller redelivery + ack, and fan-out rate limiting.
* **Dumb-relay runtime proof** (`test/AERS.UnitTests/Recursion/DumbRelayIntegrationTests.cs`, `IT_W11_50`): asserts only the 5 baseline audit event types appear, every `task.created` names an agent that received the parent `task.invoke`, and total task rows match the client trace.
* **Architecture tests** (`test/AERS.UnitTests/Recursion/ArchitectureTests.cs`, always run without Docker):
  1. `ServerHasNoDomainKnowledge`: scans source files and compiled assemblies of `Domain`, `Application`, `Infrastructure`, and `API` for forbidden domain terms (`jobhunt`, `job_search`, `analyze_cv`, `research_company`, `recommend_jobs`, `search_jobs`) outside the A84 allow-list (`appsettings*.json`, `docs/`).
  2. `ServerProjectsDoNotReferenceClients`: verifies none of the four server projects reference `AERS.ReferenceAgents`, `AERS.DummyAgent*`, or `AERS.AgentClient`.
* Full test inventory and hand-written intent rows live in `docs/week-10-test-matrix.md`.

### Differences found / assumptions

* `"TargetDomain": "jobhunt"` in `appsettings.Development.json` is explicitly permitted by contract A84's allow-list.

### How to verify

```bash
dotnet test --filter "FullyQualifiedName~ArchitectureTests"
AERS_RUN_INTEGRATION_TESTS=1 dotnet test --filter "FullyQualifiedName~Recursion"
```

### Not built or run

* None — `ArchitectureTests`, `RecursiveMatrixIntegrationTests`, and `DumbRelayIntegrationTests` all ran and passed (`note/20261206-123103/02-integration-test-result.md`).

## T-08 — Containers, Compose stack, Nginx load balancer and migrations

### What was built

* `src/AERS/Dockerfile`: multi-stage build (`mcr.microsoft.com/dotnet/sdk:10.0` → `aspnet:10.0`), non-root user (`USER $APP_UID`), `ASPNETCORE_URLS=http://+:8080`, `HEALTHCHECK` against `GET /health` using Debian's built-in bash `/dev/tcp/127.0.0.1/8080` (since the `aspnet:10.0` runtime image ships neither `curl` nor `wget`) checking for HTTP `200`.
* `.dockerignore` at the solution root (added in R-11 per A86) excluding `**/bin`, `**/obj`, `.git`, `.env*`, `note/`, `TestResults/`, `.aers-agents/`, `**/*.user`.
* `deploy/docker-compose.yml`, `deploy/docker-compose.demo.yml` (A91 demo profile overrides), `deploy/nginx/nginx.conf` (round-robin upstream across `aers-1:8080` and `aers-2:8080`, WebSocket `Upgrade`/`Connection` forwarding, no sticky sessions), `deploy/.env.example`, `deploy/README.md`, and `scripts/deploy/smoke.sh`.
* One-shot `migrator` service runs `dotnet API.dll --migrate-only` (A87); `aers-1` and `aers-2` start only after `migrator` exits `0`.
* Server identity (A88): `InstanceHeaderMiddleware` emits `X-Aers-Instance: <id>` on every HTTP response when `Aers:Instance:ExposeHeader=true`; `GET /health` returns `{ "status": "ok", "instance": "<id>" }`; `AgentHub.Whoami()` returns `{ instanceId, connectionId }`. Covered by `InstanceIdentityIntegrationTests` (`IT_W12_01…05`).

### Differences found / assumptions

* Legacy root `Dockerfile` and `docker-compose.dev.yml` were reconciled in R-11 so `src/AERS/Dockerfile` and `deploy/` are the single source of truth (documented in `deploy/README.md`).

### How to verify

```bash
AERS_RUN_INTEGRATION_TESTS=1 dotnet test --filter "FullyQualifiedName~InstanceIdentityIntegrationTests"
scripts/deploy/smoke.sh
```

### Not built or run

* None — `InstanceIdentityIntegrationTests` (`IT_W12_01…05`) and `scripts/deploy/smoke.sh` (`note/20261206-123103/05-compose-smoke-result.md`) both ran and passed.

## T-09 — Redis backplane and multi-instance correctness

### Audit: what assumed a single instance

| Place | Verdict |
|---|---|
| `LiveConnectionTracker` | Instance-local by design: aborts connections held locally; revocation reaches the right instance via Redis pub/sub (`Snapshot()` added for graceful shutdown) |
| Startup purge | OK (fixed instance ids `aers-1`/`aers-2`) |
| `ConnectionTerminationSubscriber` | OK: every instance subscribes, holder aborts (`IT_W12_32`) |
| `RedisDisconnectTracker` / disconnect grace | OK: Redis sorted set shared by all instances |
| `TaskTimeoutWorker` | OK: every instance scans, compare-and-set in PostgreSQL guarantees once-only transition (`IT_W12_33`) |
| Redelivery trigger (`OnConnectedAsync`) | OK: runs on accepting instance, reads PostgreSQL (`IT_W12_30/31`) |
| `RedisRateLimiter` | OK: shared Redis counter (`IT_W12_34`) |
| `SignalRMessageRelay` | Enabled SignalR Redis backplane (`A89`) so cross-instance `Clients.Client(conn)` delivers reliably |
| `RedisConnectionRegistry.ResolveAsync` | Checks `IInstanceLiveness.IsAliveAsync` and lazily removes dead-instance mappings (`A90`) |
| Connection mappings after Redis restart | `InstanceLivenessWorker` repairs missing mappings of live connections (`IT_W12_35`) |
| Graceful stop | Removes alive key, releases local mappings with disconnect marks, then drains (`A90`) |

### What was built

* `Aers:Redis:UseBackplane` (default `true`): `AddApiRealtime` wires `AddStackExchangeRedis` with channel prefix `{KeyPrefix}signalr` and `AbortOnConnectFail=false`.
* `InstanceOptions` (`ExposeHeader`, `LivenessIntervalSeconds`, `LivenessTtlSeconds`, `GracefulShutdownCleanup`) validated on start (`TTL > interval`).
* `IInstanceLiveness` (`Application`) and `RedisInstanceLiveness` (`Infrastructure`, key `{prefix}instance:{id}:alive`).
* `InstanceLivenessWorker` (`API`): writes initial alive key in `StartAsync`, refreshes every interval, repairs missing mappings after Redis restart, and cleans up gracefully on `ApplicationStopping`.
* Tests: `test/AERS.UnitTests/MultiInstance/BackplaneIntegrationTests.cs` (`IT_W12_10…40`).

### Differences found / assumptions

* `AgentHost.cs` and `AgentHostOptions.cs` discrepancies discovered during T-09 were resolved in R-03 and R-05.
* Instance ids in in-process tests use unique suffixes (`aers-1-<suffix>`/`aers-2-<suffix>`) so parallel fixtures sharing Redis do not purge each other's mappings.

### How to verify

```bash
dotnet build SE122.slnx
AERS_RUN_INTEGRATION_TESTS=1 dotnet test --filter "FullyQualifiedName~MultiInstance"
```

### Not built or run

* None — `BackplaneIntegrationTests` (`IT_W12_10…40`) ran and passed (`note/20261206-123103/02-integration-test-result.md`).

## T-10 — Failure drills, chaos scripts and scale smoke

### What was built

* Client resilience (A92): `AgentReconnectPolicy` (`0, 1, 2, 5, 10 s` then `10 s` indefinitely), `WebSocketsOnly` default (`SkipNegotiation = true`), and `AgentClientLongOutageTests`. The heartbeat loop transient timeout bug reported here was fixed in R-05.
* Multi-instance scenarios (`ScenarioCatalog.MultiInstance`, `aers scenario multi`): `lb-distribution`, `scale-smoke` (20 agents, 200 tasks, ≥30% connections per instance, ≥20% cross-instance, 0 lost, 0 duplicate), `instance-failover`, `caller-failover`, `redis-restart`.
* Chaos scripts: `scripts/chaos/kill-instance.sh`, `restart-redis.sh`, `pause-postgres.sh`, `run-drill.sh`.
* In-process failover/distribution tests: `test/AERS.UnitTests/MultiInstance/InstanceFailoverIntegrationTests.cs` (`IT_W12_50…60`).

### Differences found / assumptions

* `scale-smoke` latency stats (p50/p95) are informational only; performance thresholds belong to Week 14.

### How to verify

```bash
dotnet test --filter "FullyQualifiedName~AgentClientLongOutageTests|FullyQualifiedName~ScenarioRunnerTests"
AERS_RUN_INTEGRATION_TESTS=1 dotnet test --filter "FullyQualifiedName~MultiInstance"
scripts/chaos/run-drill.sh
```

### Not built or run

* None — `AgentClientLongOutageTests`, `ScenarioRunnerTests`, `InstanceFailoverIntegrationTests` (`IT_W12_50…60`), and `scripts/chaos/run-drill.sh` (5/5 multi-instance scenarios + Redis/Postgres chaos scripts, `note/20261206-123103/06-failure-drill-result.md`) all ran and passed.

## T-11 — Design documents sync (Spec R6)

### What was built

* Synchronized all Vietnamese design documents in `docs/design/` to Revision R6 (`Protocol-Specification-v3.md`, `05-decision-log-v3.md`, `AERS-Design-Diagrams-v3.md`, `Protocol-Sequence-Diagrams-v3.md`, `01-ke-hoach-15-tuan-v3.md`, `02-tech-stack-v3.md`, `03-mo-ta-de-tai-v3.md`, `04-tong-quan-component-va-tham-khao-v3.md`) and recorded the delta in `docs/design/sync-report-week-12.md`.
* Added `scripts/docs/check-design-docs.sh` (balanced code fences, `@startuml` = `@enduml`, valid JSON blocks, no obsolete undelivered-set text).

### Differences found / assumptions

* Spec 3.1 keeps the `submitted → failed` edge for dispatch failure (`TARGET_UNAVAILABLE`) and expiry before `working` (`TASK_TIMEOUT`), removing only the Policy-reject cause per OD-3. Recorded as explicit decision **D12-09** (**Adopted R6 — needs owner confirmation**) in `05-decision-log-v3.md` and `sync-report-week-12.md` §3 (R-10f).
* Removed the nonexistent `ADR-W8-05` reference from `05-decision-log-v3.md` (R-10e).

### How to verify

```bash
scripts/docs/check-design-docs.sh docs/design
plantuml -checkonly docs/design/*.md
```

### Not built or run

* None — both `scripts/docs/check-design-docs.sh docs/design` and PlantUML syntax validation via `docker run --rm -v "$PWD:/work:ro,z" -w /work plantuml/plantuml -checkonly ...` (PlantUML 1.2026.10, 43/43 diagrams compiled, exit 0) ran and passed.

## T-12 — Final regression, test matrix, evidence and Definition of Done

### What was built

* Extended `scripts/evidence/run-all.sh` with levels 5 (compose smoke), 6 (failure drills), and 7 (`aers demo recursive --json` with typed `DemoParser` validation and secret scanning).
* Extended `tools/EvidenceReport` with bidirectional `--check-docs` (every `IT_W*` id mentioned in `docs/*.md` must exist in `test/`, and every `IT_W*` id defined in `test/` must appear in `docs/week-10-test-matrix.md`) and `--matrix` catalog regeneration (181 test ids defined).
* Updated `scripts/verify.sh` to report `BUILD OK | UNIT <passed>/<executed> | IT <passed>/<executed> | ARCH ok | DOCS ok` (with `IT skipped (no Docker)` when Docker is unavailable) and enforce A71 skip reasons on every `.trx` file.
* Added `docs/week-10-manual-testing.md` (15 manual checks against the compose stack) and `docs/week-10-test-matrix.md`.

### Differences found / assumptions

* All projects (`deploy/`, `src/AERS.AgentConsole/Demo`, `InstanceHeaderMiddleware`, `IT_W11_*`, `ArchitectureTests`) are present in the repository and compile under `SE122.slnx`.

### How to verify

```bash
dotnet test tools/EvidenceReport.Tests/EvidenceReport.Tests.csproj
dotnet run --project tools/EvidenceReport -- --check-docs --repo .
scripts/verify.sh
scripts/evidence/run-all.sh --levels 0,1,2,5,6
```

### Not built or run

* Level 4 cases T12 and T13 remain `PARTIAL` in `note/20261206-123103/04-manual-test-result.md` because `AERS_API_LOG` was not wired to a host file during the Compose run; T1–T11 and Levels 0, 1, 2, 3, 5, 6, 7 all passed.

## Remediation log (R-01 … R-13)

* **R-01**: Unified full command dispatch (`run`, `discover`, `call`, `watch`, `inspect`, `scenario`, `demo recursive`) in `ConsoleApp`; added `ScenarioCommand` calling `ScenarioCli.RunAsync`; mapped `ServerUnreachableException` and 401/403 to exit code 3; added per-command unit tests in `AgentConsoleCliTests`.
* **R-02**: Removed duplicate root `ConsoleArguments`/`ConsoleSettings` and moved command files into `src/AERS.AgentConsole/Commands/`; accepted `--base-url` with `--url` alias and optional `RegistrationKey`/`ApiKey`.
* **R-03**: Added `AERS.ReferenceAgents` and `AERS.AgentConsole` to `SE122.slnx` and `test/AERS.UnitTests/AERS.UnitTests.csproj`; synchronized missing `AgentHost`/`AgentHostOptions` members (`record`, `TimeProvider`, `InvocationObserver`, local `InputSchemaValidator`, constructor capability check, deregister guard) and fixed test harness compile/race issues.
* **R-04**: Wired `--agent-key` in `RunCommand` and `CliSession`, added `RequireOnly` flag validation across all commands, verified all 15 manual check flags, and added unit tests per flag.
* **R-05**: Fixed `AgentHost.HeartbeatAsync` to only exit on `OperationCanceledException` when `cancellationToken.IsCancellationRequested`, retrying `TaskCanceledException`/`TimeoutException` transiently; added unit test.
* **R-06**: Added integration tests `IT_W10_05…12` in `AgentHostIntegrationTests.cs` and added them to `docs/week-10-test-matrix.md`.
* **R-07**: Fixed `scripts/verify.sh` `trx_counts` to exclude skipped tests from the `UNIT` denominator, avoid `.trx` filename collisions, and fail on any skip reason other than the A71 switch message.
* **R-08**: Added `ScenarioCli.WriteSummaryTable` and unit tests verifying exact 18 single-instance + 5 multi-instance scenario counts/names, exit code 2 when Docker is unavailable, and pass/fail runner paths for all 18 scenarios.
* **R-09**: Replaced heuristic `DemoParser` with strict typed JSON parsing (`verdict.total == 7`, `allPassed == true`, acts `1,2,3,4,5a,5b,5c` all `passed:true`, anything else `FAIL`), passed Level 7 key via `AERS__RegistrationKey` env only, sanitized `run-info.json` commands, added `SecretScanner`, fixed `DocChecks.FindTests` attribute scanning, ran Level 7 before Levels 5–6 tear down Compose, updated `AERS.HubProbe` to `WebSocketsOnly`/`SkipNegotiation` + `manual-cases.sh` SQL/ack checks, hardened `deploy/nginx/nginx.conf` (`worker_processes 1`, `proxy_connect_timeout 2s`, dedicated `aers_hub` round-robin upstream), and added fixture tests.
* **R-10**: Merged T-01…T-12 sections into `docs/week-10-implementation.md`, removed stale snapshot references, changed DoD #14 to `[~]`, added reverse matrix check to `--check-docs`, regenerated `docs/week-10-test-matrix.md` (181 ids) with hand-written intent rows for `IT_W10_01…12` and `IT_W11_01…08`, removed nonexistent `ADR-W8-05` citation, and recorded decision `D12-09` in `05-decision-log-v3.md`, `sync-report-week-12.md`, Spec 3.1, and diagram D15.
* **R-11**: Added solution-root `.dockerignore`, removed legacy root `Dockerfile`, `docker-compose.dev.yml`, and stale `TestResults/unit.trx`, kept `src/AERS/docker-compose.dev.yml` + `deploy/` (documented in `deploy/README.md`), and ignored `note/*/evidence/raw/` and `note/*/evidence/status/` in `.gitignore`.
* **R-12**: Retargeted `src/AERS.AgentClient` to `net10.0`, bumped `Microsoft.AspNetCore.SignalR.Client` and `Microsoft.Extensions.Logging.Abstractions` to `10.0.15` in `AERS.AgentClient` and `AERS.UnitTests`, and bumped `Microsoft.AspNetCore.SignalR.StackExchangeRedis` to `10.0.15` in `API` (resolving NuGet audit warnings `NU1902`/`NU1903` under `-warnaserror`).
* **R-13**: Verified all JobHunt fixture facts (`Acme`, `Loopback Industries`, `dotnet` ≥ 5 jobs / ≥ 3 companies, `loopback` only `Loopback Industries`, 12 companies, 40 jobs / ≥ 8 companies / ≥ 5 cities, exact 61 skills) in `JobHuntFixtureTests`.

## Definition of Done of the Week 10–12 batch

Legend: `[x]` verified with real execution evidence, `[~]` implemented and unit-tested / structurally checked (live compose stack or PlantUML render still needed), `[ ]` not verified.

**Part 0**
- [x] 1. `dotnet test` 0 failed, only switch-skips (`333/333`, 187/187 A71 switch skips verified); with `AERS_RUN_INTEGRATION_TESTS=1`: `520/520` passed, 0 failed, 0 skipped (`scripts/verify.sh` → `BUILD OK | UNIT 333/333 | IT 520/520 | ARCH ok | DOCS ok`; `note/20261206-123103/00-build-test-result.md`, `01-unit-test-result.md`, `02-integration-test-result.md`)
- [x] 2. Evidence run produces dated reports; no "NOT RUN" for an executed case — `scripts/evidence/run-all.sh --base-url http://localhost:8080 --levels 0,1,2,3,4,5,6,7` exited 0 (`note/20261206-123103/00…07-*-result.md`, `run-info.json`, secret scan clean)

**Part I**
- [x] 3. Four reference agents register, discovery returns them with schemas, outputs validate, deterministic — `JobHuntFixtureTests`, `ReferenceAgentBehaviorTests`, `ReferenceAgentContractTests`, `IT_W10_34…37`, and live `S9-jobhunt` + `jobhunt-*` scenarios (`note/20261206-123103/03-agent-simulation-result.md`)
- [x] 4. `AgentHost` acks results; no redelivery after the ack; identity survives restart — `AgentHostTests` (`23/23`), `AgentHostIntegrationTests` (`IT_W10_01…12`), and `IT_W12_31` (`note/20261206-123103/02-integration-test-result.md`)
- [x] 5. `aers scenario all` → 18 PASS against the demo profile — 18/18 scenarios passed live against the demo-profile Compose stack (`note/20261206-123103/03-agent-simulation-result.md`)
- [x] 6. Console commands work end to end — `AgentConsoleCliTests` (`18/18`), `IT_W10_09`, and live `aers run company-research`, `aers discover --domain jobhunt --online-only`, `aers call --capability research_company --input '{"companyName":"Acme"}'`, and `aers inspect <taskId>` passed against `http://localhost:8080`

**Part II**
- [x] 7. Recursive demo: 7 PASS rows — `RecursiveDemoUnitTests`, `IT_W11_01…08`, and live `aers demo recursive --json` (`7 of 7 verdict rows PASS (1, 2, 3, 4, 5a, 5b, 5c)` in `note/20261206-123103/07-recursive-demo-result.md`)
- [x] 8. `IT_W11` matrix green — `IT_W11_01…08` and `IT_W11_20…50` all passed (`note/20261206-123103/02-integration-test-result.md`)
- [x] 9. Architecture test proves no domain knowledge and no client references — `ArchitectureTests` passed (`ARCH ok` in `scripts/verify.sh`)

**Part III**
- [x] 10. Compose stack starts from clean with one command; smoke passes — `scripts/deploy/smoke.sh` passed (`10 aers-1`, `10 aers-2`, `6 consecutive GETs answered by aers-2` after stopping `aers-1`; `note/20261206-123103/05-compose-smoke-result.md`)
- [x] 11. Cross-instance relay works; stale mapping after instance death gives `TARGET_UNAVAILABLE` — `BackplaneIntegrationTests` (`IT_W12_10…40`) and `InstanceIdentityIntegrationTests` (`IT_W12_01…05`) passed (`note/20261206-123103/02-integration-test-result.md`)
- [x] 12. Failure drills pass; scale smoke 200/200 with both instances loaded — `InstanceFailoverIntegrationTests` (`IT_W12_50…60`) and live `scripts/chaos/run-drill.sh` passed: `lb-distribution` (`aers-1 x3, aers-2 x3`), `scale-smoke` (`aers-1=10, aers-2=10`, `200/200 completed`, `100/200` crossed instances, 0 lost/duplicate), `instance-failover`, `caller-failover`, `redis-restart`, `restart-redis.sh`, `pause-postgres.sh` (`note/20261206-123103/06-failure-drill-result.md`)
- [x] 13. Two-worker exactly-once transition test green — `IT_W12_33` passed (`note/20261206-123103/02-integration-test-result.md`)

**Docs**
- [x] 14. Spec R6, decision log, diagrams, plan synchronized (T-11) — `scripts/docs/check-design-docs.sh docs/design` passed (`DOCS ok`) and `plantuml/plantuml -checkonly` (PlantUML 1.2026.10) compiled all 43/43 diagrams with exit code 0
- [x] 15. Test matrix, manual guide and evidence folder exist; unverified items listed honestly — matrix (181 ids) verified with `EvidenceReport --check-docs`; `note/20261206-123103/` committed with reports (T12–T13 `PARTIAL` without `AERS_API_LOG` noted honestly)

## Known limits (final report ready)

* A `task.invoke` in flight when an instance dies can be lost (SignalR gives no delivery receipt); the Task then ends by timeout.
* `task.invoke` is not redelivered after the target reconnects; `task.result` is (at least once, until `task.ack`).
* A crashed instance leaves no disconnect mark, so a target that never returns ends by `TASK_TIMEOUT` instead of `TARGET_UNAVAILABLE`.
* One hub connection per agent (the last one wins).
* No API key rotation and no JWT; the rate limit applies to `task.create` only.
* No real load test: `scale-smoke` proves distribution and zero loss only; performance is measured in Week 14.
* The Loopback cycle uses the reserved fixture company `Loopback Industries` as a deliberate trigger.
* In `note/20261206-123103/04-manual-test-result.md`, Level 4 cases T1–T11 passed while T12 and T13 remain `PARTIAL` because `AERS_API_LOG` was not redirected to a host file during the Compose run.
