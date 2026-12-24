using System.Globalization;
using Application.Interfaces.Security;
using Application.Options;
using Infrastructure.Options;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Infrastructure.Runtime;

public sealed class RedisAuthFailureThrottle(
  IConnectionMultiplexer redis,
  IOptions<RedisOptions> redisOptions,
  IOptions<SecurityOptions> securityOptions,
  TimeProvider timeProvider)
  : RedisStoreBase(redis, redisOptions), IAuthFailureThrottle
{
  public Task<AuthThrottleDecision> CheckAsync(string clientAddress, CancellationToken cancellationToken = default)
  {
    var options = securityOptions.Value.AuthThrottle;
    if (!options.Enabled)
      return Task.FromResult(new AuthThrottleDecision(false, 0));

    var now = timeProvider.GetUtcNow();
    var window = GetWindowStart(now, options.WindowSeconds);
    var key = Key(clientAddress, window);
    return ExecuteAsync(async database =>
    {
      var count = (long?)await database.StringGetAsync(key) ?? 0L;
      var ttl = await database.KeyTimeToLiveAsync(key);
      var retryAfter = ttl is { TotalSeconds: > 0 } ? (int)Math.Ceiling(ttl.Value.TotalSeconds) : options.WindowSeconds;
      return new AuthThrottleDecision(count >= options.MaxFailuresPerWindow, retryAfter);
    }, cancellationToken);
  }

  public Task RecordFailureAsync(string clientAddress, CancellationToken cancellationToken = default)
  {
    var options = securityOptions.Value.AuthThrottle;
    if (!options.Enabled)
      return Task.CompletedTask;

    var now = timeProvider.GetUtcNow();
    var window = GetWindowStart(now, options.WindowSeconds);
    var key = Key(clientAddress, window);
    return ExecuteAsync(async database =>
    {
      var count = await database.StringIncrementAsync(key);
      if (count == 1)
        await database.KeyExpireAsync(key, TimeSpan.FromSeconds(options.WindowSeconds));
    }, cancellationToken);
  }

  public static long GetWindowStart(DateTimeOffset now, int windowSeconds) =>
    now.ToUnixTimeSeconds() / windowSeconds * windowSeconds;

  private string Key(string address, long window) =>
    $"{KeyPrefix}authfail:{address}:{window.ToString(CultureInfo.InvariantCulture)}";
}
