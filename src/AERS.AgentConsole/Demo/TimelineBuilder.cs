using AERS.ReferenceAgents;

namespace AERS.AgentConsole.Demo;

/// <summary>Merges the invocations and child calls of one root task with the events of the caller into a time-ordered timeline.</summary>
internal static class TimelineBuilder
{
  public static IReadOnlyList<TimelineEntry> Build(
    DateTimeOffset start,
    Guid? rootTaskId,
    IReadOnlyList<InvocationRecord> invocations,
    IReadOnlyList<ChildCallRecord> childCalls,
    IReadOnlyList<TimelineEntry> callerEvents)
  {
    var entries = new List<TimelineEntry>(callerEvents);
    if (rootTaskId is not null)
    {
      var tree = invocations.Where(invocation => invocation.RootTaskId == rootTaskId).ToList();
      var known = tree.Select(invocation => invocation.TaskId).ToHashSet();
      entries.AddRange(tree.Select(invocation => new TimelineEntry(
        Offset(start, invocation.At),
        invocation.Agent,
        $"invoked {Short(invocation.TaskId)} {invocation.Capability} depth={invocation.Depth}",
        invocation.TaskId,
        invocation.Capability,
        invocation.Depth)));
      entries.AddRange(childCalls.Where(call => known.Contains(call.ParentTaskId)).Select(call => new TimelineEntry(
        Offset(start, call.At),
        call.Agent,
        call.ChildTaskId is null
          ? $"child {call.Capability} rejected {call.ErrorCode ?? "UNKNOWN_ERROR"} (no task)"
          : $"child {call.Capability} {call.Status} {Short(call.ChildTaskId.Value)}{(call.ErrorCode is null ? "" : $" {call.ErrorCode}")}",
        call.ChildTaskId,
        call.Capability,
        null)));
    }

    // OrderBy is stable, so entries with the same offset keep the order caller events, invocations, child calls.
    return entries.OrderBy(entry => entry.Ms).ToList();
  }

  public static string Short(Guid id) => id.ToString("N")[..8];

  private static long Offset(DateTimeOffset start, DateTimeOffset at) => Math.Max(0, (long)(at - start).TotalMilliseconds);
}
