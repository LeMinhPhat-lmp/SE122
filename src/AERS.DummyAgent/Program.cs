using System.Text.Json;
using AERS.AgentClient;
using AERS.DummyAgent;
using AERS.AgentClient.Hosting;
using AERS.DummyAgent.Core.Behaviors;
using AERS.DummyAgent.Core.Hosting;
using AERS.DummyAgent.Core.Scenarios;
using Microsoft.Extensions.Configuration;

var configuration = new ConfigurationBuilder()
  .SetBasePath(AppContext.BaseDirectory)
  .AddJsonFile("appsettings.json", optional: true)
  .AddEnvironmentVariables()
  .Build();

try
{
  var command = CommandLine.Parse(args);
  var baseUrl = new Uri(configuration["Aers:BaseUrl"]
    ?? throw new InvalidOperationException("Aers:BaseUrl is required."));
  var registrationKey = configuration["Aers:RegistrationKey"];
  if (command.Command == "scenario")
    return await RunScenarioAsync(baseUrl, registrationKey, command);
  return command.Command switch
  {
    "serve" or "provider" => await ServeAsync(baseUrl, registrationKey, command),
    "call" or "consumer" => await CallAsync(baseUrl, registrationKey, command),
    "inspect" => await InspectAsync(baseUrl, command),
    _ => throw new ArgumentException($"Unknown command '{command.Command}'.")
  };
}
catch (AersApiException ex)
{
  Console.Error.WriteLine($"{ex.StatusCode} {ex.Code}: {ex.Message}");
  return 1;
}
catch (OperationCanceledException)
{
  return 0;
}
catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or TimeoutException)
{
  Console.Error.WriteLine(ex.Message);
  return 2;
}

static async Task<int> ServeAsync(Uri baseUrl, string? registrationKey, CommandLine command)
{
  var behaviorNames = (command.Get("capability") ?? "echo,analyze_cv")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
  var nextAgentId = command.Get("next-agent-id") is { } nextText ? Guid.Parse(nextText) : (Guid?)null;
  var childWait = TimeSpan.FromSeconds(command.GetDouble("timeout", 30));
  var bindings = behaviorNames.Select(behaviorName => new DummyCapabilityBinding(behaviorName, new DummyBehaviorOptions(
    behaviorName,
    DelayMilliseconds: command.GetInt("delay-ms", 0),
    ReconnectAfterMilliseconds: command.GetInt("reconnect-after-ms", 0),
    AnswerAfterReconnect: command.Has("answer-after-reconnect"),
    NextAgentId: nextAgentId,
    NextCapability: command.Get("next-capability") ?? "echo"))).ToList();

  var name = command.Get("name") ?? "Dummy Agent";
  var domain = command.Get("domain") ?? "jobhunt";
  var card = new AgentCardSubmission(
    name,
    domain,
    "AERS dummy agent.",
    null,
    behaviorNames.Select(CreateCapability).ToList());
  var options = new AgentHostOptions
  {
    BaseUrl = baseUrl,
    RegistrationKey = registrationKey ?? string.Empty,
    AgentKey = $"{domain}/{name}",
    Card = card,
    Handlers = new Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>>(),
    DeregisterOnStop = true
  };

  // Fails fast on unknown or incomplete behaviors (DummyCatalog.Create throws) before anything is registered.
  await using var host = DummyAgentHosting.Create(options, bindings, childWait, new ConsoleLoggerFactory());
  using var cancellation = new CancellationTokenSource();
  ConsoleCancelEventHandler handler = (_, eventArgs) =>
  {
    eventArgs.Cancel = true;
    cancellation.Cancel();
  };
  Console.CancelKeyPress += handler;
  try
  {
    await host.StartAsync(cancellation.Token);
    Console.WriteLine($"agent registered: {card.Name} (domain {card.Domain}) id={host.AgentId}");
    Console.WriteLine("hub connected");
    await Task.WhenAny(host.Running, Task.Delay(Timeout.Infinite, cancellation.Token));
  }
  catch (OperationCanceledException)
  {
    // Ctrl-C while starting or waiting.
  }
  finally
  {
    Console.CancelKeyPress -= handler;
    await host.StopAsync();
    Console.WriteLine("agent deregistered.");
  }

  return 0;
}

