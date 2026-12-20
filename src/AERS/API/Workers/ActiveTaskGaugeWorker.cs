using Application.Interfaces.Observability;
using Application.Interfaces.Repositories;
using Application.Interfaces.Runtime;
using Application.Logging;
using Domain.Enums;

namespace API.Workers;

public sealed class ActiveTaskGaugeWorker(
  IServiceScopeFactory scopeFactory,
  IAersMetrics metrics,
  TimeProvider timeProvider,
  ILogger<ActiveTaskGaugeWorker> logger) : BackgroundService
{
  private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);
  private static readonly TimeSpan ActiveTaskRefreshInterval = TimeSpan.FromSeconds(10);

  protected override async Task ExecuteAsync(CancellationToken stoppingToken)
  {
    using var timer = new PeriodicTimer(RefreshInterval, timeProvider);
    var nextActiveRefresh = DateTimeOffset.MinValue;

    try
    {
      do
      {
        await RefreshDependenciesAsync(stoppingToken);
        if (timeProvider.GetUtcNow() >= nextActiveRefresh)
        {
          await RefreshActiveTasksAsync(stoppingToken);
          nextActiveRefresh = timeProvider.GetUtcNow().Add(ActiveTaskRefreshInterval);
        }
      }
      while (await timer.WaitForNextTickAsync(stoppingToken));
    }
    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
    {
    }
  }

  public async Task RunOnceAsync(CancellationToken cancellationToken = default)
  {
    await RefreshDependenciesAsync(cancellationToken);
    await RefreshActiveTasksAsync(cancellationToken);
  }

  private async Task RefreshDependenciesAsync(CancellationToken cancellationToken)
  {
    try
    {
      await using var scope = scopeFactory.CreateAsyncScope();
      var state = await scope.ServiceProvider
        .GetRequiredService<IDependencyHealthChecker>()
        .GetDependencyHealthAsync(cancellationToken);
      metrics.TryRecord(meter => meter.SetDependencyUp("postgres", state.PostgresUp));
      metrics.TryRecord(meter => meter.SetDependencyUp("redis", state.RedisUp));
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      LogEvents.WorkerIterationFailed(logger, "observability-dependencies", ex.GetType().Name);
    }
  }

  private async Task RefreshActiveTasksAsync(CancellationToken cancellationToken)
  {
    try
    {
      await using var scope = scopeFactory.CreateAsyncScope();
      var counts = await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().TaskRepository
        .GetActiveCountsAsync(cancellationToken);
      var submitted = counts.FirstOrDefault(count => count.Status == AgentTaskStatus.Submitted)?.Count ?? 0;
      var working = counts.FirstOrDefault(count => count.Status == AgentTaskStatus.Working)?.Count ?? 0;
      metrics.TryRecord(meter => meter.SetActiveTaskCount("submitted", submitted));
      metrics.TryRecord(meter => meter.SetActiveTaskCount("working", working));
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      LogEvents.WorkerIterationFailed(logger, "observability-active-tasks", ex.GetType().Name);
    }
  }
}
