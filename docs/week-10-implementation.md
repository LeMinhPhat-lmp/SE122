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
