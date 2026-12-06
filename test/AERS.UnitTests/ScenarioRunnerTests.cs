using System.Net;
using System.Text;
using AERS.AgentClient;
using AERS.DummyAgent.Core.Chaos;
using AERS.DummyAgent.Core.Scenarios;
using Xunit;

namespace AERS.UnitTests;

/// <summary>Runner mechanics (task T-05) with scripted scenarios: verdicts, cleanup, time limit, exit codes. No server needed.</summary>
public sealed class ScenarioRunnerTests
{
  private static ScenarioContext Context(HttpClient http, Action<string>? log = null, TimeSpan? limit = null) => new()
  {
    BaseUrl = http.BaseAddress!,
    RegistrationKey = "key",
    Http = http,
    Log = log ?? (_ => { }),
    ScenarioTimeLimit = limit ?? TimeSpan.FromSeconds(5)
  };

  private static HttpClient Http() => new() { BaseAddress = new Uri("http://aers.test/") };

  private static ScenarioRunner Runner(Func<ScenarioRun, CancellationToken, Task<string>> body) =>
    new([new DelegateScenario("scripted", "A scripted scenario.", [], body)]);

  [Fact]
  public async Task PassingScenario_ReturnsItsMessageAndNumberedSteps()
  {
    using var http = Http();
    var lines = new List<string>();
    var runner = Runner((run, _) =>
    {
      run.Step("first");
      run.Step("second");
      return Task.FromResult("all good");
    });

    var result = await runner.RunAsync("scripted", Context(http, lines.Add));

    Assert.True(result.Passed);
    Assert.Equal("all good", result.Message);
    Assert.Equal([1, 2], result.Steps.Select(step => step.Number));
    Assert.Contains("[scripted] 2. second", lines);
    Assert.Equal("PASS scripted: all good", ScenarioCli.Format(result));
  }

  [Fact]
  public async Task FailedExpectation_IsNamedInTheMessage_AndCleanupStillRuns()
  {
    using var http = Http();
    var cleaned = false;
    var runner = Runner((run, _) =>
    {
      run.AddCleanup(() =>
      {
        cleaned = true;
        return Task.CompletedTask;
      });
      run.Expect(1 + 1 == 3, "arithmetic still works");
      return Task.FromResult("unreachable");
    });

    var result = await runner.RunAsync("scripted", Context(http));

    Assert.False(result.Passed);
    Assert.Contains("arithmetic still works", result.Message);
    Assert.True(cleaned);
    Assert.StartsWith("FAIL scripted:", ScenarioCli.Format(result));
  }

  [Fact]
  public async Task ServerRejection_BecomesAFailureWithCodeAndStatus()
  {
    using var http = Http();
    var runner = Runner((_, _) => throw new AersApiException(429, "RATE_LIMITED", "slow down"));

    var result = await runner.RunAsync("scripted", Context(http));

    Assert.False(result.Passed);
    Assert.Contains("429 RATE_LIMITED", result.Message);
  }

  [Fact]
  public async Task ScenarioExceedingTheTimeLimit_Fails()
  {
    using var http = Http();
    var runner = Runner(async (_, token) =>
    {
      await Task.Delay(Timeout.Infinite, token);
      return "never";
    });

    var result = await runner.RunAsync("scripted", Context(http, limit: TimeSpan.FromMilliseconds(200)));

    Assert.False(result.Passed);
    Assert.Contains("did not finish", result.Message);
  }

  [Fact]
  public async Task Cli_ListsEighteenScenarios_AndRejectsUnknownNamesWithExitCodeTwo()
  {
    using var http = Http();
    var output = new StringWriter();

    var listed = await ScenarioCli.RunAsync(["list"], Context(http), output);
    var unknown = await ScenarioCli.RunAsync(["nope"], Context(http), output);
    var usage = await ScenarioCli.RunAsync([], Context(http), output);

    Assert.Equal(0, listed);
    Assert.Equal(2, unknown);
    Assert.Equal(2, usage);
    var text = output.ToString();
    foreach (var name in new ScenarioRunner().SupportedScenarios)
      Assert.Contains(name, text);
    Assert.Equal(18, new ScenarioRunner().Scenarios.Count);
  }

  [Fact]
  public void Catalog_HasUniqueNamesAndDescriptions()
  {
    var scenarios = ScenarioCatalog.All;

    Assert.Equal(scenarios.Count, scenarios.Select(item => item.Name).Distinct().Count());
    Assert.All(scenarios, item => Assert.False(string.IsNullOrWhiteSpace(item.Description)));
  }

  [Fact]
  public void Catalog_HasExactEighteenA81Scenarios()
  {
    string[] expected =
    [
      "async-ab", "caller-offline", "timeout", "target-reconnect", "target-vanishes", "child-deadline",
      "chain-abc", "cycle", "self-call", "depth", "rate-limit", "cross-domain", "revoked-key", "orphan-root",
      "jobhunt-register", "jobhunt-search", "jobhunt-recommend", "jobhunt-loopback"
    ];

    Assert.Equal(18, ScenarioCatalog.All.Count);
    Assert.Equal(expected, ScenarioCatalog.All.Select(item => item.Name).ToArray());
  }

