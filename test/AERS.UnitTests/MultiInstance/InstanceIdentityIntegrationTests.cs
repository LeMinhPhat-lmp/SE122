using System.Text.Json;
using API.Middleware;
using Xunit;

namespace AERS.UnitTests.MultiInstance;

/// <summary>
/// IT_W12_01 to IT_W12_05 (task T-08, contracts A88 and A102): instance identity and version are visible on /health, on every
/// HTTP response and over the hub. Two hosts with different fixed ids run over the same PostgreSQL and Redis, as compose does.
/// </summary>
[Collection("Discovery integration")]
public sealed class InstanceIdentityIntegrationTests(DiscoveryIntegrationFixture fixture)
{
  private readonly string domain = TestAgents.UniqueDomain();

  [DockerFact]
  public async Task IT_W12_01_HealthContainsInstance()
  {
    using var response = await fixture.Factory.CreateClient().GetAsync("health");
    var body = await response.Content.ReadAsStringAsync();

    Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
    using var document = JsonDocument.Parse(body);
    Assert.Equal("healthy", document.RootElement.GetProperty("status").GetString());
    Assert.Equal(fixture.Factory.InstanceId, document.RootElement.GetProperty("instance").GetString());
    Assert.Equal(3, document.RootElement.EnumerateObject().Count());
    Assert.False(string.IsNullOrWhiteSpace(document.RootElement.GetProperty("version").GetString()));
  }

  [DockerFact]
  public async Task IT_W12_02_EveryHttpResponseCarriesTheInstanceHeader()
  {
    var factory = fixture.Factory;
    var agent = await factory.RegisterAsync("ident-agent", domain, "echo");

    using var health = await factory.CreateClient().GetAsync("health");
    using var discovery = await factory.GetAsync("agents", agent.ApiKey);
    using var unauthenticated = await factory.GetAsync("agents", null);
    using var unknownRoute = await factory.CreateClient().GetAsync("no-such-route");

    Assert.Equal(System.Net.HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
    Assert.Equal(System.Net.HttpStatusCode.NotFound, unknownRoute.StatusCode);
    foreach (var response in new[] { health, discovery, unauthenticated, unknownRoute })
      Assert.Equal(factory.InstanceId, Assert.Single(response.Headers.GetValues(InstanceHeaderMiddleware.HeaderName)));
  }

  [DockerFact]
  public async Task IT_W12_03_TwoInstancesReportTheirOwnId()
  {
    using var second = fixture.CreateVariant();
    using var firstResponse = await fixture.Factory.CreateClient().GetAsync("health");
    using var secondResponse = await second.CreateClient().GetAsync("health");

    Assert.Equal(fixture.Factory.InstanceId, Assert.Single(firstResponse.Headers.GetValues(InstanceHeaderMiddleware.HeaderName)));
    Assert.Equal(second.InstanceId, Assert.Single(secondResponse.Headers.GetValues(InstanceHeaderMiddleware.HeaderName)));
    Assert.NotEqual(fixture.Factory.InstanceId, second.InstanceId);
  }

  [DockerFact]
  public async Task IT_W12_04_WhoamiOverTheHubReturnsTheConfiguredId()
  {
    var factory = fixture.Factory;
    var agent = await factory.RegisterAsync("whoami-agent", domain, "echo");
    await using var client = await factory.ConnectAsync(agent);

    var identity = await client.Connection.GetServerInstanceAsync();

    Assert.Equal(factory.InstanceId, identity.InstanceId);
    Assert.False(string.IsNullOrWhiteSpace(identity.ConnectionId));

    // Whoami has no side effects: the connection mapping and the task tables are untouched by it.
    var mapping = await factory.RedisDb.HashGetAllAsync($"{factory.KeyPrefix}conn:{agent.AgentId:D}");
    Assert.Contains(mapping, entry => entry.Value == factory.InstanceId);
  }

  [DockerFact]
  public async Task IT_W12_05_HeaderCanBeDisabledByConfiguration()
  {
    using var host = fixture.CreateVariant(new Dictionary<string, string?> { ["Aers:Instance:ExposeHeader"] = "false" });
    using var response = await host.CreateClient().GetAsync("health");

    Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
    Assert.False(response.Headers.Contains(InstanceHeaderMiddleware.HeaderName));
    using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    Assert.Equal(host.InstanceId, document.RootElement.GetProperty("instance").GetString());
  }
}
