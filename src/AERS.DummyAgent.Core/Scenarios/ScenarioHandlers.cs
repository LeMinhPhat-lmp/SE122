using System.Text.Json;
using AERS.AgentClient;
using AERS.DummyAgent.Core.Behaviors;

namespace AERS.DummyAgent.Core.Scenarios;

/// <summary>What a forwarding agent saw: its invocation, the child it created, and how the child ended.</summary>
internal sealed class ForwardRecord
{
  public TaskInvocation? Invocation { get; set; }
  public Guid? ChildTaskId { get; set; }
  public AersApiException? Rejection { get; set; }
  public TaskOutcome? ChildOutcome { get; set; }
}

internal static class ScenarioHandlers
{
  public static readonly TimeSpan ChildWait = TimeSpan.FromSeconds(30);

  public static Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>> Only(
    string capability, Func<TaskInvocation, Task<InvocationResult>> handler) =>
    new(StringComparer.Ordinal) { [capability] = handler };

  public static Func<TaskInvocation, Task<InvocationResult>> Echo() => DummyCatalog.Create(new DummyBehaviorOptions("echo"));

  public static Func<TaskInvocation, Task<InvocationResult>> Slow(int milliseconds) =>
    DummyCatalog.Create(new DummyBehaviorOptions("slow", DelayMilliseconds: milliseconds));

  public static Func<TaskInvocation, Task<InvocationResult>> Silent() => DummyCatalog.Create(new DummyBehaviorOptions("silent"));

  /// <summary>
  /// Creates one child task for the next agent (parent = the invocation) and answers with its outcome. A rejected child is
  /// recorded and reported as failed <c>CHILD_REJECTED</c>; a failed child passes its error up unchanged.
  /// </summary>
  public static Func<TaskInvocation, Task<InvocationResult>> Forward(
    Func<AersAgentConnection> connection, Guid next, string nextCapability, ForwardRecord record) =>
    async invocation =>
    {
      record.Invocation = invocation;
      TaskHandle handle;
      try
      {
        handle = await connection().SubmitAsync(next, nextCapability, invocation.Input, invocation.TaskId);
      }
      catch (AersApiException ex)
      {
        record.Rejection = ex;
        return new InvocationResult("failed", null,
          new TaskError("CHILD_REJECTED", $"The child task was rejected with {ex.Code}.", ScenarioRun.Json(new { code = ex.Code }), false));
      }

      record.ChildTaskId = handle.TaskId;
      var outcome = await handle.WaitAsync(ChildWait);
      record.ChildOutcome = outcome;
      return outcome.Status == "completed"
        ? new InvocationResult("completed", ScenarioRun.Json(new { via = "forward", child = outcome.Output }), null)
        : new InvocationResult("failed", null, outcome.Error);
    };

  public static string? GetString(JsonElement? element, string member) =>
    element is { ValueKind: JsonValueKind.Object } root
    && root.TryGetProperty(member, out var value)
    && value.ValueKind == JsonValueKind.String
      ? value.GetString()
      : null;
}
