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

## T-03 — Metrics, tracing and health

The API registers one application meter named `Aers` and exports Prometheus metrics at `GET /metrics` by default. Scrape the API instance port directly, not the Nginx load balancer:

```bash
curl http://localhost:<port>/metrics
```

Nginx returns 404 for `/metrics`; the API also returns 404 when metrics are disabled or when `X-Forwarded-For` is present. Configure `Aers:Observability:Metrics:Enabled` and `Aers:Observability:Metrics:Path`. ASP.NET Core and .NET runtime instruments are enabled; process instrumentation is not. The pinned OpenTelemetry packages are `1.20.0`; `OpenTelemetry.Exporter.Prometheus.AspNetCore` is pinned to the pre-release `1.20.0-beta.1`.

| Instrument | Kind | Unit | Labels |
|---|---|---|---|
| `aers.agents.registered` | Counter | `1` | — |
| `aers.agents.deregistered` | Counter | `1` | — |
| `aers.auth.failures` | Counter | `1` | `scheme`, `reason` |
| `aers.policy.rejections` | Counter | `1` | `code` |
| `aers.tasks.created` | Counter | `1` | — |
| `aers.tasks.terminal` | Counter | `1` | `status`, `error_code` |
| `aers.relay.failures` | Counter | `1` | `kind` |
| `aers.results.redelivered` | Counter | `1` | — |
| `aers.hub.messages` | Counter | `1` | `type`, `outcome` |
| `aers.throttle.rejections` | Counter | `1` | `kind` |
| `aers.task.lifetime` | Histogram | `s` | `status` |
| `aers.task.dispatch.duration` | Histogram | `s` | — |
| `aers.task.depth` | Histogram | `1` | — |
| `aers.hub.connections` | Observable gauge | `1` | — |
| `aers.instance.up` | Observable gauge | `1` | — |
| `aers.dependency.up` | Observable gauge | `1` | `dependency` |
| `aers.tasks.active` | Observable gauge | `1` | `status` |
| `aers.build.info` | Observable gauge | `1` | `version`, `commit` |

Duration histograms use explicit buckets from `0.005` through `60` seconds; task depth uses buckets `0` through `10`. Active task counts are refreshed with one grouped repository query every 10 seconds. Dependency gauge samples are refreshed every 5 seconds and expire after 5 seconds. Label values come from closed enumerations (including the fixed `ErrorCodes` set); identifiers, capability names, domains, request paths, payloads, and arbitrary free text are never metric labels. This bounds series growth under random credentials and paths.

The catalog is derived from the registered meter instruments and their observed label keys. Normal tests fail if `deploy/observability/metrics-catalog.txt` is stale; regenerate it with:

```bash
AERS_UPDATE_METRICS_CATALOG=1 mise exec -- dotnet test test/AERS.UnitTests/AERS.UnitTests.csproj --filter FullyQualifiedName~ObservabilityTests
```

Task spans use `ActivitySource("Aers")`: `task.create`, `task.dispatch`, `task.result`, and `task.lifetime`. The root task GUID in `N` format is the trace ID; parent contexts use the first 8 bytes of the parent task GUID. Lifetime is recorded only after the winning terminal compare-and-set, with the original creation time as span start. Span tags include only lifecycle status, error code, depth, and opaque caller/target agent IDs—never payloads. OTLP export is off unless `Aers:Observability:Tracing:OtlpEndpoint` is configured; `SamplingRatio` defaults to `1.0`.

`GET /health/live` checks only that the process answers. `/health` and `/health/ready` require PostgreSQL, Redis, and this instance's Redis liveness key; their existing `status` and `instance` fields are unchanged and `version` is added. The Dockerfile health check remains on `/health`.

> **Span-ID constraint:** `System.Diagnostics.ActivitySource` does not expose an API to assign an activity's own span ID. The implementation therefore uses the contract's deterministic task-derived parent contexts and root trace ID, while emitted `Activity.SpanId` values are generated by .NET. A fully deterministic emitted span ID requires a different tracing/export model.

