using Application.Interfaces.Runtime;
using Application.Logging;
using Infrastructure.Persistences;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Infrastructure.Runtime;

public sealed class DependencyHealthChecker(
  AersDbContext context,
  IConnectionMultiplexer redis,
  DependencyLogLimiter dependencyLogLimiter,
  ILogger<DependencyHealthChecker> logger) : IDependencyHealthChecker
{
  public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default) =>
    (await GetDependencyHealthAsync(cancellationToken)).IsHealthy;

  public async Task<DependencyHealthStatus> GetDependencyHealthAsync(CancellationToken cancellationToken = default)
  {
    var postgresUp = false;
    var redisUp = false;

    try
    {
      postgresUp = await context.Database.CanConnectAsync(cancellationToken);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      if (dependencyLogLimiter.TryAcquire(DependencyLogLimiter.Postgres))
        LogEvents.DependencyUnavailable(logger, DependencyLogLimiter.Postgres, ex.GetType().Name);
    }

    try
    {
      await redis.GetDatabase().PingAsync();
      redisUp = true;
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      if (dependencyLogLimiter.TryAcquire(DependencyLogLimiter.Redis))
        LogEvents.DependencyUnavailable(logger, DependencyLogLimiter.Redis, ex.GetType().Name);
    }

    return new DependencyHealthStatus(postgresUp, redisUp);
  }
}
