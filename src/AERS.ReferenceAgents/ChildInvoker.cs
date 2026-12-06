using System.Collections.Concurrent;
using System.Text.Json;
using AERS.AgentClient;

namespace AERS.ReferenceAgents;

/// <summary>
/// Calls child tasks by capability: discovery through the host delegate (cached for the life of the invoker,
/// refreshed after a stale-target failure), conversion of every failure mode into a failed outcome, and trace recording.
/// It never throws for a failed child, so parallel calls can always be awaited together.
/// </summary>
internal sealed class ChildInvoker(string agentKey, AgentCallContext context)
{
  private readonly ConcurrentDictionary<string, Guid> agents = new(StringComparer.Ordinal);

  public async Task<ChildResult> CallAsync(TaskInvocation parent, string capability, object input)
  {
    var element = JsonSerializer.SerializeToElement(input, AgentResults.Json);
    var target = await LookupAsync(capability, refresh: false);
    var result = target is null
      ? new ChildResult(Failed("CAPABILITY_NOT_FOUND", $"No online agent offers '{capability}'."), null)
      : await InvokeAsync(parent, target.Value, capability, element);

    if (target is not null && result.Failed && result.ErrorCode is "AGENT_NOT_FOUND" or "TARGET_UNAVAILABLE")
    {
      var refreshed = await LookupAsync(capability, refresh: true);
      if (refreshed is not null && refreshed != target)
      {
        target = refreshed;
        result = await InvokeAsync(parent, refreshed.Value, capability, element);
      }
    }

    context.Trace?.RecordChildCall(
      agentKey,
      parent.TaskId,
      capability,
      target,
      result.TaskId,
      result.Outcome.Status,
      result.Outcome.Error?.Code);
    return result;
  }

  private async Task<Guid?> LookupAsync(string capability, bool refresh)
  {
    if (refresh)
      agents.TryRemove(capability, out _);
    else if (agents.TryGetValue(capability, out var cached))
      return cached;

    Guid? found;
    try
    {
      found = await context.FindAgentByCapability(capability, CancellationToken.None);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      return null;
    }

    if (found is not null)
      agents[capability] = found.Value;
    return found;
  }

  private async Task<ChildResult> InvokeAsync(TaskInvocation parent, Guid target, string capability, JsonElement input)
  {
    context.Trace?.BeginChild(parent.TaskId, capability);
    TaskOutcome outcome;
    try
    {
      outcome = await context.CallChild(target, capability, input, parent.TaskId, CancellationToken.None);
    }
    catch (AersApiException ex)
    {
      outcome = new TaskOutcome("failed", null, new TaskError(ex.Code, ex.Message, ex.Details));
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      outcome = Failed("CHILD_CALL_FAILED", ex.Message);
    }

    return new ChildResult(outcome, context.Trace?.FindChildTaskId(parent.TaskId, capability));
  }

  private static TaskOutcome Failed(string code, string message) =>
    new("failed", null, new TaskError(code, message));
}