## T-04 — Monitoring stack

Added `deploy/docker-compose.observability.yml` as an optional layer over the base and demo Compose files. It pins Prometheus `v3.5.0`, Grafana `12.1.0`, Jaeger all-in-one `1.72.0`, Redis exporter `v1.80.1`, PostgreSQL exporter `v0.17.1`, and cAdvisor `v0.52.1`. Grafana, Prometheus and Jaeger UI bind only to `127.0.0.1`; exporter and OTLP ports are internal. Grafana requires `GRAFANA_ADMIN_PASSWORD` and disables anonymous access. Redis and its exporter both require `REDIS_PASSWORD`.

Prometheus scrapes AERS every five seconds and other targets every 15 seconds. AERS targets are file-discovered from `deploy/observability/targets/aers.json` (default: `aers-1` and `aers-2`) so absent scale-out instances do not create alert noise. The stack provisions Prometheus, three stable-UID Grafana dashboards, and all ten A103 alert rules. `external-metrics.txt` documents the third-party and ASP.NET Core/.NET runtime series used by dashboards.

`scripts/observability/check-dashboards.py` checks every dashboard and alert expression against the generated AERS catalog and external metric allowlist; `test_check_dashboards.py` covers valid expressions, unknown names, and malformed JSON. `scripts/observability/validate.sh` runs this validator plus `promtool check rules` and `promtool check config` in the immutable Prometheus image `prom/prometheus@sha256:63805ebb8d2b3920190daf1cb14a60871b16fd38bed42b857a3182bc621f4996`. The evidence-level-9 smoke script starts the three Compose files, runs `aers demo recursive --act 3`, and verifies targets, task metrics, Grafana dashboards, a Jaeger trace with at least three spans, and the load-balancer `/metrics` 404.

The Vietnamese operations guide is [docs/final/10-Monitoring-Guide.md](final/10-Monitoring-Guide.md). The existing Nginx configuration returns 404 for `/metrics`; smoke verifies that behavior.

Verify with:

```bash
python3 -m unittest scripts/observability/test_check_dashboards.py
scripts/observability/validate.sh
scripts/observability/smoke.sh
```

Use `scripts/observability/smoke.sh --no-build` when `aers/api:local` is already available and the Docker build's external package restore is blocked.

## T-05 — Security hardening

### Existing controls retained (Week 8)

| Control | Implementation |
|---|---|
| API-key hashing at rest | `Infrastructure/Security/ApiKeyService.cs` |
| Constant-time registration-key comparison | `Infrastructure/Security/RegistrationKeyValidator.cs` |
| Agent identity derived from the credential | `API/Authentication/ApiKeyAuthenticationHandler.cs` |
| Domain access policy | `Application/Policies/DomainAccessPolicy.cs` |
| Task ownership/participant checks | `Application/Features/TaskService.cs` |
| Per-agent task rate limiting | `Infrastructure/Runtime/RedisRateLimiter.cs` |
| Credential revocation and active-credential lookup | `Application/Features/AgentRegistryService.cs`, `Infrastructure/Persistences/Repositories/AgentCredentialRepository.cs` |
| HTTP request-body ceiling | `API/Program.cs`, `Application/Options/RegistrationLimitsOptions.cs` |
| Authentication warning limiter | `API/Authentication/AuthFailureLogLimiter.cs` |

### Implemented controls

Authentication failures are counted in Redis per forwarded client IP and fixed window before another credential evaluation. Successful authentication does not reset the count; Redis outages fail open and are reported through the existing dependency limiter. The base handler serves both REST and hub authentication, returning `429 RATE_LIMITED` with `Retry-After`, the auth throttle metrics and the rate-limited `auth.throttled` event. `Aers:Security:AuthThrottle` is validated on startup.

