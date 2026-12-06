using AERS.AgentClient;

namespace AERS.ReferenceAgents;

/// <summary>One invocation received by a reference agent.</summary>
public sealed record InvocationRecord(
  DateTimeOffset At,
  string Agent,
  Guid TaskId,
  Guid? ParentTaskId,
  Guid RootTaskId,
  int Depth,
  string Capability);

/// <summary>The result of one child submission made by a reference agent.</summary>
public sealed record ChildCallRecord(
  DateTimeOffset At,
  string Agent,
  Guid ParentTaskId,
  string Capability,
  Guid? TargetAgentId,
  Guid? ChildTaskId,
  string Status,
  string? ErrorCode);

/// <summary>
/// Thread-safe client-side trace of what the agents received and submitted.
/// It lives next to the agents, never in the server: AERS only relays.
/// </summary>
public sealed class TraceCollector(TimeProvider? timeProvider = null)
{
  private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
  private readonly object gate = new();
  private readonly List<InvocationRecord> invocations = [];
  private readonly List<ChildCallRecord> childCalls = [];
  private readonly Dictionary<(Guid ParentTaskId, string Capability), Guid?> childTasks = new();

  public IReadOnlyList<InvocationRecord> Invocations
  {
    get
    {
      lock (gate)
        return invocations.ToArray();
    }
  }

  public IReadOnlyList<ChildCallRecord> ChildCalls
  {
    get
    {
      lock (gate)
        return childCalls.ToArray();
    }
  }

  public void RecordInvocation(string agent, TaskInvocation invocation)
  {
    ArgumentNullException.ThrowIfNull(invocation);
    var record = new InvocationRecord(
      clock.GetUtcNow(), agent, invocation.TaskId, invocation.ParentTaskId, invocation.RootTaskId, invocation.Depth, invocation.Capability);
    lock (gate)
      invocations.Add(record);
  }

  public void RecordChildCall(
    string agent,
    Guid parentTaskId,
    string capability,
    Guid? targetAgentId,
    Guid? childTaskId,
    string status,
    string? errorCode)
  {
    var record = new ChildCallRecord(
      clock.GetUtcNow(), agent, parentTaskId, capability, targetAgentId, childTaskId, status, errorCode);
    lock (gate)
      childCalls.Add(record);
  }

  /// <summary>Forgets the child task id of the previous call with the same parent and capability.</summary>
  public void BeginChild(Guid parentTaskId, string capability)
  {
    lock (gate)
      childTasks.Remove((parentTaskId, capability));
  }

  /// <summary>
  /// Published by the child-call implementation once the id of the created child task is known
  /// (<c>null</c> when the child was rejected before a task existed).
  /// </summary>
  public void NoteChildTask(Guid parentTaskId, string capability, Guid? childTaskId)
  {
    lock (gate)
      childTasks[(parentTaskId, capability)] = childTaskId;
  }

  public Guid? FindChildTaskId(Guid parentTaskId, string capability)
  {
    lock (gate)
      return childTasks.TryGetValue((parentTaskId, capability), out var id) ? id : null;
  }
}
