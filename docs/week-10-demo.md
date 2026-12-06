# Week 10 demo guide

## Recursive demo

Server profile (until `deploy/docker-compose.demo.yml` from T-08 exists, set these environment variables):

```text
Aers__Tasks__DefaultTaskTimeoutSeconds=8   Aers__Tasks__TimeoutScanIntervalSeconds=1   Aers__Tasks__TargetDisconnectGraceSeconds=4
Aers__Policy__MaxRecursionDepth=3          Aers__Policy__RateLimit__WindowSeconds=5     Aers__Policy__RateLimit__MaxTasksPerWindow=20
```

Commands:

```bash
dotnet run --project src/AERS.AgentConsole -- demo recursive --base-url http://localhost:8080 --registration-key <key>
dotnet run --project src/AERS.AgentConsole -- demo recursive --act 4          # one act (1..5, 5 = 5a+5b+5c)
dotnet run --project src/AERS.AgentConsole -- demo recursive --json > evidence.json
```

Options: `--act 1..5|all`, `--domain` (Acts 1–4, default `jobhunt`), `--max-wait` seconds, `--json`, `--no-color`. Exit 0 = seven PASS rows (1, 2, 3, 4, 5a, 5b, 5c).

Sample output — *illustrative, not captured from a real run (no .NET SDK or Docker was available when this was written)*:

```text
== Act 4: Cycle
   expected: Loopback fixture closes a cycle: the child recommend_jobs is rejected CYCLE_DETECTED; the root ends failed/UPSTREAM_FAILED.
   +00000ms [caller] submitted a1b2c3d4 recommend_jobs
   +00012ms [recommendation] invoked a1b2c3d4 recommend_jobs depth=0
   +00071ms [company-research] child recommend_jobs rejected CYCLE_DETECTED (no task)
   task tree (built from the client-side trace):
   a1b2c3d4 recommend_jobs  failed  d0  UPSTREAM_FAILED
   |- 9c8b7a6d analyze_cv   completed  d1
   `- e5f6a7b8 search_jobs  failed  d1  UPSTREAM_FAILED
      `- 0d1e2f3a research_company  failed  d2  UPSTREAM_FAILED
         `- x recommend_jobs rejected CYCLE_DETECTED (no task)
   Act 4: PASS
```

Narration (what to say):

1. Act 1: "The caller asks Company Research directly. AERS creates one task and relays it."
2. Act 2: "Job Search decides on its own to call Company Research. AERS only sees a second task with a parent."
3. Act 3: "Recommendation fans out to two agents in parallel; look at the start times in the timeline."
4. Act 4: "A company in the data makes the chain call Recommendation again. AERS rejects the call because Recommendation is already in the chain; no task is created."
5. Act 5a: "Past the depth limit the call is rejected, and the rejection reaches the caller unchanged."
6. Act 5b: "A silent agent never answers; deadlines make the whole chain end, the child never after its parent."
7. Act 5c: "An agent drops its connection; after the grace period the task fails with TARGET_UNAVAILABLE and the caller is told."
8. Close: "The trace is collected on the client side. AERS only relays; it decided nothing."

## Scenarios

The scenario runner (`aers scenario <name|list|all|multi>`) exercises 18 single-instance scenarios (`all`, contract A81) plus 5 Week 12 multi-instance scenarios (`multi`).

```bash
dotnet run --project src/AERS.AgentConsole -- scenario list
dotnet run --project src/AERS.AgentConsole -- scenario all --base-url http://localhost:8080 --registration-key <key>
dotnet run --project src/AERS.AgentConsole -- scenario orphan-root --base-url http://localhost:8080 --registration-key <key>
dotnet run --project src/AERS.AgentConsole -- scenario multi --base-url http://localhost:8080 --registration-key <key>
```

Verdicts and exit codes:
- `PASS` (exit `0`): every expectation of the scenario was verified with direct evidence.
- `FAIL` (exit `1`): at least one expectation failed or the server returned an unexpected error.
- `SKIP` (exit `2`): the scenario requires the Docker Compose stack (`RequiresCompose=true`), which is unavailable.
- `UNVERIFIED` (exit `2`): the scenario ran but could not prove a required post-condition. Specifically, `orphan-root` queries `audit_events` via `DockerComposeAuditProbe` (`docker compose exec -T postgres psql`) when the Compose PostgreSQL container is running; if no audit probe is available, `orphan-root` prints `UNVERIFIED orphan-root:` and exits `2` rather than reporting a false `PASS`.
