using System.Text.Json;
using AERS.AgentClient;

namespace AERS.AgentConsole;

/// <summary><c>aers discover [--domain d] [--capability c] [--online-only] [--limit n] [--all] [--json]</c></summary>
internal static class DiscoverCommand
{
  public static async Task<int> RunAsync(ConsoleArguments arguments, ConsoleSettings settings, CancellationToken cancellationToken)
  {
    using var session = await CliSession.OpenAsync(settings, arguments, cancellationToken);
    int? limit = arguments.Has("limit") ? arguments.GetInt("limit", 50) : null;
    var query = new AgentQuery(settings.Domain, arguments.Get("capability"), arguments.Has("online-only"), limit);

    var page = await session.Client.ListAgentsAsync(query, cancellationToken);
    var agents = page.Agents.ToList();
    var next = page.NextCursor;
    if (arguments.Has("all"))
    {
      agents.Clear();
      await foreach (var agent in session.Client.ListAllAgentsAsync(query, cancellationToken))
        agents.Add(agent);
      next = null;
    }

    if (arguments.Has("json"))
    {
      Console.WriteLine(JsonSerializer.Serialize(new AgentPage(agents, next), CliSession.OutputJson));
      return 0;
    }

    foreach (var agent in agents)
      Console.WriteLine($"{agent.Name,-28} {agent.Domain,-14} {agent.AgentId:D}  {string.Join(", ", agent.Capabilities.Select(item => item.Name))}");
    Console.WriteLine($"{agents.Count} agent(s) in domain {settings.Domain}{(next is null ? string.Empty : "; more pages available (use --all)")}");
    return 0;
  }
}
