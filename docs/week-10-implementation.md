# Week 10 implementation notes

## T-03 — JobHunt reference agents library

### What was built

`src/AERS.ReferenceAgents` (net10.0, references only `AERS.AgentClient`) with four deterministic agents:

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

* A78 says a failed enrichment child is tolerated, while A82/T-05/T-06 require the Loopback cycle to reach the root as `UPSTREAM_FAILED`. Resolution: Job Search tolerates ordinary enrichment failures (timeout, unavailable, validation, thrown exceptions) but **never swallows a protection rejection**: `CYCLE_DETECTED`, `DEPTH_EXCEEDED`, or `UPSTREAM_FAILED` whose `childCode` is one of those.
* Recommendation reads job tags and company rating from the shared fixtures by `jobId`/name (the card output of Job Search has no tags or ratings).
* `childTaskId` in `UPSTREAM_FAILED.details`: `AgentCallContext.CallChild` returns only a `TaskOutcome`, so the host's `CallChild` implementation (T-04/T-06) must call `TraceCollector.NoteChildTask(parentTaskId, capability, childTaskId)` (`null` when rejected). Without a trace the value is `null`.
* Client-side error codes: `CAPABILITY_NOT_FOUND` (discovery found nobody; this code is produced by the agent, not by the server), `CHILD_CALL_FAILED` (unexpected exception from `CallChild`).
* Capability lookups are cached per handler (one host); on `AGENT_NOT_FOUND`/`TARGET_UNAVAILABLE` the cache entry is refreshed and the call is retried once only when discovery returns a different agent.
* `AERS.AgentClient` and `AERS.DummyAgent.Core` still target net8.0 in the supplied repository (T-01 only retargets `AERS.DummyAgent`); net10.0 projects can reference them.

### How to verify

```bash
dotnet build SE122.slnx
dotnet test --filter "FullyQualifiedName~AERS.UnitTests.JobHunt|FullyQualifiedName~ReferenceAgentContractTests"
```

Tests run in-process (`InProcessMesh` emulates ancestor chains, depth limit and child task ids); no server or Docker needed.

## T-06 — Recursive end-to-end demo (`aers demo recursive`)

### Differences found first (existing code vs. what T-06 assumes)

| Assumed by T-06 | Found in the repository | What T-06 did |
|---|---|---|
| `AgentHost` (T-04) | Missing | Added the subset T-06 needs in `AERS.AgentClient/Hosting` with the frozen signatures of contract 1.8 (`StartAsync`, `StopAsync`, `Running`, `StopReason`, `AgentId`, `Connection`, `Client`): register-or-resume, hub, handlers registered before start, heartbeat loop with stop reasons (401 credential revoked, 404 agent deregistered), drain on stop, optional deregistration. Added `HttpClient` and `TransportFactory` options so tests can run in-process. **Not included (stays in T-04):** `task.ack`, local input validation, `GetServerInstanceAsync`/`Whoami`. |
| `src/AERS.AgentConsole` (T-04) | Missing | Added the project (assembly `aers`) with only `demo recursive`. Other commands exit 2 with a message. |
| Server probe "as in T-05" | Missing | Own probe in the demo (see below). |
| `CallChild` publishing child ids (A83) | Not implemented anywhere | Implemented in `Demo/AgentFactory.cs` for reference agents and Dummy chain agents (`NoteChildTask`, `null` when rejected). |

### How it works

* `Demo/AgentFactory.cs` hosts every agent in this process through `AgentHost`, with its own credential kept in memory only. Reference agents get an `AgentCallContext` whose `CallChild` submits through the agent's own hub connection and whose `FindAgentByCapability` uses discovery (own domain, online only, excluding itself). Dummy agents (acts 5) are wrapped so their invocations reach the same `TraceCollector`.
* `Demo/RecursiveDemoRunner.cs` runs the acts. Each act prints its expectation, runs, asserts, and prints PASS/FAIL. Acts 1–4 share one cast (four reference agents plus a `caller`, domain `jobhunt` or `--domain`); acts 5a/5b/5c use fresh Dummy agents in a unique domain. Every `await using` set deregisters its agents.
* The task tree and timeline are built from the trace only (`TraceTreeBuilder`, `TimelineBuilder`); no server endpoint was added. Orphan invocations go under a synthetic root and are flagged; rejected children appear as `x <capability> rejected <CODE> (no task)`.
* Act 4 also follows `details.childTaskId` through `GET /tasks/{id}` (using the client of whichever hosted agent takes part in the task) down to the level whose `childTaskId` is `null` and `childCode` is `CYCLE_DETECTED`.
* **Profile guard (exit 2).** Before acts 3–5 the demo runs a throwaway chain of six Dummy agents and reads `details.maxDepth` from the `DEPTH_EXCEEDED` rejection; it refuses a depth outside 3..4. In acts 5b/5c a root task that does not end within `--max-wait` (default 25 s) also means "not the demo profile" and gives exit 2 with the settings to apply.
* Exit codes: 0 all acts PASS, 1 an act failed, 2 usage/profile, 3 server unreachable or authentication failure.

