using AERS.ReferenceAgents;

namespace AERS.AgentConsole.Demo;

/// <summary>
/// Builds the task tree of one root task from the client-side trace only. Children are ordered by the time of the call, then by
/// capability and task id, so the output is stable. Rejected child calls become leaves without a task; invocations whose parent
/// was not observed are attached to a synthetic root and flagged as orphans.
/// </summary>
internal static class TraceTreeBuilder
{
  public const string OrphanRootCapability = "(unlinked invocations)";

  public static IReadOnlyList<TreeNode> Build(
    Guid rootTaskId,
    string rootCapability,
    string rootStatus,
    string? rootErrorCode,
    IReadOnlyList<InvocationRecord> invocations,
    IReadOnlyList<ChildCallRecord> childCalls)
  {
    var tree = invocations
      .Where(invocation => invocation.RootTaskId == rootTaskId)
      .GroupBy(invocation => invocation.TaskId)
      .Select(group => group.First())
      .ToList();
    var known = tree.Select(invocation => invocation.TaskId).ToHashSet();
    var calls = childCalls.Where(call => known.Contains(call.ParentTaskId)).ToList();
    var callByChild = calls
      .Where(call => call.ChildTaskId is not null)
      .GroupBy(call => call.ChildTaskId!.Value)
      .ToDictionary(group => group.Key, group => group.Last());
    var visited = new HashSet<Guid>();

    TreeNode Node(InvocationRecord invocation, bool orphan)
    {
      visited.Add(invocation.TaskId);
      var (status, errorCode) = invocation.TaskId == rootTaskId
        ? (rootStatus, rootErrorCode)
        : callByChild.TryGetValue(invocation.TaskId, out var observed) ? (observed.Status, observed.ErrorCode) : ("unknown", null);

      var children = new List<(DateTimeOffset At, string Capability, string Key, TreeNode Node)>();
      foreach (var child in tree.Where(candidate => candidate.ParentTaskId == invocation.TaskId && !visited.Contains(candidate.TaskId)).ToList())
        children.Add((child.At, child.Capability, child.TaskId.ToString(), Node(child, false)));

      foreach (var call in calls.Where(candidate => candidate.ParentTaskId == invocation.TaskId))
      {
        if (call.ChildTaskId is null)
          children.Add((call.At, call.Capability, "", new TreeNode(
            null, call.Agent, call.Capability, invocation.Depth + 1, "rejected", call.ErrorCode, true, false, [])));
        else if (!known.Contains(call.ChildTaskId.Value))
          children.Add((call.At, call.Capability, call.ChildTaskId.Value.ToString(), new TreeNode(
            call.ChildTaskId, "(not invoked)", call.Capability, invocation.Depth + 1, call.Status, call.ErrorCode, false, false, [])));
      }

      return new TreeNode(
        invocation.TaskId,
        invocation.Agent,
        invocation.Capability,
        invocation.Depth,
        status,
        errorCode,
        false,
        orphan,
        children.OrderBy(child => child.At).ThenBy(child => child.Capability, StringComparer.Ordinal).ThenBy(child => child.Key, StringComparer.Ordinal)
          .Select(child => child.Node).ToList());
    }

    var rootInvocation = tree.FirstOrDefault(invocation => invocation.TaskId == rootTaskId)
      ?? new InvocationRecord(DateTimeOffset.MinValue, "?", rootTaskId, null, rootTaskId, 0, rootCapability);
    var roots = new List<TreeNode> { Node(rootInvocation, false) };

    var orphanRoots = tree
      .Where(invocation => !visited.Contains(invocation.TaskId) && (invocation.ParentTaskId is null || !known.Contains(invocation.ParentTaskId.Value)))
      .OrderBy(invocation => invocation.At)
      .ThenBy(invocation => invocation.TaskId.ToString(), StringComparer.Ordinal)
      .ToList();
    if (orphanRoots.Count > 0)
    {
      var orphanNodes = orphanRoots.Select(invocation => Node(invocation, true)).ToList();
      roots.Add(new TreeNode(null, "?", OrphanRootCapability, 0, "n/a", null, false, true, orphanNodes));
    }

    return roots;
  }
}
