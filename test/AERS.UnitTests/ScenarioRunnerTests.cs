using AERS.AgentClient;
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
}
