using Infrastructure.Runtime;

namespace AERS.UnitTests;

/// <summary>
/// Two AERS hosts in one process over the shared Testcontainers PostgreSQL and Redis (contract D12-07). Ids are
/// <c>aers-1-xxxxxxxx</c> and <c>aers-2-xxxxxxxx</c>: the fixed prefix of the compose ids with a per-test suffix, because the Redis
/// of the fixture is shared by all tests and an instance purges the mappings of its own id when it starts. Liveness is fast
/// (interval 1 s, TTL 3 s) as the task requires.
/// </summary>
public sealed class TwoInstanceHarness : IDisposable
{
  public static readonly TimeSpan LivenessTtl = TimeSpan.FromSeconds(3);

  private readonly DiscoveryIntegrationFixture fixture;

  public TwoInstanceHarness(
    DiscoveryIntegrationFixture fixture,
    IReadOnlyDictionary<string, string?>? overrides = null,
    IReadOnlyDictionary<string, string?>? overridesForSecond = null)
  {
    this.fixture = fixture;
    Suffix = Guid.NewGuid().ToString("N")[..8];
    Domain = TestAgents.UniqueDomain();

    var shared = new Dictionary<string, string?>
    {
      ["Aers:Instance:LivenessIntervalSeconds"] = "1",
      ["Aers:Instance:LivenessTtlSeconds"] = "3"
    };
    if (overrides is not null)
      foreach (var (key, value) in overrides)
        shared[key] = value;

    First = Create($"aers-1-{Suffix}", shared);
    var secondSettings = new Dictionary<string, string?>(shared);
    if (overridesForSecond is not null)
      foreach (var (key, value) in overridesForSecond)
        secondSettings[key] = value;
    Second = Create($"aers-2-{Suffix}", secondSettings);

    // Touching Services starts each host (liveness key, workers, hub).
    _ = First.Services;
    _ = Second.Services;
  }

  public string Suffix { get; }

  /// <summary>A unique domain per harness, so agents of different tests never see each other.</summary>
  public string Domain { get; }

  public AersTestFactory First { get; }

  public AersTestFactory Second { get; }

  public Task<RegisteredAgent> RegisterAsync(string name, params string[] capabilityNames) =>
    First.RegisterAsync(name, Domain, capabilityNames);

  /// <summary>Redis key of the liveness marker of an instance, as written by <see cref="RedisInstanceLiveness"/>.</summary>
  public string LivenessKey(AersTestFactory instance) => RedisInstanceLiveness.Key(instance.KeyPrefix, instance.InstanceId);

  public string MappingKey(AersTestFactory instance, Guid agentId) => $"{instance.KeyPrefix}conn:{agentId:D}";

  public Task WaitUntilAliveAsync(AersTestFactory instance) =>
    TestWait.UntilAsync(async () => await instance.RedisDb.KeyExistsAsync(LivenessKey(instance)), $"{instance.InstanceId} to be alive");

  private AersTestFactory Create(string id, IReadOnlyDictionary<string, string?> settings) =>
    new(fixture.PostgresConnectionString, fixture.RedisConnectionString, id, settings);

  public void Dispose()
  {
    Second.Dispose();
    First.Dispose();
  }
}
