using System.Text.Json;
using AERS.AgentClient;
using AERS.AgentConsole.Cli;

namespace AERS.AgentConsole.Commands;

/// <summary>
/// <c>aers call --capability c [--target id] --input '{...}' [--input-file f] [--wait s] [--async] [--parent id]</c>.
/// Without --target the first online agent of the domain that offers the capability (not the caller) is used.
/// Exit code 0 completed, 1 failed or timed out.
/// </summary>
internal sealed record CallRequest(
  string Capability,
  JsonElement Input,
  Guid? Target,
  Guid? Parent,
  TimeSpan Wait,
  bool Async);

internal static class CallCommand
{
  public static async Task<int> RunAsync(
    ConsoleArguments arguments,
    ConsoleSettings settings,
    CancellationToken cancellationToken,
    HttpClient? httpClient = null,
    Func<AersAgentConnectionOptions, IHubTransport>? transportFactory = null,
    ICredentialStore? credentialStore = null,
    TextWriter? output = null)
  {
    var request = ParseRequest(arguments);
    var writer = output ?? Console.Out;

    using var session = await CliSession.OpenAsync(settings, arguments, cancellationToken, httpClient, credentialStore);
    var options = new AersAgentConnectionOptions { HubUrl = new Uri(settings.BaseUrl, "hubs/agent"), ApiKey = session.ApiKey };
    await using var connection = new AersAgentConnection(session.Http, options, transportFactory?.Invoke(options));
    try
    {
      await connection.StartAsync(cancellationToken);
    }
    catch (Exception ex) when (ex is HttpRequestException or System.Net.WebSockets.WebSocketException or System.Net.Sockets.SocketException or IOException)
    {
      throw new ServerUnreachableException($"The hub at {options.HubUrl} could not be reached: {ex.Message}", ex);
    }

    Guid target;
    if (request.Target is { } explicitTarget)
      target = explicitTarget;
    else
    {
      var query = new AgentQuery(settings.Domain, request.Capability, OnlineOnly: true, Limit: null);
      AgentCard? found = null;
      await foreach (var candidate in session.Client.ListAllAgentsAsync(query, cancellationToken))
        if (candidate.AgentId != session.AgentId && candidate.Capabilities.Any(item => item.Name == request.Capability))
        {
          found = candidate;
          break;
        }

      if (found is null)
      {
        Console.Error.WriteLine($"No online agent offering '{request.Capability}' in domain {settings.Domain}.");
        return ExitCodes.Failed;
      }

      target = found.AgentId;
      writer.WriteLine($"discovered {found.Name} ({target:D}) offering {request.Capability}");
    }

    var handle = await connection.SubmitAsync(target, request.Capability, request.Input, request.Parent, cancellationToken);
    writer.WriteLine($"task {handle.TaskId:D} submitted (status {handle.Status})");
    if (request.Async)
      return ExitCodes.Success;

    TaskOutcome outcome;
    try
    {
      outcome = await handle.WaitAsync(request.Wait, cancellationToken);
    }
    catch (TimeoutException ex)
    {
      Console.Error.WriteLine($"{ex.Message} Use 'aers watch {handle.TaskId:D}' to follow it.");
      return ExitCodes.Failed;
    }

    writer.WriteLine($"status {outcome.Status}");
    if (outcome.Output is { } resultOutput)
      writer.WriteLine(JsonSerializer.Serialize(resultOutput, CliSession.OutputJson));
    if (outcome.Error is { } error)
      writer.WriteLine($"error {error.Code}: {error.Message}{(error.Details is { } details ? " " + details.GetRawText() : string.Empty)}");
    return outcome.Status == "completed" ? ExitCodes.Success : ExitCodes.Failed;
  }

  internal static CallRequest ParseRequest(ConsoleArguments arguments)
  {
    arguments.RequireOnly(
      "base-url", "url", "registration-key", "api-key", "agent-key", "domain",
      "capability", "target", "input", "input-file", "wait", "async", "parent");

    if (arguments.SubArguments.Count > 0)
      throw new ArgumentException("Usage: call --capability c [--target id] [--input '{...}' | --input-file f] [--wait s] [--async] [--parent id]");

    var capability = arguments.Get("capability") ?? throw new ArgumentException("'--capability' is required.");
    var input = ReadInput(arguments);
    var target = arguments.Get("target") is { } targetText
      ? Guid.TryParse(targetText, out var parsedTarget) ? parsedTarget : throw new ArgumentException("'--target' must be a UUID.")
      : (Guid?)null;
    var parent = arguments.Get("parent") is { } parentText
      ? Guid.TryParse(parentText, out var parsedParent) ? parsedParent : throw new ArgumentException("'--parent' must be a UUID.")
      : (Guid?)null;
    var waitSeconds = arguments.GetDouble("wait", 30);
    if (waitSeconds <= 0)
      throw new ArgumentException("'--wait' must be positive.");

    return new CallRequest(capability, input, target, parent, TimeSpan.FromSeconds(waitSeconds), arguments.Has("async"));
  }

  private static JsonElement ReadInput(ConsoleArguments arguments)
  {
    string text;
    if (arguments.Get("input") is { } inline)
      text = inline;
    else if (arguments.Get("input-file") is { } file)
    {
      if (!File.Exists(file))
        throw new ArgumentException($"Input file '{file}' was not found.");
      text = File.ReadAllText(file);
    }
    else
      text = "{}";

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
