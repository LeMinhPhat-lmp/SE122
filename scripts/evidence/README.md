# Evidence scripts

Generated, not typed: one command produces a dated, commit-stamped evidence folder and the five normalized reports.

```bash
export AERS_REGISTRATION_KEY=<key of the running server>      # needed for levels 3 and 4
scripts/evidence/run-all.sh [--base-url http://localhost:5161] [--levels 0,1,2,3,4,5,6,7] [--out note]
```

| Level | Command | Needs |
|---|---|---|
| 0 | `dotnet build SE122.slnx` | .NET SDK |
| 1 | `dotnet test` without the integration switch | .NET SDK |
| 2 | `AERS_RUN_INTEGRATION_TESTS=1 dotnet test` | Docker (Testcontainers) |
| 3 | `level3-agent-simulation.sh` (scenario runner, S9) | running server |
| 4 | `manual-cases.sh` (T1-T13 through HubProbe) | running server; Docker for SQL/Redis evidence |
| 5 | `scripts/deploy/smoke.sh` (compose smoke) | Docker, `deploy/docker-compose.yml` |
| 6 | `scripts/chaos/run-drill.sh` (failure drills) | Docker, `deploy/docker-compose.yml` |
| 7 | `aers demo recursive --json` | running server with the demo profile, `AERS_REGISTRATION_KEY` |

Start the server for level 4 with `Aers__Tasks__DefaultTaskTimeoutSeconds=15 Aers__Tasks__TimeoutScanIntervalSeconds=2
Aers__Tasks__TargetDisconnectGraceSeconds=8`. Optional: `AERS_PG_CONTAINER`, `AERS_REDIS_CONTAINER` (auto-detected by name),
`AERS_API_LOG` (path of the API log, enables the log checks of T12/T13).

Output: `note/<run-id>/run-info.json`, `evidence/raw/*.log`, `00-build-test-result.md` ... `07-recursive-demo-result.md`. Levels 5-7 are BLOCKED with the exact command when a prerequisite is missing; level 7 is PASS only when the JSON verdict has at least 7 rows and all of them pass. The run also fails when `docs/*.md` mention a test id that no test defines (`EvidenceReport --check-docs`).
A level that cannot run is BLOCKED with its reason; nothing is PASS without a matching log line. Credentials are redacted
(`aers_<redacted>`) and the run fails if one is found in the folder.
