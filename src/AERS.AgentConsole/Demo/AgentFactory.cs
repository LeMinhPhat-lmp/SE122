using System.Text.Json;
using AERS.AgentClient;
using AERS.AgentClient.Hosting;
using AERS.DummyAgent.Core.Behaviors;
using AERS.ReferenceAgents;

namespace AERS.AgentConsole.Demo;

/// <summary>One agent hosted in this process, with the name used in the trace.</summary>
internal sealed class HostedAgent(string name, AgentHost host, AgentFactory owner) : IAsyncDisposable
{
  public string Name { get; } = name;

  public AgentHost Host { get; } = host;

  public Guid AgentId => Host.AgentId;

  public async ValueTask DisposeAsync()
  {
    owner.Forget(this);
    await Host.DisposeAsync();
  }
}

/// <summary>Disposes the agents of one act (or of the JobHunt cast) in reverse order of creation, so every act cleans up after itself.</summary>
internal sealed class AgentSet : IAsyncDisposable
{
  private readonly List<HostedAgent> agents = [];

  public IReadOnlyList<HostedAgent> Agents => agents;

  public HostedAgent Add(HostedAgent agent)
  {
    agents.Add(agent);
    return agent;
  }

  public async ValueTask DisposeAsync()
  {
    for (var index = agents.Count - 1; index >= 0; index--)
      await agents[index].DisposeAsync();
    agents.Clear();
  }
}

/// <summary>
/// Hosts demo agents through <see cref="AgentHost"/>. Every agent gets its own credential (kept in memory only) and, for reference
/// agents, a call context whose child calls go through the agent's own hub connection and are published to the shared trace.
/// </summary>
internal sealed class AgentFactory(DemoEnvironment environment, TraceCollector trace)
{
  private static readonly TimeSpan ChildWait = TimeSpan.FromSeconds(60);
  private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

  private readonly List<HostedAgent> live = [];
  private readonly InMemoryCredentialStore credentials = new();

  /// <summary>Hosts one of the four JobHunt reference agents in <paramref name="domain"/>.</summary>
  public async Task<HostedAgent> StartReferenceAsync(IReferenceAgent agent, string domain, CancellationToken cancellationToken)
  {
    var box = new HostBox();
    var context = new AgentCallContext(
      (target, capability, input, parentTaskId, token) => CallChildAsync(box, target, capability, input, parentTaskId, token),
      (capability, token) => FindByCapabilityAsync(box, domain, capability, token),
      trace);
    var card = agent.Card with { Domain = domain };
    var handlers = new Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>>
    {
      [card.Capabilities[0].Name] = agent.CreateHandler(context)
    };
    return await StartAsync(box, card.Name, card, handlers, cancellationToken);
  }

  /// <summary>Hosts a Dummy agent whose capability is the behavior name. A <c>chain</c> behavior calls <c>NextAgentId</c>.</summary>
  public async Task<HostedAgent> StartDummyAsync(string name, string domain, DummyBehaviorOptions behavior, CancellationToken cancellationToken)
  {
    var box = new HostBox();
    Func<TaskInvocation, CancellationToken, Task<InvocationResult>>? childCall = behavior.NextAgentId is { } next
      ? (child, token) => DummyChildCallAsync(box, name, next, child, token)
      : null;
    var inner = DummyCatalog.Create(behavior, disconnect: token => box.Host!.Connection.StopAsync(token), childCall: childCall);
    var handlers = new Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>>
    {
      [behavior.Name] = invocation =>
      {
        trace.RecordInvocation(name, invocation);
        return inner(invocation);
      }
    };
    return await StartAsync(box, name, DummyCard(name, domain, behavior.Name), handlers, cancellationToken);
  }

  /// <summary>Hosts the agent that submits the root tasks of an act. It serves no capability of its own.</summary>
  public Task<HostedAgent> StartCallerAsync(string domain, CancellationToken cancellationToken) =>
    StartAsync(new HostBox(), "caller", DummyCard("caller", domain, "caller"), new Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>>(), cancellationToken);

  /// <summary>
  /// Reads a task through the client of any hosted agent that takes part in it (the server allows only the caller and the target).
  /// Returns null when none of them may read it.
  /// </summary>
  public async Task<TaskQueryResult?> ReadTaskAsync(Guid taskId, CancellationToken cancellationToken)
  {
    foreach (var agent in live.ToArray())
    {
      try
      {
        return await agent.Host.Client.GetTaskAsync(taskId, cancellationToken);
      }
      catch (AersApiException ex) when (ex.StatusCode is 401 or 403 or 404)
      {
        // This agent does not take part in the task (or was deregistered meanwhile); try the next one.
      }
    }

    return null;
  }

