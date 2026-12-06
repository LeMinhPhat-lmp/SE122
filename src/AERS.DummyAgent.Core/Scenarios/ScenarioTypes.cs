using System.Text.Json;
using AERS.AgentClient;

namespace AERS.DummyAgent.Core.Scenarios;

/// <summary>One numbered line of what a scenario did.</summary>
public sealed record ScenarioStep(int Number, string Text, DateTimeOffset At);

/// <summary>
/// Outcome of one scenario. <paramref name="Unsupported"/> means the scenario could not run in this environment (for example it
/// needs the docker compose stack); <paramref name="Unverified"/> means the scenario ran but could not prove a required
/// assertion (for example <c>orphan-root</c> without an audit probe). Neither is a PASS and the CLI reports them with exit code 2.
/// </summary>
public sealed record ScenarioResult(
  string Name,
  bool Passed,
  string Message,
  IReadOnlyList<ScenarioStep> Steps,
  bool Unsupported = false,
  bool Unverified = false);

/// <summary>Thrown when an expectation of a scenario is not met. The message names the failed expectation.</summary>
public sealed class ScenarioFailedException(string message) : Exception(message);

/// <summary>Thrown when a scenario cannot verify a required post-condition (for example missing audit probe); never reported as PASS.</summary>
public sealed class ScenarioUnverifiedException(string message) : Exception(message);

/// <summary>A runnable end-to-end check against a live AERS server (contract A81).</summary>
public interface IScenario
{
  string Name { get; }

  string Description { get; }

  /// <summary>Server settings the scenario needs; printed before the run. Scenarios measure instead of trusting them.</summary>
  IReadOnlyList<string> RequiredServerSettings { get; }

  /// <summary>
  /// True when the scenario needs the docker compose stack (it kills containers through <see cref="Chaos.IChaos"/>). When docker is
  /// not available the runner answers "unsupported" (exit code 2) instead of running it.
  /// </summary>
  bool RequiresCompose => false;

  /// <summary>Runs the scenario and returns the PASS summary. Throws <see cref="ScenarioFailedException"/> on a failed expectation.</summary>
  Task<string> RunAsync(ScenarioRun run, CancellationToken cancellationToken);
}

/// <summary>Everything a scenario needs from its environment.</summary>
public sealed class ScenarioContext
{
  public required Uri BaseUrl { get; init; }

  public required string RegistrationKey { get; init; }

  /// <summary>Shared HTTP client with <c>BaseAddress</c> set to <see cref="BaseUrl"/>. Never disposed by the runner.</summary>
  public required HttpClient Http { get; init; }

  public Action<string> Log { get; init; } = _ => { };

  public TimeProvider Clock { get; init; } = TimeProvider.System;

  /// <summary>Optional load balancer URL (used by the scale scenarios of Week 12).</summary>
  public Uri? LoadBalancerUrl { get; init; }

  /// <summary>Optional hub transport factory; integration tests use an in-process transport.</summary>
  public Func<AersAgentConnectionOptions, IHubTransport>? TransportFactory { get; init; }

  /// <summary>
  /// Optional probe that returns the <c>details</c> of the <c>task.created</c> audit event of a task. A CLI cannot read the
  /// audit log, so scenarios that need it skip that check (and say so) when the probe is missing.
  /// </summary>
  public Func<Guid, CancellationToken, Task<JsonElement?>>? AuditProbe { get; init; }

  /// <summary>Container control for the multi-instance scenarios (Week 12). Null when docker is not available.</summary>
  public Chaos.IChaos? Chaos { get; init; }

  /// <summary>Numeric scenario parameters by name (for example <c>agents</c>, <c>tasks</c>, <c>instances</c> of scale-smoke).</summary>
  public IReadOnlyDictionary<string, string> Parameters { get; init; } = new Dictionary<string, string>();

  public int GetInt(string name, int fallback) =>
    Parameters.TryGetValue(name, out var text) && int.TryParse(text, out var value) && value > 0 ? value : fallback;

  /// <summary>Upper bound of one scenario (contract: at most 90 s).</summary>
  public TimeSpan ScenarioTimeLimit { get; init; } = TimeSpan.FromSeconds(90);

  /// <summary>How long scenarios wait for a server-side timeout before concluding the server profile is wrong.</summary>
  public TimeSpan TimeoutProbe { get; init; } = TimeSpan.FromSeconds(60);

  /// <summary>
  /// Quiet observation window after the second reconnect in <c>caller-offline</c> to prove an acknowledged result is not
  /// redelivered (<c>GET /tasks/{id}</c> does not expose <c>acknowledged_at</c>).
  /// </summary>
  public TimeSpan RedeliveryQuietPeriod { get; init; } = AsyncScenarios.RedeliveryQuietPeriod;
}

/// <summary>Plain delegate-based scenario, so that a scenario is one method and a few lines of metadata.</summary>
public sealed class DelegateScenario(
  string name,
  string description,
  IReadOnlyList<string> requiredServerSettings,
  Func<ScenarioRun, CancellationToken, Task<string>> body,
  bool requiresCompose = false) : IScenario
{
  public bool RequiresCompose { get; } = requiresCompose;

  public string Name { get; } = name;
  public string Description { get; } = description;
  public IReadOnlyList<string> RequiredServerSettings { get; } = requiredServerSettings;

  public Task<string> RunAsync(ScenarioRun run, CancellationToken cancellationToken) => body(run, cancellationToken);
}
