using AERS.AgentClient;
using AERS.DummyAgent.Core.Chaos;
using AERS.DummyAgent.Core.Scenarios;
using Xunit;

namespace AERS.UnitTests;

/// <summary>
/// Runner mechanics and real scenario unit tests (task T-05).
/// Runs 17 of the 18 single-instance catalog scenarios against the protocol-faithful in-memory <see cref="FakeAersServer"/>
/// on both a clean PASS path and a targeted fault-injected FAIL path that asserts the exact violated expectation.
/// Excluded from unit tests (verified in Docker integration tests instead):
/// - <c>child-deadline</c>: uses a 3 s wall-clock child delay plus server-side timeout-worker scan clamping (<c>IT_W10_25_ChildDeadline</c>).
/// - Week 12 multi-instance scenarios (<c>lb-distribution</c>, <c>scale-smoke</c>, <c>instance-failover</c>, <c>caller-failover</c>, <c>redis-restart</c>): require Nginx/Redis backplane/Docker (<c>IT_W12_50…60</c> and <c>scripts/chaos/run-drill.sh</c>).
/// </summary>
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

  [Fact]
  public async Task OrphanRoot_WithoutAuditProbe_ReturnsUnverifiedAndExitsTwo()
  {
    using var server = new FakeAersServer();
    using var http = server.CreateHttpClient();
    using var output = new StringWriter();
    var context = server.CreateScenarioContext(http, includeAuditProbe: false);

    var exit = await ScenarioCli.RunAsync(["orphan-root"], context, output);

    Assert.Equal(2, exit);
    var text = output.ToString();
    Assert.Contains("UNVERIFIED orphan-root:", text, StringComparison.Ordinal);
    Assert.DoesNotContain("PASS orphan-root:", text, StringComparison.Ordinal);
  }

  [Fact]
  public void SummaryTable_PrintsOneRowPerScenarioIncludingUnverifiedAndTotals()
  {
    var results = new[]
    {
      new ScenarioResult("async-ab", true, "ok", []),
      new ScenarioResult("timeout", false, "too slow", []),
      new ScenarioResult("instance-failover", false, "docker missing", [], Unsupported: true),
      new ScenarioResult("orphan-root", false, "no audit probe", [], Unverified: true)
    };
    using var output = new StringWriter();

    ScenarioCli.WriteSummaryTable(results, output);
    var text = output.ToString();

    Assert.Contains("Scenario", text, StringComparison.Ordinal);
    Assert.Contains("async-ab", text, StringComparison.Ordinal);
    Assert.Contains("timeout", text, StringComparison.Ordinal);
    Assert.Contains("instance-failover", text, StringComparison.Ordinal);
    Assert.Contains("UNVERIFIED", text, StringComparison.Ordinal);
    Assert.Contains("1 of 4 scenarios passed (failed: 1, skipped: 1, unverified: 1).", text, StringComparison.Ordinal);
  }

  // ---- Real scenario PASS and FAIL paths against FakeAersServer (17 of 18 single-instance scenarios) ---------------------

  public static IEnumerable<object[]> RealScenarioPassAndFailCases()
  {
    yield return ["async-ab", new FakeAersServerOptions(), new FakeAersServerOptions { CorruptEchoOutput = true }, "output echoes the input"];
    yield return ["caller-offline", new FakeAersServerOptions(), new FakeAersServerOptions { RedeliverAfterAck = true }, "the acknowledged result is not delivered again"];
    yield return ["timeout", new FakeAersServerOptions { TaskTimeout = TimeSpan.FromMilliseconds(120) }, new FakeAersServerOptions { TaskTimeout = TimeSpan.FromMilliseconds(120), TimeoutErrorCode = "INTERNAL_ERROR" }, "failed TASK_TIMEOUT"];
    yield return ["target-reconnect", new FakeAersServerOptions { TargetDisconnectGrace = TimeSpan.FromSeconds(4) }, new FakeAersServerOptions { TargetDisconnectGrace = TimeSpan.FromMilliseconds(50) }, "completed, not failed TARGET_UNAVAILABLE"];
    yield return ["target-vanishes", new FakeAersServerOptions { TargetDisconnectGrace = TimeSpan.FromMilliseconds(120) }, new FakeAersServerOptions { TargetDisconnectGrace = TimeSpan.FromMilliseconds(120), TargetUnavailableRetryable = false }, "TARGET_UNAVAILABLE is retryable"];
    yield return ["chain-abc", new FakeAersServerOptions(), new FakeAersServerOptions { CorruptChildDepth = true }, "C's invocation has depth 1"];
    yield return ["cycle", new FakeAersServerOptions(), new FakeAersServerOptions { OmitCycleRootTaskId = true }, "rootTaskId"];
    yield return ["self-call", new FakeAersServerOptions(), new FakeAersServerOptions { OmitCycleRootTaskId = true }, "rootTaskId"];
    yield return ["depth", new FakeAersServerOptions { MaxRecursionDepth = 3 }, new FakeAersServerOptions { MaxRecursionDepth = 3, OmitMaxDepthDetail = true }, "maxDepth"];
    yield return ["rate-limit", new FakeAersServerOptions { RateLimitMaxTasks = 3, RateLimitWindow = TimeSpan.FromMilliseconds(120) }, new FakeAersServerOptions { RateLimitMaxTasks = 3, RateLimitWindow = TimeSpan.FromMilliseconds(120), SecondWindowExtraAllowed = true }, "a fresh window accepts exactly the limit"];
    yield return ["cross-domain", new FakeAersServerOptions(), new FakeAersServerOptions { UnknownAgentReturns403 = true }, "unknown agent gives 404 AGENT_NOT_FOUND"];
    yield return ["revoked-key", new FakeAersServerOptions(), new FakeAersServerOptions { AllowRestAfterDeregister = true }, "the old key gives 401 AUTHENTICATION_FAILED"];
    yield return ["orphan-root", new FakeAersServerOptions(), new FakeAersServerOptions { OmitOrphanSuspectFlag = true }, "audit task.created of the orphan has orphanSuspect = true"];
    yield return ["jobhunt-register", new FakeAersServerOptions(), new FakeAersServerOptions { DropLastAgentFromDiscovery = true }, "discovery returns 4 agents"];
    yield return ["jobhunt-search", new FakeAersServerOptions(), new FakeAersServerOptions { StripCompanySummaryInResult = true }, "at least one summary carries the Company Research note"];
    yield return ["jobhunt-recommend", new FakeAersServerOptions(), new FakeAersServerOptions { MutateSecondRecommendScore = true }, "two identical calls give identical output"];
    yield return ["jobhunt-loopback", new FakeAersServerOptions { MaxRecursionDepth = 3 }, new FakeAersServerOptions { MaxRecursionDepth = 1 }, "the root cause is CYCLE_DETECTED"];
  }

  [Theory]
  [MemberData(nameof(RealScenarioPassAndFailCases))]
  internal async Task RealScenario_PassesOnValidServer_AndFailsNamingViolatedExpectation(
    string scenarioName,
    FakeAersServerOptions validOptions,
    FakeAersServerOptions faultyOptions,
    string expectedViolation)
  {
    using (var validServer = new FakeAersServer(validOptions))
    using (var validHttp = validServer.CreateHttpClient())
    {
      var pass = await new ScenarioRunner().RunAsync(scenarioName, validServer.CreateScenarioContext(validHttp));
      Assert.True(pass.Passed, $"Expected {scenarioName} to PASS, got: {ScenarioCli.Format(pass)}");
      Assert.False(pass.Unverified);
      Assert.False(pass.Unsupported);
      Assert.NotEmpty(pass.Steps);
    }

    using (var faultyServer = new FakeAersServer(faultyOptions))
    using (var faultyHttp = faultyServer.CreateHttpClient())
    {
      var fail = await new ScenarioRunner().RunAsync(scenarioName, faultyServer.CreateScenarioContext(faultyHttp));
      Assert.False(fail.Passed, $"Expected {scenarioName} to FAIL under fault injection, got: {ScenarioCli.Format(fail)}");
      Assert.False(fail.Unverified);
      Assert.False(fail.Unsupported);
      Assert.Contains(expectedViolation, fail.Message, StringComparison.Ordinal);
    }
  }

  private sealed class FakeUnavailableChaos(string reason) : IChaos
  {
    public Task<string?> CheckAvailableAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(reason);
    public Task KillInstanceAsync(string service, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task StartInstanceAsync(string service, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task RestartRedisAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
  }
}
