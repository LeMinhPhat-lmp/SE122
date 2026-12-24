using Application.Interfaces.Runtime;
using Application.Logging;

namespace API.Realtime;

/// <summary>
/// Every instance subscribes to the revocation channel and aborts the hub connection of a revoked agent if it holds it
/// (ADR-W8-03). If Redis is not reachable at startup the subscription is retried every few seconds.
/// </summary>
public sealed class ConnectionTerminationSubscriber(
  IRevocationSubscriber subscriber,
  LiveConnectionTracker liveConnections,
  DependencyLogLimiter dependencyLogLimiter,
  ILogger<ConnectionTerminationSubscriber> logger) : BackgroundService
{
  private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

  protected override async Task ExecuteAsync(CancellationToken stoppingToken)
  {
    try
    {
      while (true)
      {
        try
        {
          await subscriber.SubscribeAsync(OnRevoked, stoppingToken);
          break;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
          if (dependencyLogLimiter.TryAcquire(DependencyLogLimiter.Redis))
            LogEvents.DependencyUnavailable(logger, DependencyLogLimiter.Redis, ex.GetType().Name);
          await Task.Delay(RetryDelay, stoppingToken);
        }
      }

      await Task.Delay(Timeout.Infinite, stoppingToken);
    }
    catch (OperationCanceledException)
    {
      // Stopping.
    }
  }

  public override async Task StopAsync(CancellationToken cancellationToken)
  {
    try
    {
      await subscriber.UnsubscribeAsync(cancellationToken);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      if (dependencyLogLimiter.TryAcquire(DependencyLogLimiter.Redis))
        LogEvents.DependencyUnavailable(logger, DependencyLogLimiter.Redis, ex.GetType().Name);
    }

    await base.StopAsync(cancellationToken);
  }

  private void OnRevoked(Guid agentId)
  {
    if (liveConnections.Abort(agentId))
    {
      using var scope = LogScopes.BeginAgentScope(logger, "TargetAgentId", agentId);
      LogEvents.HubDisconnected(logger);
    }
  }
}