### Decisions and assumptions

* "Child ends no later than parent" (5b) compares `completedAt` with a 1.5 s tolerance because the worker may expire both tasks in the same tick.
* 5c uses `caller -> chain -> dropping agent`; the dropping agent is the middle of the three agents.
* Ack is not part of this build, so redelivery after reconnect is unchanged until T-04.

### How to verify

```bash
dotnet build SE122.slnx
dotnet test --filter "FullyQualifiedName~RecursiveDemoUnitTests"
AERS_RUN_INTEGRATION_TESTS=1 dotnet test --filter "FullyQualifiedName~RecursiveDemoIntegrationTests"
dotnet run --project src/AERS.AgentConsole -- demo recursive --base-url http://localhost:8080 --registration-key <key>
```

## T-09 — Redis backplane and multi-instance correctness

### Differences found first (supplied repository vs. what T-09 assumes)

| Assumed | Found | What was done |
|---|---|---|
| T-08 server side applied | `InstanceHeaderMiddleware`, the compose files and the T-08 tests are present, but `Program.cs` did not register the middleware or handle `--migrate-only`, `AgentHub` had no `Whoami`, `/health` had no `instance`, `InstanceOptions` had only `Id` (the middleware referenced a missing `ExposeHeader`, so the API project did not compile) | Added the missing pieces (A87, A88) together with T-09 |
| Whole `AERS.AgentClient`/`AgentHost` of T-04 | `Hosting/AgentHost.cs` and `AgentHostOptions.cs` are the older subset (class options, no `InvocationObserver`/`TimeProvider`, no local input validation) while callers and tests use the full version | **Not touched** (outside T-09/T-10). Build errors in that area are pre-existing |

### Audit: what assumed a single instance

| Place | Verdict |
|---|---|
| `LiveConnectionTracker` | Instance-local by design: it only aborts connections held here. Revocation reaches the right instance through Redis pub/sub. OK; `Snapshot()` added for the shutdown |
| Startup purge | OK (fixed ids); also needed for mappings of a previous run |
| `ConnectionTerminationSubscriber` | OK: every instance subscribes, the holder aborts (test IT_W12_32) |
| `RedisDisconnectTracker` / disconnect grace | OK: Redis sorted set shared by all instances; the worker on any instance may process it |
| `TaskTimeoutWorker` | OK: every instance scans, each transition is a PostgreSQL compare-and-set; the loser does not push (test IT_W12_33) |
| Redelivery trigger (`OnConnectedAsync`) | OK: runs on the accepting instance, reads PostgreSQL (tests IT_W12_30/31) |
| `RedisRateLimiter` | OK: Redis counter shared (IT_W12_34) |
| `SignalRMessageRelay` | **Needed change**: without a backplane a message for a connection held elsewhere is silently dropped. Fixed with the backplane (A89); documented limit below |
| `RedisConnectionRegistry.ResolveAsync` | **Needed change**: a mapping of a dead instance made the relay send into the void. Fixed with liveness (A90) |
| Connection mappings after Redis lost its data | **Bug found**: connections survive, mappings do not, nothing makes the agent reconnect. Fixed by a mapping repair in the liveness worker (test IT_W12_35) |
| Graceful stop | **Needed change**: the old code left mappings until the next start. Fixed (A90) |

### What was built

