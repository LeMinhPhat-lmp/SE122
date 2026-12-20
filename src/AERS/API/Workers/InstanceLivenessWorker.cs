using API.Realtime;
using Application.Interfaces.Runtime;
using Application.Logging;
using Application.Options;
using Microsoft.Extensions.Options;

namespace API.Workers;

/// <summary>
/// Keeps the liveness key of this instance alive (contract A90). The first key is written in <see cref="StartAsync"/>, which
/// runs before the web server accepts connections (the server starts last), so a connection never binds before its instance is
/// alive. On a graceful stop, <see cref="IHostApplicationLifetime.ApplicationStopping"/> fires BEFORE the server drains its
/// connections: the instance is marked not alive first, then every mapping it holds is released, then SignalR drains.
/// A crash skips all of this and is detected by the expiry of the key.
/// </summary>
public sealed class InstanceLivenessWorker(
  IServiceScopeFactory scopeFactory,
  IInstanceLiveness liveness,
  LiveConnectionTracker liveConnections,
  IHostApplicationLifetime applicationLifetime,
  IOptions<InstanceOptions> instanceOptions,
  DependencyLogLimiter dependencyLogLimiter,
  TimeProvider timeProvider,
  ILogger<InstanceLivenessWorker> logger) : BackgroundService
{
  private static readonly TimeSpan CleanupBudget = TimeSpan.FromSeconds(5);

  public override async Task StartAsync(CancellationToken cancellationToken)
  {
    await RefreshAsync(cancellationToken);
    await base.StartAsync(cancellationToken);
  }

  protected override async Task ExecuteAsync(CancellationToken stoppingToken)
  {
    using var stoppingRegistration = applicationLifetime.ApplicationStopping.Register(() => ReleaseInstanceAsync().GetAwaiter().GetResult());
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(instanceOptions.Value.LivenessIntervalSeconds), timeProvider);

    try
    {
      while (await timer.WaitForNextTickAsync(stoppingToken))
      {
        // After the stop signal the key must stay deleted.
        if (applicationLifetime.ApplicationStopping.IsCancellationRequested)
          return;

        await RefreshAsync(stoppingToken);
        await RepairMappingsAsync(stoppingToken);
      }
    }
    catch (OperationCanceledException)
    {
      // Stopping.
    }
  }

  private async Task RefreshAsync(CancellationToken cancellationToken)
  {
    var options = instanceOptions.Value;
    try
    {
      await liveness.MarkAliveAsync(options.Id, TimeSpan.FromSeconds(options.LivenessTtlSeconds), cancellationToken);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // Redis is down: the next tick tries again. Until then other instances may consider this one dead once the TTL passes.
      if (dependencyLogLimiter.TryAcquire(DependencyLogLimiter.Redis))
        LogEvents.DependencyUnavailable(logger, DependencyLogLimiter.Redis, ex.GetType().Name);
    }
  }

  /// <summary>
  /// Re-binds the live connections of this instance whose mapping is missing, for example after Redis lost its data (restart):
  /// the SignalR connections survive that, the mappings do not, and nothing else would make the agent reconnect. A mapping that
  /// names another connection (a newer connection of the agent, possibly on another instance) is never overwritten.
  /// </summary>
  private async Task RepairMappingsAsync(CancellationToken cancellationToken)
  {
    try
    {
      await using var scope = scopeFactory.CreateAsyncScope();
      var registry = scope.ServiceProvider.GetRequiredService<IConnectionRegistry>();
      var instanceId = instanceOptions.Value.Id;

      foreach (var (agentId, connectionId) in liveConnections.Snapshot())
      {
        using var logScope = logger.BeginScope(new Dictionary<string, object?>
        {
          ["TargetAgentId"] = agentId,
          ["ConnectionId"] = connectionId,
          ["InstanceId"] = instanceId
        });
        if (await registry.ResolveAsync(agentId, cancellationToken) is not null)
          continue;

        await registry.BindAsync(agentId, connectionId, instanceId, cancellationToken);

        // The connection may have closed between the snapshot and the bind: do not leave a mapping for a dead connection id.
        if (!liveConnections.Snapshot().Contains((agentId, connectionId)))
          await registry.UnbindAsync(agentId, connectionId, cancellationToken);
        else
          LogEvents.HubConnected(logger);
      }
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      if (dependencyLogLimiter.TryAcquire(DependencyLogLimiter.Redis))
        LogEvents.DependencyUnavailable(logger, DependencyLogLimiter.Redis, ex.GetType().Name);
    }
  }

  /// <summary>Graceful stop, step 1 and 2 of A90 (the SignalR drain is step 3 and is done by the host).</summary>
  private async Task ReleaseInstanceAsync()
  {
    var options = instanceOptions.Value;
    if (!options.GracefulShutdownCleanup)
      return;

    using var budget = new CancellationTokenSource(CleanupBudget);
    try
    {
      await liveness.RemoveAsync(options.Id, budget.Token);

      await using var scope = scopeFactory.CreateAsyncScope();
      var registry = scope.ServiceProvider.GetRequiredService<IConnectionRegistry>();
      var tracker = scope.ServiceProvider.GetRequiredService<IDisconnectTracker>();

      // Releasing a mapping the same way a closing connection would keeps the grace logic of ADR-W7-03: the agent is marked as
      // disconnected now, and the mark is cleared when it reconnects (to any instance). A task of a target that never returns
      // fails with TARGET_UNAVAILABLE after the grace period instead of waiting for its full deadline.
      foreach (var (agentId, connectionId) in liveConnections.Snapshot())
        if (await registry.UnbindAsync(agentId, connectionId, budget.Token))
          await tracker.MarkDisconnectedAsync(agentId, timeProvider.GetUtcNow(), budget.Token);

      // Anything left behind under this instance id (for example a mapping that was bound during the stop).
      await registry.PurgeInstanceAsync(options.Id, budget.Token);
    }
    catch (Exception ex) when (ex is not OperationCanceledException || budget.IsCancellationRequested)
    {
      if (dependencyLogLimiter.TryAcquire(DependencyLogLimiter.Redis))
        LogEvents.DependencyUnavailable(logger, DependencyLogLimiter.Redis, ex.GetType().Name);
    }
  }
}
