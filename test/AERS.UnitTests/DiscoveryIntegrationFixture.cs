using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;
using Xunit;

namespace AERS.UnitTests;

/// <summary>
/// Shared Docker-backed fixture (one PostgreSQL 16 and one Redis 7 container per test run) used by every integration test
/// class through the "Discovery integration" collection. Containers start only when AERS_RUN_INTEGRATION_TESTS=1 (decision A71).
/// Tests are isolated by unique domains and agents; nothing is truncated between tests.
/// </summary>
public sealed class DiscoveryIntegrationFixture : IAsyncLifetime
{
  public const string RegistrationKey = AersTestFactory.RegistrationKey;

  private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:16")
    .WithDatabase("aers")
    .WithUsername("aers")
    .WithPassword("aers")
    .Build();

  private readonly RedisContainer redis = new RedisBuilder("redis:7")
    .Build();

  private readonly List<AersTestFactory> variants = [];
  private int variantCounter;

  /// <summary>The default host (instance id "it-main"), configured with the test defaults of contract section 1.10.</summary>
  public AersTestFactory Factory { get; private set; } = null!;

  public string PostgresConnectionString => postgres.GetConnectionString();

  public string RedisConnectionString => redis.GetConnectionString();

  public async Task InitializeAsync()
  {
    if (!IntegrationSwitch.Enabled)
      return;

    await postgres.StartAsync();
    await redis.StartAsync();
    Factory = new AersTestFactory(PostgresConnectionString, RedisConnectionString, "it-main");

    // Touching Services starts the host, which applies the migrations (Development, decision A9).
    _ = Factory.Services;
  }

  public async Task DisposeAsync()
  {
    foreach (var variant in variants)
      variant.Dispose();

    Factory?.Dispose();
    await redis.DisposeAsync();
    await postgres.DisposeAsync();
  }

  public HttpClient CreateClient() => Factory.CreateClient();

  /// <summary>
  /// A second host with its own instance id over the same PostgreSQL and Redis. <paramref name="overrides"/> replace the
  /// defaults; <paramref name="configureServices"/> replaces services (for example a failing Redis store).
  /// The fixture disposes every variant, and a test may dispose its own earlier.
  /// </summary>
  public AersTestFactory CreateVariant(
    IReadOnlyDictionary<string, string?>? overrides = null,
    Action<IServiceCollection>? configureServices = null,
    Action<ILoggingBuilder>? configureLogging = null)
  {
    var id = $"it-variant-{Interlocked.Increment(ref variantCounter)}";
    var variant = new AersTestFactory(PostgresConnectionString, RedisConnectionString, id, overrides, configureServices, configureLogging);
    lock (variants)
      variants.Add(variant);
    return variant;
  }

  public Task<RegisteredAgent> RegisterAgentAsync(HttpClient client, string domain, string name, params object[] capabilities) =>
    TestAgents.RegisterWithAsync(client, name, domain, capabilities);
}

[CollectionDefinition("Discovery integration")]
public sealed class DiscoveryIntegrationCollection : ICollectionFixture<DiscoveryIntegrationFixture>
{
}
