namespace AERS.DummyAgent.Core.Scenarios;

/// <summary>
/// The shared <c>scenario list|all|&lt;name&gt;</c> command of the console client and the Dummy Agent.
/// Exit codes: 0 every scenario passed, 1 a scenario failed, 2 usage error.
/// </summary>
public static class ScenarioCli
{
  public static async Task<int> RunAsync(
    IReadOnlyList<string> arguments,
    ScenarioContext context,
    TextWriter output,
    CancellationToken cancellationToken = default)
  {
    var runner = new ScenarioRunner();
    if (arguments.Count != 1)
    {
      output.WriteLine("Usage: scenario <name|list|all>");
      return 2;
    }

    var target = arguments[0];
    if (target == "list")
    {
      foreach (var scenario in runner.Scenarios)
      {
        output.WriteLine($"{scenario.Name,-20} {scenario.Description}");
        foreach (var setting in scenario.RequiredServerSettings)
          output.WriteLine($"{string.Empty,-20}   server: {setting}");
      }

      return 0;
    }

    if (target == "all")
    {
      var results = await runner.RunAllAsync(context, cancellationToken);
      output.WriteLine();
      foreach (var result in results)
        output.WriteLine(Format(result));
      output.WriteLine();
      output.WriteLine($"{results.Count(item => item.Passed)} of {results.Count} scenarios passed.");
      return results.All(item => item.Passed) ? 0 : 1;
    }

    var scenarioToRun = runner.Find(target);
    if (scenarioToRun is null)
    {
      output.WriteLine($"Unknown scenario '{target}'. Run 'scenario list'.");
      return 2;
    }

    foreach (var setting in scenarioToRun.RequiredServerSettings)
      context.Log($"[{target}] required server setting: {setting}");
    var single = await runner.RunAsync(target, context, cancellationToken);
    output.WriteLine(Format(single));
    return single.Passed ? 0 : 1;
  }

  public static string Format(ScenarioResult result) =>
    $"{(result.Passed ? "PASS" : "FAIL")} {result.Name}: {result.Message}";
}