static async Task<int> CallAsync(Uri baseUrl, string? registrationKey, CommandLine command)
{
  var capability = command.Get("capability")
    ?? throw new ArgumentException("'--capability' is required for call.");
  var domain = command.Get("domain") ?? "jobhunt";

  using var http = new HttpClient { BaseAddress = baseUrl };
  var client = new AersClient(http, new AersClientOptions { BaseUrl = baseUrl, RegistrationKey = registrationKey });
  var registration = await client.RegisterAsync(
    new AgentCardSubmission("Temporary Consumer", domain, "AERS dummy consumer.", null, [CreateCapability("consume")]));
  await using var connection = new AersAgentConnection(http, new AersAgentConnectionOptions
  {
    HubUrl = new Uri(baseUrl, "hubs/agent"),
    ApiKey = registration.ApiKey
  });
  try
  {
    await connection.StartAsync();
    int? limit = command.Has("page-size") ? command.GetInt("page-size", 50) : null;
    var query = new AgentQuery(command.Get("query-domain") ?? domain, capability, command.Has("online-only"), limit);
    AgentCard? target = null;
    await foreach (var candidate in client.ListAllAgentsAsync(query))
    {
      if (candidate.AgentId != registration.AgentId && candidate.Capabilities.Any(item => item.Name == capability))
      {
        target = candidate;
        break;
      }
    }
    if (target is null)
      throw new InvalidOperationException($"No agent offering '{capability}' was found.");
    Console.WriteLine($"call: discovered Agent {target.AgentId} offering {capability} in domain {query.Domain}");

    using var inputDocument = JsonDocument.Parse(command.Get("input") ?? "{}");
    var parent = command.Get("parent-task-id") is { } parentText ? Guid.Parse(parentText) : (Guid?)null;
    var handle = await connection.SubmitAsync(target.AgentId, capability, inputDocument.RootElement.Clone(), parent);
    Console.WriteLine($"call: task={handle.TaskId} submitted (status {handle.Status})");
    var outcome = await handle.WaitAsync(TimeSpan.FromSeconds(command.GetDouble("timeout", 10)));
    Console.WriteLine($"call: task={handle.TaskId} status={outcome.Status} output={outcome.Output?.GetRawText() ?? "null"}");
    if (outcome.Error is not null)
      Console.WriteLine($"call: task={handle.TaskId} code={outcome.Error.Code} message={outcome.Error.Message}");
    return outcome.Status == "completed" ? 0 : 1;
  }
  finally
  {
    await client.DeregisterAsync(registration.AgentId);
  }
}

static async Task<int> InspectAsync(Uri baseUrl, CommandLine command)
{
  if (!Guid.TryParse(command.Get("task-id"), out var taskId))
    throw new ArgumentException("'--task-id' must be a valid task id.");
  var apiKey = Environment.GetEnvironmentVariable(command.Get("api-key-env") ?? "AERS_API_KEY")
    ?? throw new InvalidOperationException("The API key environment variable is not set.");
  using var http = new HttpClient();
  var client = new AersClient(http, new AersClientOptions { BaseUrl = baseUrl, ApiKey = apiKey });
  var task = await client.GetTaskAsync(taskId);
  Console.WriteLine(JsonSerializer.Serialize(task, new JsonSerializerOptions { WriteIndented = true }));
  return 0;
}

static async Task<int> RunScenarioAsync(Uri baseUrl, string? registrationKey, CommandLine command)
{
  if (string.IsNullOrWhiteSpace(registrationKey))
    throw new InvalidOperationException("Aers:RegistrationKey is required to run scenarios.");
  var name = command.Positional.Count == 1
    ? command.Positional[0]
    : command.Get("name") ?? throw new ArgumentException("Usage: scenario <name|list|all|multi> [--agents n --tasks n --instances n].");

  using var http = new HttpClient { BaseAddress = baseUrl };
  var composeOptions = AERS.DummyAgent.Core.Chaos.DockerComposeChaosOptions.FromEnvironment();
  var auditProbe = await AERS.DummyAgent.Core.Chaos.DockerComposeAuditProbe.TryCreateAsync(composeOptions);
  var context = new ScenarioContext
  {
    BaseUrl = baseUrl,
    RegistrationKey = registrationKey,
    Http = http,
    Log = Console.WriteLine,
    Chaos = new AERS.DummyAgent.Core.Chaos.DockerComposeChaos(composeOptions),
    AuditProbe = auditProbe,
    Parameters = new[] { "agents", "tasks", "instances" }
      .Select(key => (Key: key, Value: command.Get(key)))
      .Where(item => item.Value is not null)
      .ToDictionary(item => item.Key, item => item.Value!)
  };
  using var cancellation = new CancellationTokenSource();
  Console.CancelKeyPress += (_, eventArgs) =>
  {
    eventArgs.Cancel = true;
    cancellation.Cancel();
  };
  return await ScenarioCli.RunAsync([name], context, Console.Out, cancellation.Token);
}

static Capability CreateCapability(string name)
{
  using var schema = JsonDocument.Parse("""{"type":"object"}""");
  return new Capability(name, $"Dummy capability '{name}'.", schema.RootElement.Clone(), schema.RootElement.Clone());
}
