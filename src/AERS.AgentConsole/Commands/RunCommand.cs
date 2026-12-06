using System.Text.Json;
using AERS.AgentClient;
using AERS.AgentClient.Hosting;
using AERS.AgentConsole.Cli;
using AERS.DummyAgent.Core.Behaviors;
using AERS.DummyAgent.Core.Hosting;
using AERS.ReferenceAgents;
using AERS.ReferenceAgents.Hosting;
using Microsoft.Extensions.Logging;

namespace AERS.AgentConsole.Commands;

/// <summary>
/// <c>aers run &lt;agent|file.json&gt;</c>: hosts a JobHunt reference agent by short name, or a card file whose capabilities are
/// answered by dummy behaviors. The identity is resumed from ./.aers-agents; Ctrl+C stops gracefully and does not deregister
/// unless --deregister-on-stop is given.
/// </summary>
internal static class RunCommand
{
  private static readonly JsonSerializerOptions CardJson = new(JsonSerializerDefaults.Web);

  public static async Task<int> RunAsync(ConsoleArguments arguments, ConsoleSettings settings, CancellationToken cancellationToken)
  {
    var (options, reference) = BuildOptions(arguments, settings);
    var loggerFactory = new ConsoleLoggerFactory(arguments.Has("verbose") ? LogLevel.Debug : LogLevel.Information);
    var card = options.Card;

    var host = reference is not null
      ? ReferenceAgentHost.Create(reference, options, loggerFactory: loggerFactory)
      : DummyAgentHosting.Create(options, Bind(card, arguments), TimeSpan.FromSeconds(arguments.GetDouble("timeout", 30)), loggerFactory);
    await using var _ = host;

    try
    {
      await host.StartAsync(cancellationToken);
    }
    catch (Exception ex) when (ex is HttpRequestException or System.Net.WebSockets.WebSocketException or System.Net.Sockets.SocketException or IOException)
    {
      throw new ServerUnreachableException($"The server at {settings.BaseUrl} could not be reached: {ex.Message}", ex);
    }

    Console.WriteLine($"[{card.Name}] running in domain {card.Domain}; press Ctrl+C to stop");
    await Task.WhenAny(host.Running, Task.Delay(Timeout.Infinite, cancellationToken));
    await host.StopAsync();
    Console.WriteLine($"[{card.Name}] stopped: {host.StopReason}");
    return host.StopReason == "stopped" ? ExitCodes.Success : ExitCodes.Failed;
  }

  internal static (AgentHostOptions Options, IReferenceAgent? Reference) BuildOptions(ConsoleArguments arguments, ConsoleSettings settings)
  {
    arguments.RequireOnly(
      "base-url", "url", "registration-key", "api-key", "name", "domain", "agent-key",
      "capability-behavior", "heartbeat", "deregister-on-stop", "drain", "timeout",
      "delay-ms", "reconnect-after-ms", "answer-after-reconnect", "next-agent-id", "next-capability", "verbose");

    if (arguments.SubArguments.Count != 1)
      throw new ArgumentException($"Usage: run <{string.Join('|', ReferenceAgentCatalog.All.Keys)}|file.json> [--name n] [--domain d] [--agent-key k] [--capability-behavior b] [--verbose]");

    var source = arguments.SubArguments[0];
    IReferenceAgent? reference = ReferenceAgentCatalog.All.TryGetValue(source, out var create) ? create() : null;
    var card = reference is not null ? reference.Card : ReadCard(source);
    card = card with
    {
      Name = arguments.Get("name") ?? card.Name,
      Domain = arguments.Get("domain") ?? card.Domain
    };

    var agentKey = arguments.Get("agent-key") ?? $"{card.Domain}/{card.Name}";
    var options = new AgentHostOptions
    {
      BaseUrl = settings.BaseUrl,
      RegistrationKey = settings.RequireRegistrationKey(),
      AgentKey = agentKey,
      Card = card,
      Handlers = new Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>>(),
      HeartbeatInterval = TimeSpan.FromSeconds(arguments.GetDouble("heartbeat", 15)),
      DeregisterOnStop = arguments.Has("deregister-on-stop"),
      DrainSeconds = arguments.GetInt("drain", 10),
      InvocationObserver = arguments.Has("verbose") ? (invocation, result) => PrintPayloads(card.Name, invocation, result) : null
    };
    return (options, reference);
  }

  private static AgentCardSubmission ReadCard(string path)
  {
    if (!File.Exists(path))
      throw new ArgumentException($"'{path}' is neither a reference agent ({string.Join(", ", ReferenceAgentCatalog.All.Keys)}) nor a card file.");

    using var document = JsonDocument.Parse(File.ReadAllText(path));
    var root = document.RootElement;
    var card = root.TryGetProperty("agentCard", out var wrapped) ? wrapped : root;
    return card.Deserialize<AgentCardSubmission>(CardJson)
      ?? throw new ArgumentException($"'{path}' does not contain an agent card.");
  }

  /// <summary>
  /// <c>--capability-behavior echo</c> applies one behavior to every capability; <c>cap=behavior,cap2=behavior</c> maps each
  /// capability. Capabilities without a mapping answer with <c>echo</c>.
  /// </summary>
  private static List<DummyCapabilityBinding> Bind(AgentCardSubmission card, ConsoleArguments arguments)
  {
    var spec = arguments.Get("capability-behavior") ?? "echo";
    var mapping = new Dictionary<string, string>(StringComparer.Ordinal);
    var fallback = "echo";
    foreach (var part in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
      var pair = part.Split('=', 2);
      if (pair.Length == 2)
        mapping[pair[0]] = pair[1];
      else
        fallback = pair[0];
    }

    var next = arguments.Get("next-agent-id") is { } text
      ? Guid.TryParse(text, out var parsed) ? parsed : throw new ArgumentException("'--next-agent-id' must be a UUID.")
      : (Guid?)null;
    return card.Capabilities.Select(capability => new DummyCapabilityBinding(
      capability.Name,
      new DummyBehaviorOptions(
        mapping.GetValueOrDefault(capability.Name, fallback),
        DelayMilliseconds: arguments.GetInt("delay-ms", 0),
        ReconnectAfterMilliseconds: arguments.GetInt("reconnect-after-ms", 0),
        AnswerAfterReconnect: arguments.Has("answer-after-reconnect"),
        NextAgentId: next,
        NextCapability: arguments.Get("next-capability") ?? "echo"))).ToList();
  }

  // Client-side demo output only: the agent prints its own input and output, never a server secret.
  private static void PrintPayloads(string agent, TaskInvocation invocation, InvocationResult result)
  {
    Console.WriteLine($"[{agent}] (verbose) input  {invocation.Input.GetRawText()}");
    Console.WriteLine($"[{agent}] (verbose) output {result.Output?.GetRawText() ?? "null"}{(result.Error is null ? string.Empty : $" error {result.Error.Code}")}");
  }
}
