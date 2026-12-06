using AERS.AgentClient;

namespace AERS.AgentClient.Hosting;

/// <summary>Everything an <see cref="AgentHost"/> needs to register, connect and serve one agent.</summary>
public sealed record AgentHostOptions
{
  public required Uri BaseUrl { get; init; }

  public required string RegistrationKey { get; init; }

  public required AgentCardSubmission Card { get; init; }

  /// <summary>Credentials are reused when the store holds a valid one; a missing or rejected credential triggers a new registration.</summary>
  public ICredentialStore CredentialStore { get; init; } = new FileCredentialStore();

  /// <summary>Key of the credential in the store. Defaults to the card name.</summary>
  public string? AgentKey { get; init; }

  /// <summary>One invocation handler per capability name of the card.</summary>
  public IReadOnlyDictionary<string, Func<TaskInvocation, Task<InvocationResult>>> Handlers { get; init; } =
    new Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>>();

  public TimeSpan HeartbeatInterval { get; init; } = AgentHeartbeatRunner.DefaultInterval;

  /// <summary>When true, <see cref="AgentHost.StopAsync"/> deregisters the agent. Long-running agents keep the default (false).</summary>
  public bool DeregisterOnStop { get; init; }

  /// <summary>How long <see cref="AgentHost.StopAsync"/> waits for running handlers before it disconnects.</summary>
  public int DrainSeconds { get; init; } = 10;

  /// <summary>Optional HTTP client (tests pass one bound to an in-process server). The host disposes only a client it created.</summary>
  public HttpClient? HttpClient { get; init; }

  /// <summary>Optional transport factory (tests pass an in-process transport). Defaults to <see cref="SignalRHubTransport"/>.</summary>
  public Func<AersAgentConnectionOptions, IHubTransport>? TransportFactory { get; init; }

  /// <summary>Optional time source for heartbeats, connection timeouts and drain waits.</summary>
  public TimeProvider? TimeProvider { get; init; }

  /// <summary>Optional client-side observer invoked after each handled invocation (used by verbose console logging).</summary>
  public Action<TaskInvocation, InvocationResult>? InvocationObserver { get; init; }

  /// <summary>Optional lifecycle callback (registered/resumed, connected, heartbeat ok, invocation completed/failed).</summary>
  public Action<AgentHostEvent>? LifecycleObserver { get; init; }
}

public enum AgentHostEventKind
{
  Registered,
  Resumed,
  Connected,
  HeartbeatOk,
  InvocationCompleted,
  InvocationFailed
}

/// <summary>Structured lifecycle event emitted by <see cref="AgentHost"/>; never carries credentials or keys.</summary>
public sealed record AgentHostEvent(
  AgentHostEventKind Kind,
  string AgentName,
  Guid AgentId,
  Guid? TaskId = null,
  string? Capability = null,
  TimeSpan? Elapsed = null,
  string? ErrorCode = null);
