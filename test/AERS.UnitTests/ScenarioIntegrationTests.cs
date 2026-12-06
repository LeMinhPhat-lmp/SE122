using AERS.DummyAgent.Core.Scenarios;
using Xunit;

namespace AERS.UnitTests;

/// <summary>
/// Runs every scenario of the scenario runner in-process against the real host, PostgreSQL and Redis (task T-05, IT_W10_20
/// onward). The shared host uses the demo profile of contract A91 (timeout 8 s, grace 4 s, depth 3, rate limit 20 per 5 s).
/// </summary>
[Collection("Discovery integration")]
public sealed class ScenarioIntegrationTests(DiscoveryIntegrationFixture fixture)
{
  private static readonly object Gate = new();
  private static AersTestFactory? demo;

  private static readonly Dictionary<string, string?> DemoProfile = new()
  {
    ["Aers:Tasks:DefaultTaskTimeoutSeconds"] = "8",
    ["Aers:Tasks:TimeoutScanIntervalSeconds"] = "1",
    ["Aers:Tasks:TargetDisconnectGraceSeconds"] = "4",
    ["Aers:Policy:MaxRecursionDepth"] = "3",
    ["Aers:Policy:RateLimit:WindowSeconds"] = "5",
    ["Aers:Policy:RateLimit:MaxTasksPerWindow"] = "20"
  };

  private AersTestFactory Demo
  {
    get
    {
      lock (Gate)
        return demo ??= fixture.CreateVariant(DemoProfile);
    }
  }

  private static async Task<ScenarioResult> RunAsync(AersTestFactory factory, string name, TimeSpan? timeoutProbe = null)
  {
    using var http = factory.CreateClient();
    var context = new ScenarioContext
    {
      BaseUrl = http.BaseAddress!,
      RegistrationKey = AersTestFactory.RegistrationKey,
      Http = http,
      TransportFactory = options => new TestServerHubTransport(factory.HubUri, options.ApiKey, () => factory.Server.CreateHandler()),
      AuditProbe = async (taskId, _) => (await factory.GetAuditAsync("task.created", taskId: taskId)).FirstOrDefault()?.Details,
      TimeoutProbe = timeoutProbe ?? TimeSpan.FromSeconds(30)
    };
    return await new ScenarioRunner().RunAsync(name, context);
  }

  private async Task PassesAsync(string name)
  {
    var result = await RunAsync(Demo, name);
    Assert.True(result.Passed, ScenarioCli.Format(result));
    Assert.NotEmpty(result.Steps);
  }

  [DockerFact] public Task IT_W10_20_AsyncAb() => PassesAsync("async-ab");
  [DockerFact] public Task IT_W10_21_CallerOffline() => PassesAsync("caller-offline");
  [DockerFact] public Task IT_W10_22_Timeout() => PassesAsync("timeout");
  [DockerFact] public Task IT_W10_23_TargetReconnect() => PassesAsync("target-reconnect");
  [DockerFact] public Task IT_W10_24_TargetVanishes() => PassesAsync("target-vanishes");
  [DockerFact] public Task IT_W10_25_ChildDeadline() => PassesAsync("child-deadline");
  [DockerFact] public Task IT_W10_26_ChainAbc() => PassesAsync("chain-abc");
  [DockerFact] public Task IT_W10_27_Cycle() => PassesAsync("cycle");
  [DockerFact] public Task IT_W10_28_SelfCall() => PassesAsync("self-call");
  [DockerFact] public Task IT_W10_29_Depth() => PassesAsync("depth");
  [DockerFact] public Task IT_W10_30_RateLimit() => PassesAsync("rate-limit");
  [DockerFact] public Task IT_W10_31_CrossDomain() => PassesAsync("cross-domain");
  [DockerFact] public Task IT_W10_32_RevokedKey() => PassesAsync("revoked-key");
  [DockerFact] public Task IT_W10_33_OrphanRootWithAuditProbe() => PassesAsync("orphan-root");
  [DockerFact] public Task IT_W10_34_JobHuntRegister() => PassesAsync("jobhunt-register");
  [DockerFact] public Task IT_W10_35_JobHuntSearch() => PassesAsync("jobhunt-search");
  [DockerFact] public Task IT_W10_36_JobHuntRecommend() => PassesAsync("jobhunt-recommend");
  [DockerFact] public Task IT_W10_37_JobHuntLoopback() => PassesAsync("jobhunt-loopback");

  [DockerFact]
  public async Task IT_W10_38_DepthFailsWhenTheServerLimitIsTooHigh()
  {
    var factory = fixture.CreateVariant(new Dictionary<string, string?>(DemoProfile) { ["Aers:Policy:MaxRecursionDepth"] = "50" });

    var result = await RunAsync(factory, "depth");

    Assert.False(result.Passed);
    Assert.Contains("DEPTH_EXCEEDED", result.Message);
  }

  [DockerFact]
  public async Task IT_W10_39_TimeoutFailsWhenTheServerTimeoutIsTooLong()
  {
    var factory = fixture.CreateVariant(new Dictionary<string, string?>(DemoProfile) { ["Aers:Tasks:DefaultTaskTimeoutSeconds"] = "300" });

    var result = await RunAsync(factory, "timeout", TimeSpan.FromSeconds(3));

    Assert.False(result.Passed);
    Assert.Contains("server timeout >", result.Message);
    Assert.Contains("deploy/docker-compose.demo.yml", result.Message);
  }
}
