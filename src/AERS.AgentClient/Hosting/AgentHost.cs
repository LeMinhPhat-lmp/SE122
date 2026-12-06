using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AERS.AgentClient.Hosting;

/// <summary>
/// One reusable agent lifecycle: register or resume, open the hub, register the invocation handlers, send heartbeats and stop
/// gracefully. The heartbeat loop ends the host with a <see cref="StopReason"/> when the credential is revoked (401) or the agent
/// is deregistered (404); transient failures are retried.
/// </summary>
public sealed class AgentHost : IAsyncDisposable
{
  private static readonly TimeSpan DrainPollInterval = TimeSpan.FromMilliseconds(50);
  internal static readonly TimeSpan[] TransientHeartbeatBackoff =
  [
    TimeSpan.FromSeconds(1),
    TimeSpan.FromSeconds(2),
    TimeSpan.FromSeconds(5)
  ];

  private readonly AgentHostOptions options;
  private readonly ILogger logger;
  private readonly ILoggerFactory? loggerFactory;
  private readonly TimeProvider timeProvider;
  private readonly Dictionary<string, InputSchemaValidator> validators = new(StringComparer.Ordinal);
  private readonly TaskCompletionSource running = new(TaskCreationOptions.RunContinuationsAsynchronously);
  private readonly CancellationTokenSource heartbeatCancellation = new();
  private HttpClient? ownedHttp;
  private AersClient? client;
  private AersAgentConnection? connection;
  private Task? heartbeatLoop;
  private Guid agentId;
  private string? stopReason;
  private int activeHandlers;
  private int stopping;
  private int started;

  public AgentHost(AgentHostOptions options, ILoggerFactory? loggerFactory = null)
  {
    this.options = options ?? throw new ArgumentNullException(nameof(options));
    this.loggerFactory = loggerFactory;
    timeProvider = options.TimeProvider ?? TimeProvider.System;
    logger = loggerFactory?.CreateLogger<AgentHost>() ?? NullLogger<AgentHost>.Instance;

    foreach (var capability in options.Card.Capabilities)
      validators[capability.Name] = new InputSchemaValidator(capability.InputSchema);

    foreach (var capability in options.Handlers.Keys)
      if (!validators.ContainsKey(capability))
        throw new ArgumentException($"Handler registered for unknown capability '{capability}'.", nameof(options));
  }

  public Guid AgentId => started == 0 ? throw new InvalidOperationException("The host has not been started.") : agentId;

  public AersAgentConnection Connection => connection ?? throw new InvalidOperationException("The host has not been started.");

  public AersClient Client => client ?? throw new InvalidOperationException("The host has not been started.");

  /// <summary>Completes when the host has stopped (by <see cref="StopAsync"/> or by the heartbeat loop). See <see cref="StopReason"/>.</summary>
  public Task Running => running.Task;

  public string? StopReason => Volatile.Read(ref stopReason);

  public async Task StartAsync(CancellationToken cancellationToken = default)
  {
    if (Interlocked.Exchange(ref started, 1) != 0)
      throw new InvalidOperationException("The host has already been started.");

    var http = options.HttpClient ?? (ownedHttp = new HttpClient { BaseAddress = options.BaseUrl });
    client = new AersClient(http, new AersClientOptions { BaseUrl = options.BaseUrl });
    var storeKey = options.AgentKey ?? options.Card.Name;
    var existingCredential = await options.CredentialStore.LoadAsync(storeKey, cancellationToken);
    var registration = await client.RegisterOrResumeAsync(
      options.Card, options.RegistrationKey, options.CredentialStore, options.AgentKey, cancellationToken);
    agentId = registration.AgentId;
    var resumed = existingCredential is not null && existingCredential.AgentId == registration.AgentId;
    EmitLifecycle(new AgentHostEvent(
      resumed ? AgentHostEventKind.Resumed : AgentHostEventKind.Registered,
      options.Card.Name,
      agentId));
    logger.LogInformation(
      "[{AgentName}] {Action} id={AgentId}",
      options.Card.Name,
      resumed ? "resumed" : "registered",
      agentId);

    var connectionOptions = new AersAgentConnectionOptions
    {
      HubUrl = new Uri(options.BaseUrl, "hubs/agent"),
      ApiKey = registration.ApiKey
    };
    connection = new AersAgentConnection(
      http,
      connectionOptions,
      options.TransportFactory?.Invoke(connectionOptions),
      timeProvider: options.TimeProvider,
      logger: loggerFactory?.CreateLogger<AersAgentConnection>());

    // Handlers are registered before the hub starts, so no invocation can arrive without one.
    foreach (var (capability, handler) in options.Handlers)
      connection.RegisterInvocationHandler(capability, invocation => RunHandlerAsync(capability, handler, invocation));

    await connection.StartAsync(cancellationToken);
    EmitLifecycle(new AgentHostEvent(AgentHostEventKind.Connected, options.Card.Name, agentId));
    logger.LogInformation("[{AgentName}] connected", options.Card.Name);
    heartbeatLoop = Task.Run(() => HeartbeatAsync(heartbeatCancellation.Token), CancellationToken.None);
  }

