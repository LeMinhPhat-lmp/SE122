using System.Text.Json;
using AERS.AgentClient;
using AERS.AgentConsole.Cli;

namespace AERS.AgentConsole.Commands;

/// <summary><c>aers discover [--domain d] [--capability c] [--online-only] [--limit n] [--all] [--json]</c></summary>
internal static class DiscoverCommand
{
  public static async Task<int> RunAsync(
    ConsoleArguments arguments,
    ConsoleSettings settings,
    CancellationToken cancellationToken,
    HttpClient? httpClient = null,
    TextWriter? output = null)
  {
    arguments.RequireOnly("base-url", "url", "registration-key", "api-key", "agent-key", "domain", "capability", "online-only", "limit", "all", "json");
    if (arguments.SubArguments.Count > 0)
      throw new ArgumentException("Usage: discover [--domain d] [--capability c] [--online-only] [--limit n] [--all] [--json]");

    var writer = output ?? Console.Out;
    using var session = await CliSession.OpenAsync(settings, arguments, cancellationToken, httpClient);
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
      writer.WriteLine(JsonSerializer.Serialize(new AgentPage(agents, next), CliSession.OutputJson));
      return ExitCodes.Success;
    }

    foreach (var agent in agents)
      writer.WriteLine($"{agent.Name,-28} {agent.Domain,-14} {agent.AgentId:D}  {string.Join(", ", agent.Capabilities.Select(item => item.Name))}");
    writer.WriteLine($"{agents.Count} agent(s) in domain {settings.Domain}{(next is null ? string.Empty : "; more pages available (use --all)")}");
    return ExitCodes.Success;
  }
}
