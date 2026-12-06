using AERS.AgentClient;

namespace AERS.AgentConsole.Demo;

/// <summary>How the demo reaches AERS. Tests inject an in-process HTTP client and transport; the console uses the defaults.</summary>
internal sealed class DemoEnvironment
{
  public required Uri BaseUrl { get; init; }

  public required string RegistrationKey { get; init; }

  public HttpClient? HttpClient { get; init; }

  public Func<AersAgentConnectionOptions, IHubTransport>? TransportFactory { get; init; }

  public TimeProvider Clock { get; init; } = TimeProvider.System;

  /// <summary>Upper bound for waiting on a root task. Exceeding it in Act 5 means the server profile is not the demo profile.</summary>
  public TimeSpan MaxWait { get; init; } = TimeSpan.FromSeconds(25);

  public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(15);
}

/// <summary>What to run: the selected act numbers (1..5), the domain of Acts 1-4 and the output mode.</summary>
internal sealed record DemoOptions(IReadOnlySet<int> Acts, string Domain, bool Json, bool NoColor)
{
  public const string DefaultDomain = "jobhunt";

  public static readonly IReadOnlySet<int> AllActs = new HashSet<int> { 1, 2, 3, 4, 5 };

  /// <summary>Parses <c>all</c>, a number from 1 to 5 or a comma separated list of them.</summary>
  public static IReadOnlySet<int> ParseActs(string? value)
  {
    if (value is null || string.Equals(value, "all", StringComparison.OrdinalIgnoreCase))
      return AllActs;

    var acts = new HashSet<int>();
    foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
      if (!int.TryParse(part, out var number) || number is < 1 or > 5)
        throw new ArgumentException($"'--act' must be 'all' or numbers from 1 to 5, got '{part}'.");
      acts.Add(number);
    }

    return acts.Count == 0 ? throw new ArgumentException("'--act' must name at least one act.") : acts;
  }
}
