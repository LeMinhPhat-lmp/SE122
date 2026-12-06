namespace AERS.DummyAgent.Core.Scenarios;

/// <summary>Runs scenarios against a live server. Replaces the dry run of Week 7 (contract A81, task T-05).</summary>
public sealed class ScenarioRunner
{
  private readonly IReadOnlyList<IScenario> scenarios;

  public ScenarioRunner(IEnumerable<IScenario>? scenarios = null)
  {
    this.scenarios = (scenarios ?? ScenarioCatalog.All).ToList();
  }

  public IReadOnlyList<IScenario> Scenarios => scenarios;

  public static ScenarioRunner WithMultiInstance() => new(ScenarioCatalog.All.Concat(ScenarioCatalog.MultiInstance));

  public IReadOnlyList<string> SupportedScenarios => scenarios.Select(item => item.Name).ToList();

  public IScenario? Find(string name) =>
    scenarios.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));

  public async Task<ScenarioResult> RunAsync(string name, ScenarioContext context, CancellationToken cancellationToken = default)
  {
    var scenario = Find(name);
    if (scenario is null)
      return new ScenarioResult(name, false, $"Unknown scenario '{name}'.", []);

    if (scenario.RequiresCompose)
    {
      var reason = context.Chaos is null
        ? "docker compose is not available (set AERS_COMPOSE_FILES and run it against the compose stack)"
        : await context.Chaos.CheckAvailableAsync(cancellationToken);
      if (reason is not null)
        return new ScenarioResult(scenario.Name, false, $"Not run: {scenario.Name} needs the docker compose stack, but {reason}.", [], Unsupported: true);
    }

    using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    limit.CancelAfter(context.ScenarioTimeLimit);
    await using var run = new ScenarioRun(context, scenario.Name) { Cancellation = limit.Token };
    context.Log($"[{scenario.Name}] {scenario.Description}");
    try
    {
      var message = await scenario.RunAsync(run, limit.Token);
      return new ScenarioResult(scenario.Name, true, message, run.Steps);
    }
    catch (ScenarioFailedException ex)
    {
      return new ScenarioResult(scenario.Name, false, ex.Message, run.Steps);
    }
    catch (ScenarioUnverifiedException ex)
    {
      return new ScenarioResult(scenario.Name, false, ex.Message, run.Steps, Unverified: true);
    }
    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
    {
      return new ScenarioResult(scenario.Name, false,
        $"The scenario did not finish within {context.ScenarioTimeLimit.TotalSeconds:0} s.", run.Steps);
    }
    catch (AERS.AgentClient.AersApiException ex)
    {
      return new ScenarioResult(scenario.Name, false,
        $"Unexpected server answer {ex.StatusCode} {ex.Code}: {ex.Message}", run.Steps);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      return new ScenarioResult(scenario.Name, false, $"Unexpected {ex.GetType().Name}: {ex.Message}", run.Steps);
    }
  }

  /// <summary>Runs every scenario sequentially, in catalog order. A failing scenario does not stop the others.</summary>
  public async Task<IReadOnlyList<ScenarioResult>> RunAllAsync(ScenarioContext context, CancellationToken cancellationToken = default)
  {
    var results = new List<ScenarioResult>();
    foreach (var scenario in scenarios)
      results.Add(await RunAsync(scenario.Name, context, cancellationToken));
    return results;
  }
}