  [Fact]
  public void MultiInstanceCatalog_HasExactFiveWeek12Scenarios()
  {
    string[] expected = ["instance-failover", "caller-failover", "redis-restart", "lb-distribution", "scale-smoke"];

    Assert.Equal(5, ScenarioCatalog.MultiInstance.Count);
    Assert.Equal(expected.OrderBy(n => n, StringComparer.Ordinal), ScenarioCatalog.MultiInstance.Select(item => item.Name).OrderBy(n => n, StringComparer.Ordinal));
  }

  [Theory]
  [InlineData("instance-failover")]
  [InlineData("caller-failover")]
  [InlineData("redis-restart")]
  public async Task ComposeRequiringScenario_WithDockerMissing_ExitsTwoWithClearMessage(string scenarioName)
  {
    using var http = Http();
    var output = new StringWriter();
    var context = new ScenarioContext
    {
      BaseUrl = http.BaseAddress!,
      RegistrationKey = "key",
      Http = http,
      Log = output.WriteLine,
      Chaos = new FakeUnavailableChaos("docker missing")
    };

    var exit = await ScenarioCli.RunAsync([scenarioName], context, output);

    Assert.Equal(2, exit);
    var text = output.ToString();
    Assert.Contains("docker missing", text, StringComparison.OrdinalIgnoreCase);
    Assert.Contains($"SKIP {scenarioName}:", text, StringComparison.Ordinal);
    Assert.DoesNotContain($"PASS {scenarioName}:", text, StringComparison.Ordinal);
  }

  public static IEnumerable<object[]> AllSingleInstanceScenarioNames() =>
    ScenarioCatalog.All.Select(scenario => new object[] { scenario.Name });

  [Theory]
  [MemberData(nameof(AllSingleInstanceScenarioNames))]
  public async Task EveryCatalogScenario_FailsCleanlyAgainstScriptedFailingServer(string scenarioName)
  {
    using var http = new HttpClient(new FailingServerHandler()) { BaseAddress = new Uri("http://aers.test/") };
    var context = new ScenarioContext
    {
      BaseUrl = http.BaseAddress!,
      RegistrationKey = "key",
      Http = http,
      Log = _ => { },
      ScenarioTimeLimit = TimeSpan.FromSeconds(5),
      TransportFactory = _ => new FakeHubTransport()
    };

    var result = await new ScenarioRunner().RunAsync(scenarioName, context);

    Assert.False(result.Passed);
    Assert.False(result.Unsupported);
    Assert.Equal(scenarioName, result.Name);
    Assert.False(string.IsNullOrWhiteSpace(result.Message));
  }

  [Theory]
  [MemberData(nameof(AllSingleInstanceScenarioNames))]
  public async Task EveryCatalogScenario_HasScriptedPassAndFailRunnerPaths(string scenarioName)
  {
    using var http = Http();
    var passRunner = new ScenarioRunner([new DelegateScenario(scenarioName, "pass", [], (run, _) =>
    {
      run.Step("ok");
      return Task.FromResult("passed");
    })]);
    var failRunner = new ScenarioRunner([new DelegateScenario(scenarioName, "fail", [], (run, _) =>
    {
      run.Expect(false, "expected failure");
      return Task.FromResult("never");
    })]);

    var pass = await passRunner.RunAsync(scenarioName, Context(http));
    var fail = await failRunner.RunAsync(scenarioName, Context(http));

    Assert.True(pass.Passed);
    Assert.Equal($"PASS {scenarioName}: passed", ScenarioCli.Format(pass));
    Assert.False(fail.Passed);
    Assert.StartsWith($"FAIL {scenarioName}:", ScenarioCli.Format(fail), StringComparison.Ordinal);
  }

  [Fact]
  public void SummaryTable_PrintsOneRowPerScenarioAndTotals()
  {
    var results = new[]
    {
      new ScenarioResult("async-ab", true, "ok", []),
      new ScenarioResult("timeout", false, "too slow", []),
      new ScenarioResult("instance-failover", false, "docker missing", [], Unsupported: true)
    };
    using var output = new StringWriter();

    ScenarioCli.WriteSummaryTable(results, output);
    var text = output.ToString();

    Assert.Contains("Scenario", text, StringComparison.Ordinal);
    Assert.Contains("async-ab", text, StringComparison.Ordinal);
    Assert.Contains("timeout", text, StringComparison.Ordinal);
    Assert.Contains("instance-failover", text, StringComparison.Ordinal);
    Assert.Contains("1 of 3 scenarios passed (failed: 1, skipped: 1).", text, StringComparison.Ordinal);
  }

  private sealed class FakeUnavailableChaos(string reason) : IChaos
  {
    public Task<string?> CheckAvailableAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(reason);
    public Task KillInstanceAsync(string service, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task StartInstanceAsync(string service, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task RestartRedisAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
  }

  private sealed class FailingServerHandler : HttpMessageHandler
  {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
      Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
      {
        Content = new StringContent("""{"code":"INTERNAL_ERROR","message":"scripted failure"}""", Encoding.UTF8, "application/json")
      });
  }
}
