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
