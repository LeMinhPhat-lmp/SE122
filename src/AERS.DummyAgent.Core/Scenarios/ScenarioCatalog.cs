namespace AERS.DummyAgent.Core.Scenarios;

/// <summary>The 18 scenarios in execution order: the 14 protocol scenarios, then the 4 JobHunt scenarios.</summary>
public static class ScenarioCatalog
{
  public static IReadOnlyList<IScenario> All { get; } = Build();

  private static IReadOnlyList<IScenario> Build()
  {
    var byName = AsyncScenarios.All()
      .Concat(RecursionScenarios.All())
      .Concat(PolicyScenarios.All())
      .Concat(JobHuntScenarios.All())
      .ToDictionary(item => item.Name, StringComparer.Ordinal);

    string[] order =
    [
      "async-ab", "caller-offline", "timeout", "target-reconnect", "target-vanishes", "child-deadline",
      "chain-abc", "cycle", "self-call", "depth", "rate-limit", "cross-domain", "revoked-key", "orphan-root",
      "jobhunt-register", "jobhunt-search", "jobhunt-recommend", "jobhunt-loopback"
    ];
    return order.Select(name => byName[name]).ToList();
  }
}
