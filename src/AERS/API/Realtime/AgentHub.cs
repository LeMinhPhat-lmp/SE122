using API.Authentication;
using Application.Constants;
using Application.DTOs.Tasks;
using Application.Exceptions;
using Application.Interfaces.Features;
using Application.Interfaces.Observability;
using Application.Interfaces.Runtime;
using Application.Logging;
using Application.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace API.Realtime;

/// <summary>Answer of the hub method <c>Whoami</c> (camelCase on the wire: instanceId, connectionId).</summary>
public sealed record WhoamiResponse(string InstanceId, string ConnectionId);

/// <summary>
/// SignalR hub at /hubs/agent (decisions A21 and A22). A thin adapter: all logic is in ITaskMessageService.
/// Authentication uses the existing ApiKey scheme (header X-Api-Key on the negotiate and transport requests); a missing,
/// wrong, revoked or registration key is rejected with 401 before the connection exists. The key is never read from the
/// query string and never logged.
/// </summary>
[Authorize(AuthenticationSchemes = AuthSchemes.ApiKey)]
public sealed class AgentHub(
  ITaskMessageService messageService,
  IConnectionRegistry connectionRegistry,
  IDisconnectTracker disconnectTracker,
  LiveConnectionTracker liveConnections,
  IServiceScopeFactory scopeFactory,
  IHostApplicationLifetime applicationLifetime,
  IOptions<InstanceOptions> instanceOptions,
  DependencyLogLimiter dependencyLogLimiter,
  HubMessageThrottle hubMessageThrottle,
  TimeProvider timeProvider,
  IAersMetrics metrics,
  ILogger<AgentHub> logger) : Hub
{
  /// <summary>
  /// Client to server. The token is deliberately not Context.ConnectionAborted: a caller that disconnects in the middle of a
  /// task.create must not leave a task half-created (inserted but never dispatched).
  /// </summary>
  public async Task<EnvelopeAck> Send(TaskEnvelope envelope)
  {
    var throttle = hubMessageThrottle.TryAcquire(Context.ConnectionId);
    if (!throttle.Allowed)
    {
      metrics.TryRecord(meter => meter.RecordThrottleRejection("hub"));
      if (throttle.FirstRejection)
        LogEvents.HubThrottled(logger);
      if (throttle.AbortConnection)
        Context.Abort();
      else if (throttle.FirstRejection)
        _ = AbortIfContinuouslyThrottledAsync(Context.ConnectionId, Context);
      return new EnvelopeAck(false, null, null, new ErrorPayload(ErrorCodes.RateLimited, "The hub message rate limit was exceeded."));
    }

    var request = Context.GetHttpContext()?.Request;
    var correlationId = CorrelationIdNormalizer.Normalize(
      envelope?.CorrelationId,
      request?.Headers["X-Api-Key"].FirstOrDefault(),
      request?.Headers["X-Registration-Key"].FirstOrDefault());
    var agent = Context.User!.ToAgentContext();
    var properties = new Dictionary<string, object?>
    {
      ["CorrelationId"] = correlationId,
      ["ConnectionId"] = Context.ConnectionId,
      ["CallerAgentId"] = agent.AgentId,
      ["MessageType"] = envelope is not null && TaskMessageTypes.All.Contains(envelope.MessageType) ? envelope.MessageType : "unknown"
    };
    using var scope = logger.BeginScope(properties);
    var normalizedEnvelope = envelope is null ? null! : envelope with { CorrelationId = correlationId };
    try
    {
      var acknowledgement = await messageService.HandleAsync(normalizedEnvelope, agent, CancellationToken.None);
      var outcome = acknowledgement.Accepted
        ? "ok"
        : acknowledgement.Error?.Code == ErrorCodes.RateLimited ? "throttled" : "error";
      var messageType = envelope is not null && TaskMessageTypes.All.Contains(envelope.MessageType)
        ? ToMetricMessageType(envelope.MessageType)
        : null;
      if (messageType is not null)
        metrics.TryRecord(meter => meter.RecordHubMessage(messageType, outcome));
      return acknowledgement;
    }
    catch (Exception)
    {
      var messageType = envelope is not null && TaskMessageTypes.All.Contains(envelope.MessageType)
        ? ToMetricMessageType(envelope.MessageType)
        : null;
      if (messageType is not null)
        metrics.TryRecord(meter => meter.RecordHubMessage(messageType, "error"));
      throw;
    }
  }

  /// <summary>
  /// Diagnostic (contract A88): which AERS instance serves this connection. Not part of the task protocol and without side effects.
  /// </summary>
  public WhoamiResponse Whoami()
  {
    metrics.TryRecord(meter => meter.RecordHubMessage("whoami", "ok"));
    return new WhoamiResponse(instanceOptions.Value.Id, Context.ConnectionId);
  }

  public override async Task OnConnectedAsync()
  {
    var agent = Context.User!.ToAgentContext();
    if (agent.AgentId is not { } agentId)
    {
      Context.Abort();
      return;
    }

    var connectionId = Context.ConnectionId;
    using var agentScope = logger.BeginScope(new Dictionary<string, object?>
    {
      ["TargetAgentId"] = agentId,
      ["ConnectionId"] = connectionId,
      ["InstanceId"] = instanceOptions.Value.Id
    });

    try
    {
      await connectionRegistry.BindAsync(agentId, connectionId, instanceOptions.Value.Id);
    }
    catch (StateStoreUnavailableException ex)
    {
      // Never stay connected without a mapping: the agent could not receive anything.
      if (dependencyLogLimiter.TryAcquire(DependencyLogLimiter.Redis))
        LogEvents.DependencyUnavailable(logger, DependencyLogLimiter.Redis, ex.GetType().Name);
      Context.Abort();
      return;
    }

    liveConnections.Add(agentId, Context);
    metrics.TryRecord(meter => meter.SetHubConnections(liveConnections.Count));
    LogEvents.HubConnected(logger);

    try
    {
      // ADR-W7-03: the agent is back, so a pending disconnect mark no longer applies.
      await disconnectTracker.ClearAsync(agentId);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      if (dependencyLogLimiter.TryAcquire(DependencyLogLimiter.Redis))
        LogEvents.DependencyUnavailable(logger, DependencyLogLimiter.Redis, ex.GetType().Name);
    }

    await base.OnConnectedAsync();

    // A49 / ADR-W7-02: redeliver unacknowledged results OUTSIDE the connect path. The hub's own DI scope ends with this
    // invocation, so the work gets a new scope. The application stopping token (not CancellationToken.None) is used so that a
    // shutdown does not wait for it; an abandoned pass loses nothing because nothing is deleted before the caller acknowledges.
    var stopping = applicationLifetime.ApplicationStopping;
    _ = Task.Run(async () =>
    {
      try
      {
        await using var scope = scopeFactory.CreateAsyncScope();
        using var recoveryScope = logger.BeginScope(new Dictionary<string, object?>
        {
          ["TargetAgentId"] = agentId,
          ["ConnectionId"] = connectionId,
          ["InstanceId"] = instanceOptions.Value.Id
        });
        await scope.ServiceProvider.GetRequiredService<ITaskRecoveryService>().RedeliverAsync(agentId, stopping);
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        LogEvents.WorkerIterationFailed(logger, "task-recovery", ex.GetType().Name);
      }
    });
  }

  public override async Task OnDisconnectedAsync(Exception? exception)
  {
    hubMessageThrottle.Remove(Context.ConnectionId);
    if (Context.User!.ToAgentContext().AgentId is { } agentId)
    {
      using var agentScope = logger.BeginScope(new Dictionary<string, object?>
      {
        ["TargetAgentId"] = agentId,
        ["ConnectionId"] = Context.ConnectionId,
        ["InstanceId"] = instanceOptions.Value.Id
      });
      liveConnections.Remove(agentId, Context.ConnectionId);
      metrics.TryRecord(meter => meter.SetHubConnections(liveConnections.Count));
      LogEvents.HubDisconnected(logger);

      try
      {
        // Compare-and-delete: a newer connection of the same agent keeps its mapping.
        var unbound = await connectionRegistry.UnbindAsync(agentId, Context.ConnectionId);

        // A45 / ADR-W7-03: nothing is failed here. A target may reconnect and still answer, and a caller disconnecting does not
        // affect its tasks. Only when this was the current connection is the time of the disconnect recorded; the timeout
        // worker fails the target's working tasks if it has not reconnected after TargetDisconnectGraceSeconds.
        if (unbound)
          await disconnectTracker.MarkDisconnectedAsync(agentId, timeProvider.GetUtcNow());
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        if (dependencyLogLimiter.TryAcquire(DependencyLogLimiter.Redis))
          LogEvents.DependencyUnavailable(logger, DependencyLogLimiter.Redis, ex.GetType().Name);
      }
    }

    await base.OnDisconnectedAsync(exception);
  }

  private static string? ToMetricMessageType(string messageType) => messageType switch
  {
    TaskMessageTypes.Create => "create",
    TaskMessageTypes.Result => "result",
    TaskMessageTypes.StatusEvent => "status",
    TaskMessageTypes.Ack => "ack",
    _ => null
  };

  private async Task AbortIfContinuouslyThrottledAsync(string connectionId, HubCallerContext context)
  {
    try
    {
      await Task.Delay(TimeSpan.FromSeconds(5), timeProvider, context.ConnectionAborted);
      if (hubMessageThrottle.IsContinuouslyThrottled(connectionId))
        context.Abort();
    }
    catch (OperationCanceledException)
    {
    }
  }
}
