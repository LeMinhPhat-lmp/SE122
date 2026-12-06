using System.Text.Json;
using AERS.AgentClient;
using AERS.AgentClient.Hosting;
using AERS.ReferenceAgents;
using AERS.ReferenceAgents.Hosting;

namespace AERS.DummyAgent.Core.Scenarios;

/// <summary>An agent started by a scenario: its host plus the invocations it received.</summary>
public sealed class ScenarioAgent
{
  private readonly MemoryCredentialStore store;
  private readonly string agentKey;
  private readonly List<TaskInvocation> received;

  internal ScenarioAgent(string name, string domain, AgentHost host, MemoryCredentialStore store, string agentKey, List<TaskInvocation> received)
  {
    Name = name;
    Domain = domain;
    Host = host;
    this.store = store;
    this.agentKey = agentKey;
    this.received = received;
  }

  public string Name { get; }
  public string Domain { get; }
  public AgentHost Host { get; }
  public Guid Id => Host.AgentId;
  public AersAgentConnection Connection => Host.Connection;
  public AersClient Client => Host.Client;

  public IReadOnlyList<TaskInvocation> Received
  {
    get
    {
      lock (received)
        return received.ToArray();
    }
  }

  public async Task<string> ApiKeyAsync() =>
    (await store.LoadAsync(agentKey))?.ApiKey ?? throw new ScenarioFailedException($"No credential is stored for agent {Name}.");
}

/// <summary>
/// The state and helpers of one scenario run: numbered steps, expectations, agents in a unique domain, and cleanup that
/// always runs (also after a failure) when the run is disposed.
/// </summary>
public sealed class ScenarioRun : IAsyncDisposable
{
  private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
  private readonly object gate = new();
  private readonly List<ScenarioStep> steps = [];
  private readonly List<ScenarioAgent> agents = [];
  private readonly List<Func<Task>> cleanups = [];

  public ScenarioRun(ScenarioContext context, string name)
  {
    Context = context;
    Name = name;
    Domain = "s" + Guid.NewGuid().ToString("N")[..8];
  }

  public ScenarioContext Context { get; }
  public string Name { get; }

  /// <summary>The unique domain of this run (<c>s</c> plus 8 hexadecimal characters).</summary>
  public string Domain { get; }

  /// <summary>Cancelled when the scenario time limit is reached or the user cancels.</summary>
  public CancellationToken Cancellation { get; internal set; }

  public IReadOnlyList<ScenarioStep> Steps
  {
    get
    {
      lock (gate)
        return steps.ToArray();
    }
  }

  public static JsonElement Json(object? value) => JsonSerializer.SerializeToElement(value, JsonOptions);

  public static string Short(Guid id) => id.ToString("N")[..8];

  public void Step(string text)
  {
    ScenarioStep step;
    lock (gate)
    {
      step = new ScenarioStep(steps.Count + 1, text, Context.Clock.GetUtcNow());
      steps.Add(step);
    }

    Context.Log($"[{Name}] {step.Number}. {text}");
  }

  public void Expect(bool condition, string expectation)
  {
    if (!condition)
      throw new ScenarioFailedException($"Expectation failed: {expectation}");
  }

  public void AddCleanup(Func<Task> cleanup)
  {
    lock (gate)
      cleanups.Add(cleanup);
  }

  /// <summary>Starts an agent (one capability per handler key, schemas <c>{"type":"object"}</c>) in this run's domain.</summary>
  public async Task<ScenarioAgent> StartAgentAsync(
    string name,
    IReadOnlyDictionary<string, Func<TaskInvocation, Task<InvocationResult>>> handlers,
    string? domain = null,
    TimeSpan? heartbeat = null)
  {
    var agentDomain = domain ?? Domain;
    var schema = Json(new { type = "object" });
    var card = new AgentCardSubmission(
      name, agentDomain, $"Scenario agent '{name}'.", null,
      handlers.Keys.Select(key => new Capability(key, $"Scenario capability '{key}'.", schema, schema)).ToList());

    var received = new List<TaskInvocation>();
    var recording = handlers.ToDictionary(
      pair => pair.Key,
      pair => (Func<TaskInvocation, Task<InvocationResult>>)(invocation =>
      {
        lock (received)
          received.Add(invocation);
        return pair.Value(invocation);
      }),
      StringComparer.Ordinal);

    var store = new MemoryCredentialStore();
    var agentKey = $"{Name}/{agentDomain}/{name}";
    var host = new AgentHost(Options(card, agentKey, store, recording, heartbeat));
    var agent = new ScenarioAgent(name, agentDomain, host, store, agentKey, received);
    lock (gate)
      agents.Add(agent);
    await host.StartAsync(Cancellation);
    Step($"agent {name} registered ({Short(agent.Id)}) in domain {agentDomain}");
    return agent;
  }

