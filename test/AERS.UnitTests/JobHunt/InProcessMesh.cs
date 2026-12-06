using System.Text.Json;
using AERS.AgentClient;
using AERS.ReferenceAgents;

namespace AERS.UnitTests.JobHunt;

public sealed record MeshCall(Guid Target, string Capability, JsonElement Input, Guid ParentTaskId, TaskOutcome Outcome);

/// <summary>
/// Runs reference agents in one process and emulates the parts of AERS that matter to them:
/// ancestor chains (cycle rejection), depth limit and child task ids. No server, no network.
/// </summary>
public sealed class InProcessMesh
{
  private readonly object gate = new();
  private readonly Dictionary<string, (Guid Id, Func<TaskInvocation, Task<InvocationResult>> Handler)> byCapability =
    new(StringComparer.Ordinal);
  private readonly Dictionary<Guid, (Guid Target, Guid Root, int Depth, List<Guid> Chain)> tasks = new();
  private readonly List<MeshCall> calls = [];

  public Guid CallerId { get; } = Guid.NewGuid();
  public TraceCollector Trace { get; } = new();
  public int MaxDepth { get; set; } = 5;

  /// <summary>Optionally answers a child call instead of running the real handler (null = run the real handler).</summary>
  public Func<string, JsonElement, Task<TaskOutcome?>>? Intercept { get; set; }

  public IReadOnlyList<MeshCall> Calls
  {
    get
    {
      lock (gate)
        return calls.ToArray();
    }
  }

  public InProcessMesh(params IReferenceAgent[] agents)
  {
    foreach (var agent in agents)
      Add(agent);
  }

  public Guid Add(IReferenceAgent agent)
  {
    var context = new AgentCallContext(CallChildAsync, FindAgentAsync, Trace);
    var id = Guid.NewGuid();
    lock (gate)
      byCapability[agent.Card.Capabilities[0].Name] = (id, agent.CreateHandler(context));
    return id;
  }

  public void Remove(string capability)
  {
    lock (gate)
      byCapability.Remove(capability);
  }

  public Task<InvocationResult> InvokeRootAsync(string capability, string inputJson) =>
    InvokeRootAsync(capability, Parse(inputJson));

  public Task<InvocationResult> InvokeRootAsync(string capability, JsonElement input)
  {
    (Guid Id, Func<TaskInvocation, Task<InvocationResult>> Handler) entry;
    var taskId = Guid.NewGuid();
    lock (gate)
    {
      entry = byCapability[capability];
      tasks[taskId] = (entry.Id, taskId, 0, new List<Guid> { CallerId });
    }

    return entry.Handler(new TaskInvocation(taskId, taskId, null, 0, capability, input, null));
  }

  public static JsonElement Parse(string json)
  {
    using var document = JsonDocument.Parse(json);
    return document.RootElement.Clone();
  }

  private Task<Guid?> FindAgentAsync(string capability, CancellationToken cancellationToken)
  {
    lock (gate)
      return Task.FromResult<Guid?>(byCapability.TryGetValue(capability, out var entry) ? entry.Id : null);
  }

  private async Task<TaskOutcome> CallChildAsync(
    Guid targetAgentId, string capability, JsonElement input, Guid parentTaskId, CancellationToken cancellationToken)
  {
    TaskOutcome outcome;
    Guid? childTaskId = null;
    Func<TaskInvocation, Task<InvocationResult>>? handler = null;
    TaskInvocation? invocation = null;
    var intercepted = Intercept is null ? null : await Intercept(capability, input);

    lock (gate)
    {
      var parent = tasks[parentTaskId];
      var chain = new List<Guid>(parent.Chain) { parent.Target };
      var depth = parent.Depth + 1;
      var entry = byCapability.Values.FirstOrDefault(candidate => candidate.Id == targetAgentId);
      if (intercepted is not null)
        outcome = intercepted;
      else if (entry.Handler is null)
        outcome = Failure("AGENT_NOT_FOUND");
      else if (chain.Contains(targetAgentId))
        outcome = Failure("CYCLE_DETECTED");
      else if (depth > MaxDepth)
        outcome = Failure("DEPTH_EXCEEDED");
      else
      {
        childTaskId = Guid.NewGuid();
        tasks[childTaskId.Value] = (targetAgentId, parent.Root, depth, chain);
        handler = entry.Handler;
        invocation = new TaskInvocation(childTaskId.Value, parent.Root, parentTaskId, depth, capability, input, null);
        outcome = new TaskOutcome("working", null, null);
      }
    }

    Trace.NoteChildTask(parentTaskId, capability, childTaskId);
    if (handler is not null && invocation is not null)
    {
      var result = await handler(invocation);
      outcome = new TaskOutcome(result.Status, result.Output, result.Error);
    }

    lock (gate)
      calls.Add(new MeshCall(targetAgentId, capability, input, parentTaskId, outcome));
    return outcome;
  }

  private static TaskOutcome Failure(string code) => new("failed", null, new TaskError(code, code));
}