* `Aers:Redis:UseBackplane` (default true). `AddApiRealtime(IConfiguration)` calls `AddStackExchangeRedis` and configures the backplane from the `Aers:Redis` connection string with channel prefix `{KeyPrefix}signalr` and `AbortOnConnectFail=false`. Package `Microsoft.AspNetCore.SignalR.StackExchangeRedis` 10.0.11 (same version line as `Microsoft.AspNetCore.OpenApi`). The flag is read while services are registered.
* `InstanceOptions` extended (`ExposeHeader`, `LivenessIntervalSeconds`, `LivenessTtlSeconds`, `GracefulShutdownCleanup`) with `InstanceOptionsValidator` (values at least 1, TTL greater than interval, validated on start).
* `IInstanceLiveness` (Application) and `RedisInstanceLiveness` (key `{prefix}instance:{id}:alive`, TTL).
* `RedisConnectionRegistry.ResolveAsync` returns `null` for a mapping whose instance has no alive key and removes it with the existing compare-and-delete on the connection id, so the mapping of a live instance is never touched.
* `InstanceLivenessWorker` (API): writes the first key in `StartAsync` (the web server starts after hosted services, so no connection binds before its instance is alive), refreshes every interval, and repairs missing mappings of its live connections (never overwrites a mapping naming another connection).
* Graceful stop: on `ApplicationStopping` (fires before the server drains) the worker deletes the alive key, releases each local mapping with compare-and-delete **and records the disconnect mark** (so the grace logic of ADR-W7-03 still applies: a target that reconnects elsewhere clears it, one that never returns fails `TARGET_UNAVAILABLE` after the grace), then `PurgeInstanceAsync`. `HostOptions.ShutdownTimeout` is 15 s. `GracefulShutdownCleanup=false` skips this and makes a stop look like a crash (used by tests/drills).

### Sequences

* **Cross-instance task.** A (instance 1) `task.create` → registry resolves B → mapping `{conn, aers-2}`, alive key of aers-2 exists → relay `Clients.Client(conn)` on instance 1 → backplane → instance 2 delivers `task.invoke` → B's result enters instance 2 → notifier resolves A (instance 1) → relay → backplane → A.
* **Instance crash.** The alive key expires after the TTL. Mappings of that instance resolve to `null`: new tasks to its agents fail `TARGET_UNAVAILABLE` immediately; the stale mappings disappear lazily. Agents reconnect through the load balancer and re-bind (last connection wins). A target that held a `working` task and returns within the grace may still answer; no disconnect mark exists for a crashed instance, so a target that never returns ends by `TASK_TIMEOUT` (documented limit).
* **Graceful stop.** alive key removed, mappings released with a disconnect mark, SignalR drains, agents reconnect to the other instance.

### Known limits

* SignalR cannot report delivery: a `task.invoke` in flight when its connection dies may be lost and the task ends by timeout.
* A liveness key that expires although the instance is alive (pause longer than the TTL of 15 s) makes its connections unreachable until the next repair tick (≤ 5 s).
* After a Redis data loss, liveness keys come back within one tick and mappings within the next repair pass (≤ 5 s each).

### Tests

`test/AERS.UnitTests/MultiInstance/BackplaneIntegrationTests.cs` and `TwoInstanceHarness.cs`: IT_W12_10 (both directions, working event, result), 11 (Whoami), 12 (liveness refreshed), 20 (dead instance: immediate `TARGET_UNAVAILABLE`), 21 (stale mapping removed lazily, live one kept), 22 (graceful stop), 30/31 (redelivery across instances, acknowledged result not redelivered), 32 (revocation across instances), 33 (two workers, exactly once from history/audit/push counts), 34 (shared rate limit), 35 (mapping repair), 40 (no backplane). Instance ids are `aers-1-<suffix>`/`aers-2-<suffix>` because the fixture's Redis is shared and an instance purges the mappings of its own id on start.

### How to verify

```bash
dotnet build SE122.slnx
AERS_RUN_INTEGRATION_TESTS=1 dotnet test --filter "FullyQualifiedName~MultiInstance"
```

## T-10 — Failure drills, chaos scripts and scale smoke

### Client resilience (A92)

`AgentReconnectPolicy` (0, 1, 2, 5, 10 s, then every 10 s forever) and `WebSocketsOnly` were already in place; `AgentClientLongOutageTests` proves the policy never returns `null` or a delay above 10 s, and that after many reconnect cycles the handlers answer, a pending `TaskHandle` completes from a redelivered result and the result is acknowledged. **Finding (not changed, `AgentHost.cs` of the supplied repo is not the full T-04 file):** the heartbeat loop ends on any `OperationCanceledException`, including an `HttpClient` timeout. The one-line fix in `AgentHost.HeartbeatAsync` is `catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }` and adding `TaskCanceledException` to the transient `catch` that logs and retries.

### Scenarios (A81, A94)

New catalog `ScenarioCatalog.MultiInstance`, kept out of `scenario all` (which stays the 18 single-instance scenarios). Run with `scenario multi` or by name:

