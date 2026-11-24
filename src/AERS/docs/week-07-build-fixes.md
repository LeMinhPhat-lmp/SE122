# Week 7 build fixes

Fixes applied after merging weeks 7, 8 and 9. Each item maps to an error from the failed `dotnet build`.

## Application

- `AersPolicyOptions` declared `MaxRecursionDepth`, `RateLimit` and the nested `RateLimitOptions` twice (CS0102 x3). The duplicates were removed and the documented `MaxRecursionDepth` was kept.

## AERS.HubProbe

- `autoAck` was declared after the `connection.On("Receive", ...)` lambda that captures it (CS0165). The declaration now sits next to `behavior`, before the lambda.

## AERS.DummyAgent

- `Program.cs` still targeted the week 5/6 `DummyAgent` API (`StartAsync`, `Client`, `Connection`, `CreateTaskCall`, `TaskStatusValue`, `ScenarioRunner.RunAsync`, `InspectAsync`), which no longer exists in `AERS.DummyAgent.Core`. It was rewritten against the current API:
  - `serve`: registers through `AersClient`, opens an `AersAgentConnection`, attaches one `DummyAgent` per behavior, sends heartbeats until Ctrl+C, then deregisters. `--next-agent-id` enables the `chain` behavior.
  - `call`: registers a temporary consumer, discovers a target by capability, submits through `SubmitAsync`, waits on the `TaskHandle`, then deregisters.
  - `inspect`: reads a task with `GET /tasks/{id}` using the API key from the environment variable named by `--api-key-env` (default `AERS_API_KEY`).
  - `scenario <name>`: runs `ScenarioRunner.RunDry`. The live `scenario` variant was removed because `ScenarioRunner` has no `RunAsync`.
- `CommandLine.Parse` stored the scenario name as an option and left `Positional` empty, which contradicted `RunScenario` and `DummyAgentTests`. The shortcut branch was removed.

## Tests

- `DummyAgentCoreTests.cs` and `AersAgentConnectionTests.cs` targeted the removed week 6 API (`DummyCatalog.Get`, `DummyBehaviorContext`, `AersAgentConnectionOptions.Transport`, `IHubTransport.InvokeSendAsync`). They were deleted; the current API is covered by `DummyAgentAsyncTests` and `AgentClientAsyncTests`.
- The duplicate `AERS.DummyAgent.Core` project reference in `AERS.UnitTests.csproj` was removed.

## Infrastructure

- Removed the duplicate `using Application.Interfaces.Policies;` in `DependencyInjection.cs` (CS0105).

## API configuration

- `appsettings.json` declared `Aers:Policy:MaxRecursionDepth` and `Aers:Policy:RateLimit` twice. The .NET JSON configuration provider rejects duplicate keys, so the API would fail at startup. The duplicate block was removed.