  public async Task StopAsync(CancellationToken cancellationToken = default)
  {
    if (Interlocked.Exchange(ref stopping, 1) != 0)
    {
      await running.Task;
      return;
    }

    Interlocked.CompareExchange(ref stopReason, "stopped", null);
    await heartbeatCancellation.CancelAsync();
    if (heartbeatLoop is not null)
      await heartbeatLoop;

    var drainUntil = timeProvider.GetUtcNow().AddSeconds(options.DrainSeconds);
    while (Volatile.Read(ref activeHandlers) > 0 && timeProvider.GetUtcNow() < drainUntil && !cancellationToken.IsCancellationRequested)
      await Task.Delay(DrainPollInterval, timeProvider, CancellationToken.None);

    await StopConnectionSafeAsync();

    if (options.DeregisterOnStop && client is not null && StopReason == "stopped")
    {
      try
      {
        await client.DeregisterAsync(agentId, CancellationToken.None);
      }
      catch (AersApiException ex) when (ex.StatusCode is (int)HttpStatusCode.Unauthorized or (int)HttpStatusCode.NotFound)
      {
        logger.LogDebug("The agent was already deregistered.");
      }
      catch (Exception ex) when (ex is AersApiException or HttpRequestException)
      {
        logger.LogWarning("Deregistration failed; the agent will expire through the heartbeat TTL.");
      }
    }

    running.TrySetResult();
  }

  public async ValueTask DisposeAsync()
  {
    await StopAsync();
    if (connection is not null)
      await connection.DisposeAsync();
    ownedHttp?.Dispose();
    heartbeatCancellation.Dispose();
  }

  private async Task<InvocationResult> RunHandlerAsync(string capability, Func<TaskInvocation, Task<InvocationResult>> handler, TaskInvocation invocation)
  {
    if (Volatile.Read(ref stopping) != 0)
      return new InvocationResult("completed", null, null, SuppressReply: true);

    var startedAt = timeProvider.GetTimestamp();
    Interlocked.Increment(ref activeHandlers);
    try
    {
      InvocationResult result;
      if (validators.TryGetValue(capability, out var validator))
      {
        var violations = validator.Validate(invocation.Input);
        if (violations.Count > 0)
        {
          var details = JsonSerializer.SerializeToElement(new
          {
            errors = violations.Select(v => new { path = v.Path, message = v.Message }).ToArray()
          });
          result = new InvocationResult("failed", null, new TaskError("VALIDATION_ERROR", "Input does not match the capability inputSchema.", details));
          ObserveInvocation(invocation, result, timeProvider.GetElapsedTime(startedAt));
          return result;
        }
      }

      try
      {
        result = await handler(invocation);
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        logger.LogWarning(ex, "Handler for capability {Capability} threw an unhandled exception.", capability);
        result = new InvocationResult("failed", null, new TaskError("INTERNAL_ERROR", "The capability handler failed unexpectedly."));
      }

      ObserveInvocation(invocation, result, timeProvider.GetElapsedTime(startedAt));
      return result;
    }
    finally
    {
      Interlocked.Decrement(ref activeHandlers);
    }
  }