| Scenario | Needs compose | Passes when |
|---|---|---|
| `lb-distribution` | no (needs an LB) | 20 `GET /health` and 6 hub connections reach both instances |
| `scale-smoke` | no (needs an LB) | A94: `--agents 20 --tasks 200 --instances 2`: every instance holds at least 30 % of the connections, all tasks complete, exactly `tasks` invocations handled, 0 handled twice, at least 20 % of tasks cross instances; prints per-instance p50/p95 (informational) |
| `instance-failover` | yes | the instance holding B is killed while B works; outcome is `completed`, `TARGET_UNAVAILABLE` or `TASK_TIMEOUT` (the observed one is printed); a task created after the kill completes |
| `caller-failover` | yes | the instance holding the caller (a different one than the target's) is killed; the task completes, is readable through a survivor, is redelivered after the reconnect and acknowledged |
| `redis-restart` | yes | after a Redis restart a new task completes within 30 s |

`IScenario.RequiresCompose` (default `false`) and `ScenarioContext.Chaos` / `Parameters`. When docker or the stack is missing the runner returns `ScenarioResult.Unsupported` and the command exits with **2** (printed as `SKIP`, never PASS). `IChaos` / `DockerComposeChaos` use `docker compose kill|start|restart`; configuration through `AERS_COMPOSE_FILES` (`;`-separated), `AERS_COMPOSE_ENV_FILE`, `AERS_COMPOSE_DIR`. The Dummy Agent passes `--agents`, `--tasks`, `--instances`. Killed instances are started again in the scenario cleanup.

### Chaos scripts

`scripts/chaos/kill-instance.sh <service> [--restart]`, `restart-redis.sh`, `pause-postgres.sh [seconds]` (a registration during the pause must not return 201; an agent committed before the pause still exists afterwards; a new registration works), `run-drill.sh [--no-build] [--run-id ID] [--keep]` (starts the demo-profile stack, runs `scenario multi`, the Redis and PostgreSQL scripts, writes `note/<run>/evidence/raw/*.log` including per-service compose logs, tears down with a `trap`, exits with the combined result).

### Drill table

| Drill | Killed / disturbed | Expected (A93) | Evidence |
|---|---|---|---|
| instance-failover | instance of the target | target reconnects via the LB; `completed` if it answers within the grace, else `TARGET_UNAVAILABLE` or `TASK_TIMEOUT`; new task completes | `scenarios-multi.log`, `compose-aers-*.log` |
| caller-failover | instance of the caller | result persisted; redelivered after the reconnect; acknowledged | same |
| redis-restart | Redis | mappings repaired within 30 s; PostgreSQL truth intact | same + `chaos-restart-redis.log` |
| pause-postgres | PostgreSQL (`docker pause`) | requests fail meanwhile, nothing committed is lost, recovery after unpause | `chaos-pause-postgres.log` |
| scale-smoke | none | 200/200 completed, distribution and crossing thresholds | `scenarios-multi.log` |

### In-process variants (IT_W12_50…60)

`InstanceFailoverIntegrationTests`: 50 (target's instance dies, target answers within the grace), 51 (never returns: `TARGET_UNAVAILABLE` or `TASK_TIMEOUT`), 52 (caller's instance dies: persisted, readable, redelivered, acknowledged), 53 (task after the kill completes), 60 (10 targets and 10 callers on both instances, 100 tasks, none lost or handled twice, at least 20 % cross). "Kill" is disposing a host with `GracefulShutdownCleanup=false`.

### Known limits

A `task.invoke` in flight during a kill may be lost; SignalR gives no delivery receipt; `task.invoke` is not redelivered after the target reconnects; a crashed instance leaves no disconnect mark (the deadline ends such a task); the demo profile limits each caller to 20 tasks per 5 s, which scale-smoke with the default 200 tasks and 10 callers exactly fits.

### Not built or run

No `dotnet` or Docker was available: nothing here was compiled or executed. Commands to run:

```bash
dotnet build SE122.slnx
dotnet test --filter "FullyQualifiedName~AgentClientLongOutageTests|FullyQualifiedName~ScenarioRunnerTests"
AERS_RUN_INTEGRATION_TESTS=1 dotnet test --filter "FullyQualifiedName~MultiInstance"
scripts/chaos/run-drill.sh
```

## T-11 — Design documents sync (Spec R6)

### What was built

The Vietnamese design documents in `docs/design/` were brought back in line with Weeks 7–12 (Protocol Specification, Decision Log, Design
Diagrams, Sequence Diagrams, plan, tech stack, description, component overview) and a sync report was written
(`docs/design/sync-report-week-12.md`: file, change, reason, remaining gaps, check results). New in the Spec: chapter 13 (multi-instance
rules of A89–A93), chapter 14 (reference-agent contracts follow the frozen cards), sections 2.4 (`X-Aers-Instance`, `/health.instance`), 6.7
(`Whoami`), 12.4 (`UPSTREAM_FAILED` convention) and the client rules of `task.ack`. New diagrams D17–D21.
`scripts/docs/check-design-docs.sh` repeats the consistency checks of `00-sync-report-t4-00.md` (balanced fences, `@startuml` = `@enduml`,
JSON blocks parse, no undelivered-set text).

### Differences found first (supplied repository vs. what T-11 assumes)

| Assumed | Found | What was done |
|---|---|---|
| Spec at R5 | Spec, Decision Log, Diagrams and Sequence Diagrams stop at R3 | R6 is the next revision after R3; the revision tables say so |
| `02`, `03`, `04` under `docs/design/` | Only six documents there | Full R6 copies of `02`, `03`, `04` were added from the project document set (R2 content plus R6 changes) |
| Remove `submitted → failed` (OD-3) | The code still produces it for a failed dispatch and for expiry before `working` | Only the Policy cause was removed; see the sync report |
| T-06/T-07/T-08 code present | `deploy/`, `src/AERS.AgentConsole/Demo`, `InstanceHeaderMiddleware`, the `IT_W11_*` tests and the architecture tests are **not in the supplied zip**, although `Program.cs` references the middleware and the docs describe the rest | Documentation follows the contract; the gap is reported, not hidden (it also makes `dotnet build` fail on the supplied snapshot) |

### Not built or run

PlantUML was not rendered (no PlantUML in the authoring environment); only the structural checks above ran (all passed). Statements about code
behavior come from reading the source and the Accepted decisions.

### How to verify

```bash
scripts/docs/check-design-docs.sh docs/design
plantuml -checkonly docs/design/*.md        # render check, not done here
```

## T-12 — Final regression, test matrix, evidence and Definition of Done

### What was built

* `scripts/evidence/run-all.sh` now has levels 5 (compose smoke, `scripts/deploy/smoke.sh`), 6 (failure drills, `scripts/chaos/run-drill.sh`) and
  7 (`aers demo recursive --json`) and writes `05-compose-smoke-result.md`, `06-failure-drill-result.md`, `07-recursive-demo-result.md`.
  A level whose prerequisite is missing (no container engine, no `deploy/docker-compose.yml`, no server, no registration key, no demo command)
  is **BLOCKED** with the exact command for the owner, never PASS. Levels 5 and 6 are PASS only when the script exits 0 (a `STEP` marker is
  printed from the exit code; the raw log keeps the script output). Level 7 is PASS only when the JSON verdict has at least 7 rows, all PASS,
  and the exit code is 0 (`DemoParser`; it accepts any JSON array of objects with `result`/`status` = `PASS` or `passed`, because the demo owns the
  document shape).
* `EvidenceReport --check-docs --repo <root>` fails when any `docs/*.md` mentions an `IT_W<n>_<nn>` id that no test method defines (the generated
  catalog is ignored); `run-all.sh` and `scripts/verify.sh` run it. `EvidenceReport --matrix --repo <root>` refreshes the generated catalog
  of `docs/week-10-test-matrix.md` (133 test ids found in the supplied sources; last result from the latest `note/` run, otherwise "not run").
* `docs/week-10-test-matrix.md`: requirement-to-test groups, scenarios, manual cases, drills, generated catalog, plus the hand-written test intent.
* `docs/week-10-manual-testing.md`: the 15 manual checks of the compose stack.
* `scripts/verify.sh`: build with `-warnaserror` and zero warnings, unit tests without the switch, integration tests only when Docker is available,
  architecture tests, design-document checks and the test-id check. Last line: `BUILD OK | UNIT n/n | IT n/n | ARCH ok | DOCS ok`; `IT` reads
  `skipped (no Docker)` when it did not run and is never reported as passed then.

### Differences found first

| Assumed | Found | What was done |
|---|---|---|
| `scripts/deploy/smoke.sh`, `deploy/docker-compose.yml` (T-08) | Absent from the supplied zip | Level 5/6 report BLOCKED when absent; nothing was invented |
| `aers demo recursive --json` (T-06) | `Program.cs` answers "added by task T-06" | Level 7 reports BLOCKED when `src/AERS.AgentConsole/Demo` is absent |
| `IT_W11_*` tests and architecture tests (T-07) | Not in `test/` | `--check-docs` reports `IT_W11_*` as missing on the supplied snapshot (correct behavior); `verify.sh` shows `ARCH FAIL` until the architecture tests exist |
| A `note/` evidence run | None | Every "last known result" reads "not run" |

### Not built or run

No `dotnet`, no Docker, no PlantUML: nothing in T-11/T-12 was compiled or executed (the C# of `tools/EvidenceReport` and its tests, the three bash
scripts). Commands for the owner:

```bash
dotnet build SE122.slnx
dotnet test tools/EvidenceReport.Tests
scripts/verify.sh
scripts/evidence/run-all.sh --levels 0,1,2,5,6        # then 3,4,7 with a running demo-profile server
dotnet run --project tools/EvidenceReport -c Release -- --matrix --repo .
```

## Definition of Done of the Week 10–12 batch

Legend: `[x]` verified by the author, `[~]` implemented, verified only by reading the code or documents, `[ ]` not verified. **No test, script or
build was executed by the author**, so no item that needs a run is ticked.

**Part 0**
- [ ] 1. `dotnet test` 0 failed, only switch-skips; with the switch 0 failed 0 skipped — evidence: `note/<run>/01-unit-test-result.md`, `02-integration-test-result.md` (no run exists)
- [~] 2. Evidence run produces dated reports; no "NOT RUN" for an executed case — implemented in `scripts/evidence/run-all.sh`, `tools/EvidenceReport`; not run

**Part I**
- [~] 3. Four reference agents register, discovery returns them with schemas, outputs validate, deterministic — `src/AERS.ReferenceAgents`, `test/AERS.UnitTests/JobHunt`, `ReferenceAgentContractTests.cs`; not run
- [~] 4. `AgentHost` acks results; no redelivery after the ack; identity survives restart — `AgentHost.cs`, `AgentHostTests.cs`, `IT_W12_31`; not run
- [ ] 5. `aers scenario all` → 18 PASS against the demo profile — evidence: `03-agent-simulation-result.md`
- [ ] 6. Console commands work end to end — `docs/week-10-manual-testing.md` checks 3, 4, 13

**Part II**
- [ ] 7. Recursive demo: 7 PASS rows — evidence: `07-recursive-demo-result.md`; the demo command is absent from the supplied snapshot
- [ ] 8. `IT_W11` matrix green — tests absent from the supplied snapshot
- [ ] 9. Architecture test proves no domain knowledge and no client references — test absent from the supplied snapshot

**Part III**
- [ ] 10. Compose stack starts from clean with one command; smoke passes — `deploy/` absent from the supplied snapshot; evidence: `05-compose-smoke-result.md`
- [~] 11. Cross-instance relay works; stale mapping after instance death gives `TARGET_UNAVAILABLE` — `IT_W12_10`, `IT_W12_20`, `InstanceLivenessWorker`, `RedisConnectionRegistry`; not run
- [ ] 12. Failure drills pass; scale smoke 200/200 with both instances loaded — evidence: `06-failure-drill-result.md`
- [~] 13. Two-worker exactly-once transition test green — `IT_W12_33`; not run

**Docs**
- [x] 14. Spec R6, decision log, diagrams, plan synchronized (T-11) — `docs/design/*`, `sync-report-week-12.md`; structural checks run and passed, PlantUML not rendered
- [~] 15. Test matrix, manual guide and evidence folder exist; unverified items listed honestly — matrix and guide exist; the evidence folder (`note/`) does not exist yet

## Known limits (final report ready)

* A `task.invoke` in flight when an instance dies can be lost (SignalR gives no delivery receipt); the Task then ends by timeout.
* `task.invoke` is not redelivered after the target reconnects; `task.result` is (at least once, until `task.ack`).
* A crashed instance leaves no disconnect mark, so a target that never returns ends by `TASK_TIMEOUT` instead of `TARGET_UNAVAILABLE`.
* One hub connection per agent (the last one wins).
* No API key rotation and no JWT; the rate limit applies to `task.create` only.
* No real load test: `scale-smoke` proves distribution and zero loss only; performance is measured in Week 14.
* The Loopback cycle uses the reserved fixture company `Loopback Industries` as a deliberate trigger.
* PlantUML diagrams were not rendered; the build, tests and scripts of this batch were not run by the author.