  internal void Forget(HostedAgent agent) => live.Remove(agent);

  private async Task<HostedAgent> StartAsync(
    HostBox box,
    string name,
    AgentCardSubmission card,
    IReadOnlyDictionary<string, Func<TaskInvocation, Task<InvocationResult>>> handlers,
    CancellationToken cancellationToken)
  {
    var host = new AgentHost(new AgentHostOptions
    {
      BaseUrl = environment.BaseUrl,
      RegistrationKey = environment.RegistrationKey,
      Card = card,
      CredentialStore = credentials,
      AgentKey = $"{card.Domain}/{name}",
      Handlers = handlers,
      HeartbeatInterval = environment.HeartbeatInterval,
      DeregisterOnStop = true,
      DrainSeconds = 2,
      HttpClient = environment.HttpClient,
      TransportFactory = environment.TransportFactory
    });
    box.Host = host;
    await host.StartAsync(cancellationToken);
    var hosted = new HostedAgent(name, host, this);
    live.Add(hosted);
    return hosted;
  }

  private async Task<TaskOutcome> CallChildAsync(
    HostBox box, Guid target, string capability, JsonElement input, Guid parentTaskId, CancellationToken cancellationToken)
  {
    TaskHandle handle;
    try
    {
      handle = await box.Host!.Connection.SubmitAsync(target, capability, input, parentTaskId, cancellationToken);
    }
    catch (AersApiException ex)
    {
      trace.NoteChildTask(parentTaskId, capability, null);
      return new TaskOutcome("failed", null, new TaskError(ex.Code, ex.Message, ex.Details));
    }

    trace.NoteChildTask(parentTaskId, capability, handle.TaskId);
    return await handle.WaitAsync(ChildWait, cancellationToken);
  }

  private async Task<Guid?> FindByCapabilityAsync(HostBox box, string domain, string capability, CancellationToken cancellationToken)
  {
    var self = box.Host!.AgentId;
    await foreach (var candidate in box.Host.Client.ListAllAgentsAsync(new AgentQuery(domain, capability, true, null), cancellationToken))
    {
      if (candidate.AgentId != self && candidate.Capabilities.Any(item => item.Name == capability))
        return candidate.AgentId;
    }

    return null;
  }

  private async Task<InvocationResult> DummyChildCallAsync(
    HostBox box, string name, Guid next, TaskInvocation child, CancellationToken cancellationToken)
  {
    var parentTaskId = child.ParentTaskId!.Value;
    TaskHandle handle;
    try
    {
      handle = await box.Host!.Connection.SubmitAsync(next, child.Capability, child.Input, parentTaskId, cancellationToken);
    }
    catch (AersApiException ex)
    {
      trace.RecordChildCall(name, parentTaskId, child.Capability, next, null, "failed", ex.Code);
      return new InvocationResult("failed", null, new TaskError(ex.Code, ex.Message, ex.Details));
    }

    var outcome = await handle.WaitAsync(ChildWait, cancellationToken);
    trace.RecordChildCall(name, parentTaskId, child.Capability, next, handle.TaskId, outcome.Status, outcome.Error?.Code);
    return new InvocationResult(outcome.Status, outcome.Output, outcome.Error);
  }

  private static AgentCardSubmission DummyCard(string name, string domain, string capability)
  {
    var schema = JsonSerializer.SerializeToElement(new { type = "object" }, Json);
    return new AgentCardSubmission(
      name, domain, "Agent of the recursive demo.", null, [new Capability(capability, $"Demo capability '{capability}'.", schema, schema)]);
  }

  /// <summary>Lets a call context refer to the host that is created after the context.</summary>
  private sealed class HostBox
  {
    public AgentHost? Host { get; set; }
  }

  private sealed class InMemoryCredentialStore : ICredentialStore
  {
    private readonly Dictionary<string, StoredCredential> items = new(StringComparer.Ordinal);

    public Task<StoredCredential?> LoadAsync(string agentKey, CancellationToken cancellationToken = default)
    {
      lock (items)
        return Task.FromResult(items.GetValueOrDefault(agentKey));
    }

    public Task SaveAsync(string agentKey, StoredCredential credential, CancellationToken cancellationToken = default)
    {
      lock (items)
        items[agentKey] = credential;
      return Task.CompletedTask;
    }

    public Task DeleteAsync(string agentKey, CancellationToken cancellationToken = default)
    {
      lock (items)
        items.Remove(agentKey);
      return Task.CompletedTask;
    }
  }
}