  /// <summary>Hosts a reference agent in this run's domain (or the given one) with the shared trace.</summary>
  public async Task<ScenarioAgent> StartReferenceAgentAsync(IReferenceAgent reference, TraceCollector? trace, string? domain = null)
  {
    var agentDomain = domain ?? Domain;
    var card = reference.Card with { Domain = agentDomain };
    var store = new MemoryCredentialStore();
    var agentKey = $"{Name}/{agentDomain}/{reference.Key}";
    var host = ReferenceAgentHost.Create(
      reference,
      Options(card, agentKey, store, new Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>>(), null),
      trace);
    var agent = new ScenarioAgent(reference.Key, agentDomain, host, store, agentKey, []);
    lock (gate)
      agents.Add(agent);
    await host.StartAsync(Cancellation);
    Step($"reference agent {reference.Card.Name} registered ({Short(agent.Id)}) in domain {agentDomain}");
    return agent;
  }

  public async Task<TaskHandle> SubmitAsync(ScenarioAgent caller, Guid target, string capability, object? input = null, Guid? parent = null) =>
    await caller.Connection.SubmitAsync(target, capability, Json(input ?? new { }), parent, Cancellation);

  /// <summary>Submits a task that must be rejected at creation with exactly the given code; returns the rejection.</summary>
  public async Task<AersApiException> ExpectRejectionAsync(
    ScenarioAgent caller, Guid target, string capability, string code, object? input = null, Guid? parent = null)
  {
    try
    {
      var handle = await SubmitAsync(caller, target, capability, input, parent);
      throw new ScenarioFailedException($"Expectation failed: the task should have been rejected with {code}, but task {Short(handle.TaskId)} was accepted.");
    }
    catch (AersApiException ex)
    {
      Expect(ex.Code == code, $"rejection code {code} (was {ex.Code})");
      return ex;
    }
  }

  public async Task<TaskOutcome> AwaitAsync(TaskHandle handle, TimeSpan timeout, string what)
  {
    try
    {
      return await handle.WaitAsync(timeout, Cancellation);
    }
    catch (TimeoutException)
    {
      throw new ScenarioFailedException($"Expectation failed: no result of {what} within {timeout.TotalSeconds:0} s.");
    }
  }

  /// <summary>Polls <c>GET /tasks/{id}</c> through the connection of an agent that may read the task.</summary>
  public async Task<TaskQueryResult> WaitForTaskAsync(
    AersAgentConnection reader, Guid taskId, Func<TaskQueryResult, bool> done, TimeSpan timeout, string what)
  {
    var deadline = Context.Clock.GetUtcNow() + timeout;
    while (true)
    {
      var query = await reader.GetTaskAsync(taskId, Cancellation);
      if (done(query))
        return query;
      if (Context.Clock.GetUtcNow() >= deadline)
        throw new ScenarioFailedException($"Expectation failed: {what} did not happen within {timeout.TotalSeconds:0} s (task {Short(taskId)} is {query.Status}).");
      await Task.Delay(200, Cancellation);
    }
  }

  /// <summary>Reads a task through the first of the given agents that is its caller or target.</summary>
  public async Task<TaskQueryResult> ReadTaskAsync(IEnumerable<ScenarioAgent> readers, Guid taskId)
  {
    foreach (var reader in readers)
    {
      try
      {
        return await reader.Connection.GetTaskAsync(taskId, Cancellation);
      }
      catch (AersApiException ex) when (ex.Code == "TASK_ACCESS_FORBIDDEN")
      {
        // Not a participant of this task: try the next agent.
      }
    }

    throw new ScenarioFailedException($"Expectation failed: no scenario agent may read task {Short(taskId)}.");
  }

  public JsonElement Detail(JsonElement? details, string member, string what)
  {
    if (details is not { ValueKind: JsonValueKind.Object } root || !root.TryGetProperty(member, out var value))
      throw new ScenarioFailedException($"Expectation failed: {what} has a details member '{member}'.");
    return value;
  }

  public async ValueTask DisposeAsync()
  {
    List<Func<Task>> pending;
    List<ScenarioAgent> started;
    lock (gate)
    {
      pending = [.. cleanups];
      started = [.. agents];
    }

    foreach (var cleanup in Enumerable.Reverse(pending))
      await RunCleanupAsync(cleanup);
    foreach (var agent in Enumerable.Reverse(started))
    {
      await RunCleanupAsync(() => agent.Host.StopAsync(CancellationToken.None));
      await RunCleanupAsync(() => agent.Host.DisposeAsync().AsTask());
    }
  }

  private async Task RunCleanupAsync(Func<Task> cleanup)
  {
    try
    {
      await cleanup();
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      Context.Log($"[{Name}] cleanup warning: {ex.GetType().Name}: {ex.Message}");
    }
  }

  private AgentHostOptions Options(
    AgentCardSubmission card,
    string agentKey,
    ICredentialStore store,
    IReadOnlyDictionary<string, Func<TaskInvocation, Task<InvocationResult>>> handlers,
    TimeSpan? heartbeat) => new()
  {
    BaseUrl = Context.BaseUrl,
    RegistrationKey = Context.RegistrationKey,
    AgentKey = agentKey,
    Card = card,
    Handlers = handlers,
    CredentialStore = store,
    HeartbeatInterval = heartbeat ?? TimeSpan.FromSeconds(5),
    DeregisterOnStop = true,
    DrainSeconds = 1,
    HttpClient = Context.Http,
    TransportFactory = Context.TransportFactory,
    TimeProvider = Context.Clock
  };
}