  private void ObserveInvocation(TaskInvocation invocation, InvocationResult result, TimeSpan elapsed)
  {
    options.InvocationObserver?.Invoke(invocation, result);
    var failed = !string.Equals(result.Status, "completed", StringComparison.Ordinal);
    var code = failed ? result.Error?.Code ?? "UNKNOWN_ERROR" : null;
    EmitLifecycle(new AgentHostEvent(
      failed ? AgentHostEventKind.InvocationFailed : AgentHostEventKind.InvocationCompleted,
      options.Card.Name,
      agentId,
      invocation.TaskId,
      invocation.Capability,
      elapsed,
      code));
    var shortTaskId = invocation.TaskId.ToString("N")[..8];
    if (failed)
      logger.LogInformation(
        "[{AgentName}] invocation {TaskId} {Capability} -> failed {ErrorCode} in {ElapsedMs} ms",
        options.Card.Name, shortTaskId, invocation.Capability, code, (long)elapsed.TotalMilliseconds);
    else
      logger.LogInformation(
        "[{AgentName}] invocation {TaskId} {Capability} -> completed in {ElapsedMs} ms",
        options.Card.Name, shortTaskId, invocation.Capability, (long)elapsed.TotalMilliseconds);
  }

  private async Task HeartbeatAsync(CancellationToken cancellationToken)
  {
    var consecutiveFailures = 0;
    while (!cancellationToken.IsCancellationRequested)
    {
      var delay = consecutiveFailures == 0
        ? options.HeartbeatInterval
        : NextBackoffDelay(consecutiveFailures);
      try
      {
        await Task.Delay(delay, timeProvider, cancellationToken);
        await client!.HeartbeatAsync(agentId, cancellationToken);
        consecutiveFailures = 0;
        EmitLifecycle(new AgentHostEvent(AgentHostEventKind.HeartbeatOk, options.Card.Name, agentId));
        logger.LogInformation("[{AgentName}] heartbeat ok", options.Card.Name);
      }
      catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
      {
        return;
      }
      catch (AersApiException ex) when (ex.StatusCode == (int)HttpStatusCode.Unauthorized)
      {
        await EndAsync("credential revoked");
        return;
      }
      catch (AersApiException ex) when (ex.StatusCode == (int)HttpStatusCode.NotFound)
      {
        await EndAsync("agent deregistered");
        return;
      }
      catch (Exception ex) when (ex is AersApiException or HttpRequestException or TaskCanceledException or TimeoutException)
      {
        consecutiveFailures++;
        var nextDelay = NextBackoffDelay(consecutiveFailures);
        logger.LogWarning(
          "Heartbeat failed transiently ({ErrorType}); retrying in {DelaySeconds:0.##} s.",
          ex.GetType().Name,
          nextDelay.TotalSeconds);
      }
    }
  }

  private TimeSpan NextBackoffDelay(int consecutiveFailures)
  {
    var index = Math.Clamp(consecutiveFailures - 1, 0, TransientHeartbeatBackoff.Length - 1);
    var backoff = TransientHeartbeatBackoff[index];
    return backoff < options.HeartbeatInterval ? backoff : options.HeartbeatInterval;
  }

  private async Task EndAsync(string reason)
  {
    Interlocked.CompareExchange(ref stopReason, reason, null);
    if (Interlocked.Exchange(ref stopping, 1) == 0)
    {
      await StopConnectionSafeAsync();
      running.TrySetResult();
    }
  }

  private async Task StopConnectionSafeAsync()
  {
    if (connection is null)
      return;
    try
    {
      await connection.StopAsync(CancellationToken.None);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      logger.LogDebug(ex, "The hub connection was already closed.");
    }
  }

  private void EmitLifecycle(AgentHostEvent lifecycleEvent) => options.LifecycleObserver?.Invoke(lifecycleEvent);
}
