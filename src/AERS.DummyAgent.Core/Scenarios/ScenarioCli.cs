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
    var runner = ScenarioRunner.WithMultiInstance();
    if (arguments.Count != 1)
    {
      output.WriteLine("Usage: scenario <name|list|all|multi>");
      return 2;
    }

    var target = arguments[0];
    if (target == "list")
    {
      foreach (var scenario in runner.Scenarios)
      {
        output.WriteLine($"{scenario.Name,-20} {scenario.Description}{(scenario.RequiresCompose ? "  [needs the compose stack]" : string.Empty)}");
        foreach (var setting in scenario.RequiredServerSettings)
          output.WriteLine($"{string.Empty,-20}   server: {setting}");
      }

      return 0;
    }

    if (target is "all" or "multi")
    {
      // "all" is the single-instance catalog; "multi" is the compose-stack catalog of Week 12.
      var selected = target == "all" ? ScenarioCatalog.All : ScenarioCatalog.MultiInstance;
      var results = new List<ScenarioResult>();
      foreach (var scenario in selected)
        results.Add(await runner.RunAsync(scenario.Name, context, cancellationToken));
      output.WriteLine();
      foreach (var result in results)
        output.WriteLine(Format(result));
      output.WriteLine();
      WriteSummaryTable(results, output);
      return ExitCode(results);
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
    return ExitCode([single]);
  }

  /// <summary>0 all passed, 1 a scenario failed, 2 a scenario could not run or could not be verified here (and none failed).</summary>
  private static int ExitCode(IReadOnlyList<ScenarioResult> results) =>
    results.Any(item => !item.Passed && !item.Unsupported && !item.Unverified)
      ? 1
      : results.Any(item => item.Unsupported || item.Unverified) ? 2 : 0;

  public static string Verdict(ScenarioResult result) =>
    result.Passed ? "PASS" : result.Unsupported ? "SKIP" : result.Unverified ? "UNVERIFIED" : "FAIL";

  public static string Format(ScenarioResult result) =>
    $"{Verdict(result)} {result.Name}: {result.Message}";

  public static void WriteSummaryTable(IReadOnlyList<ScenarioResult> results, TextWriter output)
  {
    var passed = results.Count(item => item.Passed);
    var skipped = results.Count(item => item.Unsupported);
    var unverified = results.Count(item => item.Unverified);
    var failed = results.Count - passed - skipped - unverified;
    output.WriteLine($"{"Scenario",-20} {"Verdict",-10} Message");
    output.WriteLine(new string('-', 64));
    foreach (var result in results)
      output.WriteLine($"{result.Name,-20} {Verdict(result),-10} {result.Message}");
    output.WriteLine();
    var unverifiedText = unverified > 0 ? $", unverified: {unverified}" : string.Empty;
    output.WriteLine($"{passed} of {results.Count} scenarios passed (failed: {failed}, skipped: {skipped}{unverifiedText}).");
  }
}
