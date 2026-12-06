using Application.Interfaces.Policies;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Xunit;

namespace AERS.UnitTests;

[Collection("Discovery integration")]
public sealed class RateLimiterIntegrationTests(DiscoveryIntegrationFixture fixture)
{
  [DockerFact]
  public async Task FiftyConcurrentAcquisitionsAllowExactlyTenAndSetTtl()
  {
    // A dedicated host with a long window so the burst can never straddle a window boundary.
    using var factory = fixture.CreateVariant(new Dictionary<string, string?>
    {
      ["Aers:Policy:RateLimit:WindowSeconds"] = "60",
      ["Aers:Policy:RateLimit:MaxTasksPerWindow"] = "10"
    });
    var callerId = Guid.NewGuid();

    using var scope = factory.Services.CreateScope();
    var limiter = scope.ServiceProvider.GetRequiredService<IRateLimiter>();
    var decisions = await Task.WhenAll(
      Enumerable.Range(0, 50).Select(_ => limiter.TryAcquireAsync(callerId)));

    Assert.Equal(10, decisions.Count(decision => decision.Allowed));
    Assert.All(decisions.Where(decision => !decision.Allowed), decision => Assert.Equal(0, decision.Remaining));

    var key = Assert.Single(await RateLimitKeysAsync(factory, callerId));
    var ttl = await factory.RedisDb.KeyTimeToLiveAsync(key);
    Assert.True(ttl.HasValue && ttl.Value > TimeSpan.Zero && ttl.Value <= TimeSpan.FromSeconds(61));
  }

  /// <summary>Finds the counter keys of a caller without computing the window start (which could differ by a boundary).</summary>
  internal static async Task<List<RedisKey>> RateLimitKeysAsync(AersTestFactory factory, Guid callerId)
  {
    var keys = new List<RedisKey>();
    foreach (var server in factory.Redis.GetServers().Where(server => !server.IsReplica))
      await foreach (var key in server.KeysAsync(pattern: $"{factory.KeyPrefix}ratelimit:{callerId:D}:*"))
        keys.Add(key);

    return keys;
  }
}
