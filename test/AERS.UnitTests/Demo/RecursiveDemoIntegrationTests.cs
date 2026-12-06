using System.Text.Json;
using AERS.AgentConsole.Demo;
using Xunit;

namespace AERS.UnitTests.Demo;

/// <summary>
/// IT_W11_01 to IT_W11_08: the acts of <c>aers demo recursive</c> run in-process against a real host, PostgreSQL and Redis.
/// The server uses the demo profile scaled down for tests: depth 3, timeout 6 s, grace 2 s, scan 1 s, rate limit 20 per 5 s.
/// </summary>
[Collection("Discovery integration")]
public sealed class RecursiveDemoIntegrationTests(DiscoveryIntegrationFixture fixture)
{
  private readonly string domain = TestAgents.UniqueDomain();

  private async Task<DemoReport> RunAsync(params int[] acts)
  {
    using var host = fixture.CreateVariant(new Dictionary<string, string?>
    {
      ["Aers:Policy:MaxRecursionDepth"] = "3",
      ["Aers:Policy:RateLimit:WindowSeconds"] = "5",
      ["Aers:Policy:RateLimit:MaxTasksPerWindow"] = "20",
      ["Aers:Tasks:DefaultTaskTimeoutSeconds"] = "6",
      ["Aers:Tasks:TimeoutScanIntervalSeconds"] = "1",
      ["Aers:Tasks:TargetDisconnectGraceSeconds"] = "2"
    });
    var environment = new DemoEnvironment
    {
      BaseUrl = host.Server.BaseAddress,
      RegistrationKey = AersTestFactory.RegistrationKey,
      HttpClient = host.CreateClient(),
      TransportFactory = options => new TestServerHubTransport(options.HubUrl, options.ApiKey, () => host.Server.CreateHandler()),
      HeartbeatInterval = TimeSpan.FromSeconds(5),
      MaxWait = TimeSpan.FromSeconds(20)
    };
    var report = await RecursiveDemoCommand.RunInProcessAsync(
      environment, new DemoOptions(new HashSet<int>(acts), domain, true, true), CancellationToken.None);
    Assert.All(report.Acts, act => Assert.True(act.Passed, string.Join("; ", act.Checks.Where(check => !check.Passed).Select(check => $"{check.Name}: {check.Detail}"))));
    return report;
  }

  [DockerFact]
  public async Task IT_W11_01_Act1_AToB()
  {
    var report = await RunAsync(1);
    var act = Assert.Single(report.Acts);
    Assert.Equal("1", act.Id);
    Assert.Single(act.Tree);
    Assert.Empty(act.Tree[0].Children);
  }

  [DockerFact]
  public async Task IT_W11_02_Act2_AToBToC()
  {
    var act = Assert.Single((await RunAsync(2)).Acts);
    Assert.Equal("search_jobs", act.Tree[0].Capability);
    Assert.All(act.Tree[0].Children, child => Assert.Equal("research_company", child.Capability));
  }

  [DockerFact]
  public async Task IT_W11_03_Act3_FourLevelsAndParallelChildren()
  {
    var act = Assert.Single((await RunAsync(3)).Acts);
    Assert.Equal("recommend_jobs", act.Tree[0].Capability);
    Assert.Contains(act.Tree[0].Children, child => child.Capability == "analyze_cv");
    Assert.Contains(act.Tree[0].Children, child => child.Capability == "search_jobs");
  }

  [DockerFact]
  public async Task IT_W11_04_Act4_CycleIsRejectedAndRootFails()
  {
    var act = Assert.Single((await RunAsync(4)).Acts);
    Assert.Equal("failed", act.RootStatus);
    Assert.Equal("UPSTREAM_FAILED", act.RootErrorCode);
    Assert.Contains(act.Timeline, entry => entry.Event.Contains("rejected CYCLE_DETECTED (no task)"));
  }

  [DockerFact]
  public async Task IT_W11_05_Act5a_DepthOverflow()
  {
    var report = await RunAsync(5);
    var act = report.Acts.Single(item => item.Id == "5a");
    Assert.Equal("DEPTH_EXCEEDED", act.RootErrorCode);
    Assert.Equal(3, report.ServerProfile.MaxRecursionDepth);
  }

  [DockerFact]
  public async Task IT_W11_06_Act5b_SilentMiddleAgent()
  {
    var report = await RunAsync(5);
    var act = report.Acts.Single(item => item.Id == "5b");
    Assert.Equal("failed", act.RootStatus);
  }

  [DockerFact]
  public async Task IT_W11_07_Act5c_DroppingAgent()
  {
    var report = await RunAsync(5);
    var act = report.Acts.Single(item => item.Id == "5c");
    Assert.Equal("TARGET_UNAVAILABLE", act.RootErrorCode);
  }

  [DockerFact]
  public async Task IT_W11_08_AllActsPassAndJsonParses()
  {
    var report = await RunAsync(1, 2, 3, 4, 5);

    Assert.Equal(7, report.Acts.Count);
    Assert.Equal(0, report.ExitCode);
    using var document = JsonDocument.Parse(DemoRenderer.Json(report));
    Assert.Equal(7, document.RootElement.GetProperty("acts").GetArrayLength());
    Assert.True(document.RootElement.GetProperty("verdict").GetProperty("allPassed").GetBoolean());
  }
}
