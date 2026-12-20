# Week 13 implementation

## T-01 — Baseline and evidence housekeeping

Centralized the product version, nullable context, warning policy, and source-revision metadata in `Directory.Build.props`. The API Docker build receives `GIT_COMMIT` through Compose and passes it to MSBuild as `SourceRevisionId`; the AgentConsole exposes the assembly informational version through `aers --version`.

Archived the Week 4–7 implementation notes under `docs/archive/` without editing their contents. Current documentation links point to the archived paths, and historical documents remain outside current test-id checks.

The evidence runner captures Compose API logs from the beginning of Level 4 when its base URL targets the running Compose load balancer. T12 checks the existing authentication warning, and T13 exercises an output-schema violation against a live probe agent; the report resolves those two cases from the captured log and flags captured logs with missing expected events. The final evidence scan uses `SecretScanner` on the captured raw logs.

The package audit parses the .NET vulnerability report, treats failed restores as blocked (exit code 3), fails for High/Critical advisories, and reports Moderate/Low advisories as warnings. `scripts/verify.sh` includes the audit outcome in its summary.

### Verification

Run the baseline and regression commands with the repository's mise-managed .NET SDK:

```bash
mise exec -- dotnet build SE122.slnx
mise exec -- dotnet test SE122.slnx
mise exec -- bash scripts/verify.sh
```

`scripts/evidence/run-all.sh --levels 4` additionally needs the running Compose stack and registration key; run it against the Compose load balancer to record T12/T13 evidence.

The post-change build completed with 0 warnings. The unit run passed 325/325 tests; 187 Docker-backed cases were skipped because the integration switch was off. `scripts/verify.sh --no-integration` passed its build, unit, architecture, docs, and audit checks; integration was intentionally omitted.

The full `scripts/verify.sh` run executed the Docker tests and reported 511/512 passing. `AERS.UnitTests.MultiInstance.BackplaneIntegrationTests.IT_W12_10_CallerOnOneInstanceCallsTargetOnTheOther_BothDirections` failed on an `Assert.True`; rerunning it alone failed again. T12/T13 were not exercised against a live Compose stack.

## T-02 — Structured logging and correlation

The API writes one Serilog event per line. `Aers:Observability:Logging:Format` accepts `json` or `text` (default: JSON outside Development and text in Development); `Serilog:MinimumLevel` and `Serilog:MinimumLevel:Override` configure levels. Events carry `InstanceId` and assembly `Version`. JSON uses `RenderedCompactJsonFormatter`; its message is rendered as `@m` and the stable event name and ID are in `EventId.Name` and `EventId.Id`:

```json
{"@t":"2026-10-01T08:00:00.0000000Z","@m":"Task status changed from submitted to working.","EventId":{"Id":1302,"Name":"task.status_changed"},"InstanceId":"api-1","Version":"13.0.0"}
```

Text format remains available for local development:

```text
2026-10-01 08:00:00.000 +00:00 [INF] Task status changed from submitted to working. {"EventId":{"Id":1302,"Name":"task.status_changed"},"InstanceId":"api-1","Version":"13.0.0"}
```

| Event | Level | EventId |
|---|---:|---:|
| `agent.registered` | Information | 1000 |
| `agent.deregistered` | Information | 1001 |
| `auth.failed` | Warning | 1100 |
| `auth.throttled` | Warning | 1101 |
| `policy.rejected` | Information | 1200 |
| `task.created` | Information | 1300 |
| `task.dispatched` | Debug | 1301 |
| `task.status_changed` | Information | 1302 |
| `task.timeout` | Warning | 1303 |
| `task.redelivered` | Information | 1304 |
| `task.result_rejected` | Warning | 1305 |
| `relay.failed` | Warning | 1400 |
| `hub.connected` | Information | 1500 |
| `hub.disconnected` | Information | 1501 |
| `hub.throttled` | Warning | 1502 |
| `instance.started` | Information | 1600 |
| `instance.stopping` | Information | 1601 |
| `dependency.unavailable` | Warning | 1700 |
| `worker.iteration_failed` | Error | 1800 |
| `unhandled.exception` | Error | 1900 |

Task logs carry the known task lineage (`TaskId`, `RootTaskId`, `ParentTaskId`, `CallerAgentId`, `TargetAgentId`, `Depth`); hub messages also carry `CorrelationId`, `ConnectionId`, and `MessageType`. The HTTP middleware validates and echoes `X-Correlation-Id`; hub envelopes validate `correlationId`. Invalid or credential-equal values are replaced, not logged or echoed raw. Payloads, agent names, keys, credentials, and exception messages are not included. Expected policy rejection is Information; authentication failures are Warning and remain limited by `AuthFailureLogLimiter`; dependency-unavailable warnings are limited to one per dependency per 10 seconds.

Filter a captured JSON log by a root task ID and project its timeline:

```bash
jq --arg root "$ROOT_TASK_ID" \
  'select(.RootTaskId == $root) | {time: .["@t"], event: .EventId.Name, task: .TaskId, parent: .ParentTaskId, instance: .InstanceId, message: .["@m"]}' \
  api.log
```
