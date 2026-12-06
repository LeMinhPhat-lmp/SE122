using Application.Interfaces.Runtime;
using Infrastructure.Options;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Infrastructure.Runtime;

/// <summary>Liveness keys {prefix}instance:{id}:alive (contract A90). The value is irrelevant; only the existence of the key counts.</summary>
public sealed class RedisInstanceLiveness(IConnectionMultiplexer redis, IOptions<RedisOptions> options)
  : RedisStoreBase(redis, options), IInstanceLiveness
{
  public static string Key(string keyPrefix, string instanceId) => $"{keyPrefix}instance:{instanceId}:alive";

  public Task<bool> IsAliveAsync(string instanceId, CancellationToken cancellationToken = default) =>
    ExecuteAsync(database => database.KeyExistsAsync(Key(KeyPrefix, instanceId)), cancellationToken);

  public Task MarkAliveAsync(string instanceId, TimeSpan ttl, CancellationToken cancellationToken = default) =>
    ExecuteAsync(database => database.StringSetAsync(Key(KeyPrefix, instanceId), "1", ttl), cancellationToken);

  public Task RemoveAsync(string instanceId, CancellationToken cancellationToken = default) =>
    ExecuteAsync(database => database.KeyDeleteAsync(Key(KeyPrefix, instanceId)), cancellationToken);
}
