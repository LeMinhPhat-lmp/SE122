using System.Text.Json;
using AERS.AgentClient;
using AERS.AgentConsole.Cli;

namespace AERS.AgentConsole.Commands;

/// <summary>
/// <c>aers call --capability c [--target id] --input '{...}' [--input-file f] [--wait s] [--async] [--parent id]</c>.
/// Without --target the first online agent of the domain that offers the capability (not the caller) is used.
/// Exit code 0 completed, 1 failed or timed out.
/// </summary>
internal static class CallCommand
{
  public static async Task<int> RunAsync(ConsoleArguments arguments, ConsoleSettings settings, CancellationToken cancellationToken)
  {
    if (arguments.SubArguments.Count > 0)
      throw new ArgumentException("Usage: call --capability c [--target id] [--input '{...}' | --input-file f] [--wait s] [--async] [--parent id]");

    var capability = arguments.Get("capability") ?? throw new ArgumentException("'--capability' is required.");
    var input = ReadInput(arguments);
    var parent = arguments.Get("parent") is { } parentText
      ? Guid.TryParse(parentText, out var parsedParent) ? parsedParent : throw new ArgumentException("'--parent' must be a UUID.")
      : (Guid?)null;

    using var session = await CliSession.OpenAsync(settings, arguments, cancellationToken);
    var options = new AersAgentConnectionOptions { HubUrl = new Uri(settings.BaseUrl, "hubs/agent"), ApiKey = session.ApiKey };
    await using var connection = new AersAgentConnection(session.Http, options);
    try
    {
      await connection.StartAsync(cancellationToken);
    }
    catch (Exception ex) when (ex is HttpRequestException or System.Net.WebSockets.WebSocketException or System.Net.Sockets.SocketException or IOException)
    {
      throw new ServerUnreachableException($"The hub at {options.HubUrl} could not be reached: {ex.Message}", ex);
    }

    Guid target;
    if (arguments.Get("target") is { } targetText)
      target = Guid.TryParse(targetText, out var parsedTarget) ? parsedTarget : throw new ArgumentException("'--target' must be a UUID.");
    else
    {
      var query = new AgentQuery(settings.Domain, capability, OnlineOnly: true, Limit: null);
      AgentCard? found = null;
      await foreach (var candidate in session.Client.ListAllAgentsAsync(query, cancellationToken))
        if (candidate.AgentId != session.AgentId && candidate.Capabilities.Any(item => item.Name == capability))
        {
          found = candidate;
          break;
        }

      if (found is null)
      {
        Console.Error.WriteLine($"No online agent offering '{capability}' in domain {settings.Domain}.");
        return ExitCodes.Failed;
      }

      target = found.AgentId;
      Console.WriteLine($"discovered {found.Name} ({target:D}) offering {capability}");
    }

    var handle = await connection.SubmitAsync(target, capability, input, parent, cancellationToken);
    Console.WriteLine($"task {handle.TaskId:D} submitted (status {handle.Status})");
    if (arguments.Has("async"))
      return ExitCodes.Success;

    TaskOutcome outcome;
    try
    {
      outcome = await handle.WaitAsync(TimeSpan.FromSeconds(arguments.GetDouble("wait", 30)), cancellationToken);
    }
    catch (TimeoutException ex)
    {
      Console.Error.WriteLine($"{ex.Message} Use 'aers watch {handle.TaskId:D}' to follow it.");
      return ExitCodes.Failed;
    }

    Console.WriteLine($"status {outcome.Status}");
    if (outcome.Output is { } output)
      Console.WriteLine(JsonSerializer.Serialize(output, CliSession.OutputJson));
    if (outcome.Error is { } error)
      Console.WriteLine($"error {error.Code}: {error.Message}{(error.Details is { } details ? " " + details.GetRawText() : string.Empty)}");
    return outcome.Status == "completed" ? ExitCodes.Success : ExitCodes.Failed;
  }

  private static JsonElement ReadInput(ConsoleArguments arguments)
  {
    var text = arguments.Get("input")
      ?? (arguments.Get("input-file") is { } file ? File.ReadAllText(file) : "{}");
    try
    {
      using var document = JsonDocument.Parse(text);
      if (document.RootElement.ValueKind != JsonValueKind.Object)
        throw new ArgumentException("The input must be a JSON object.");
      return document.RootElement.Clone();
    }
    catch (JsonException ex)
    {
      throw new ArgumentException($"The input is not valid JSON: {ex.Message}");
    }
  }
}
