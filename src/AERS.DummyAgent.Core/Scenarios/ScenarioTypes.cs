using System.Text.Json;
using AERS.AgentClient;

namespace AERS.DummyAgent.Core.Scenarios;

/// <summary>One numbered line of what a scenario did.</summary>
public sealed record ScenarioStep(int Number, string Text, DateTimeOffset At);

public sealed record ScenarioResult(string Name, bool Passed, string Message, IReadOnlyList<ScenarioStep> Steps);

/// <summary>Thrown when an expectation of a scenario is not met. The message names the failed expectation.</summary>
public sealed class ScenarioFailedException(string message) : Exception(message);

/// <summary>A runnable end-to-end check against a live AERS server (contract A81).</summary>
public interface IScenario
{
  string Name { get; }

  string Description { get; }

  /// <summary>Server settings the scenario needs; printed before the run. Scenarios measure instead of trusting them.</summary>
  IReadOnlyList<string> RequiredServerSettings { get; }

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

  /// <summary>Upper bound of one scenario (contract: at most 90 s).</summary>
  public TimeSpan ScenarioTimeLimit { get; init; } = TimeSpan.FromSeconds(90);

  /// <summary>How long scenarios wait for a server-side timeout before concluding the server profile is wrong.</summary>
  public TimeSpan TimeoutProbe { get; init; } = TimeSpan.FromSeconds(60);
}

/// <summary>Plain delegate-based scenario, so that a scenario is one method and a few lines of metadata.</summary>
public sealed class DelegateScenario(
  string name,
  string description,
  IReadOnlyList<string> requiredServerSettings,
  Func<ScenarioRun, CancellationToken, Task<string>> body) : IScenario
{
  public string Name { get; } = name;
  public string Description { get; } = description;
  public IReadOnlyList<string> RequiredServerSettings { get; } = requiredServerSettings;

  public Task<string> RunAsync(ScenarioRun run, CancellationToken cancellationToken) => body(run, cancellationToken);
}