`ForwardedHeaders` is the first application middleware, accepts one hop, and trusts only the configured CIDR networks. Kestrel omits its server header; every response adds `nosniff` and `no-store`. Model-binding exception text is replaced with a generic client error, and the existing exception classifier returns fixed safe messages. Outside Development, registration keys must be at least 32 characters and not one of the known placeholders. Connection strings are not added to application log events.

`HubMessageThrottle` is a bounded, singleton token bucket keyed by SignalR connection ID. Every `Send` envelope passes through it before dispatch. It emits `RATE_LIMITED` acknowledgements, metrics and a first-rejection `hub.throttled` event, aborts a continuously saturated connection after five seconds, and removes state in `OnDisconnectedAsync`.

The base Compose requires a Redis password and the exporter uses the same value. AERS instances, migrator, Redis, Nginx and supported monitoring services drop Linux capabilities, disallow privilege escalation, and use read-only filesystems with writable temporary paths on tmpfs where needed. PostgreSQL retains its image defaults: a proof run with `cap_drop: [ALL]` and a read-only root filesystem failed in its entrypoint while chmod/chowning data and switching to the `postgres` user. cAdvisor remains privileged because it reads host-level container and kernel state. Nginx limits registration to 5 requests/second plus a burst of 10, other API routes to 50/second plus a burst of 100, and hub connections to 100 per client IP. It also caps request bodies at 1 MiB, hides server/version and `X-Powered-By` headers, and retains `proxy_next_upstream off` for hubs.

### Schema-risk evidence → mitigation

| Risk | Evidence and mitigation |
|---|---|
| Remote `$ref` / `$dynamicRef` could trigger remote or file resolution. | The previous registration path checked only the Draft 2020-12 metaschema and did not impose a reference policy. `SecurityHardeningTests.SchemaRegistrationRejectsRemoteRefsAndReportsTheirJsonPointer`, the file-reference case, and the integration registration test cover HTTP/file references. Registration now rejects any non-`#` reference at its JSON Pointer. |
| Catastrophic `pattern` can occupy a request thread. | The previous input validator called `Evaluate` synchronously with no time budget. `SecurityHardeningTests.CatastrophicRegexHasABoundedValidationTime` uses `^(a|aa)+$` and a failing 70-character input; it now returns `schema validation timed out` through `WaitAsync` with the configured 2000 ms budget. Patterns and `patternProperties` keys longer than 256 characters are rejected at registration. |
| A 10,000-level schema can consume parser/evaluator stack or CPU. | The proof constructs a `JsonDocument` with 10,000 object levels; registration rejects it before metaschema evaluation. Schema nesting is capped at 32. |
| A 10,000-level task input/output can consume validation resources. | The proof validates the same deep instance directly and observes rejection before schema evaluation. Input/output nesting is capped at 64; the output path retains its existing best-effort reporting behavior. |
| Large `enum` and `required` arrays might be expensive even under the configured schema size ceiling. | A valid schema with 6,000 enum values and 1,000 required properties is serialized below the existing 65,536-byte cap and evaluates successfully. No separate array-count cap was justified; schema evaluation remains subject to `SchemaValidationTimeoutMs` (default 2000, maximum 2000). |

### Verification

`mise exec -- dotnet build src/AERS/API/API.csproj --nologo -warnaserror` passed with 0 warnings. The focused hardening unit tests passed 15/15; Docker-backed integration tests passed 4/4 (auth throttling with forwarded client IPs, hub flood acknowledgement, remote-reference rejection, and safe malformed/model-binding errors). The merged base/demo/observability Compose configuration validated. The isolated deployment smoke passed, including authenticated Redis health, response headers, an oversized-request 413, round-robin distribution and instance failover. The monitoring smoke passed with all Prometheus targets, dashboards, task metrics, Jaeger trace export and both `/metrics` access checks.

The manual evidence script now authenticates `redis-cli` using `REDIS_PASSWORD`; smoke/drill scripts generate short-lived Redis credentials when no `deploy/.env` exists. Never print or log the Redis password.
