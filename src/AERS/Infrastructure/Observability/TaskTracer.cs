using System.Diagnostics;
using Application.Constants;
using Application.Interfaces.Observability;

namespace Infrastructure.Observability;

public sealed class TaskTracer : ITaskTracer
{
  public const string ActivitySourceName = "Aers";
  private const string TaskDepthTag = "aers.task.depth";
  private const string CallerAgentTag = "aers.agent.caller";
  private const string TargetAgentTag = "aers.agent.target";
  private const string TaskStatusTag = "aers.task.status";
  private const string ErrorCodeTag = "aers.error.code";
  public static IReadOnlyList<string> SpanNames { get; } =
    ["task.lifetime", "task.create", "task.dispatch", "task.result"];
  public static IReadOnlyList<string> TagNames { get; } =
    [TaskDepthTag, CallerAgentTag, TargetAgentTag, TaskStatusTag, ErrorCodeTag];
  private static readonly ActivitySource Source = new(ActivitySourceName);

  public void RecordCreate(TaskTraceContext task, DateTimeOffset start, DateTimeOffset end) =>
    Record("task.create", task, task.ParentTaskId ?? task.TaskId, null, null, start, end);

  public void RecordDispatch(TaskTraceContext task, DateTimeOffset start, DateTimeOffset end) =>
    Record("task.dispatch", task, task.TaskId, null, null, start, end);

  public void RecordResult(TaskTraceContext task, string status, string? errorCode, DateTimeOffset start, DateTimeOffset end) =>
    Record("task.result", task, task.TaskId, status, errorCode, start, end);

  public void RecordLifetime(TaskTraceContext task, string status, string? errorCode, DateTimeOffset end) =>
    Record("task.lifetime", task, task.TaskId, status, errorCode, task.CreatedAt, end);

  private static void Record(
    string name,
    TaskTraceContext task,
    Guid parentTaskId,
    string? status,
    string? errorCode,
    DateTimeOffset start,
    DateTimeOffset end)
  {
    var traceId = ActivityTraceId.CreateFromString(task.RootTaskId.ToString("N").AsSpan());
    var parentSpanId = ActivitySpanId.CreateFromString(parentTaskId.ToString("N").AsSpan(0, 16));
    var parent = new ActivityContext(traceId, parentSpanId, ActivityTraceFlags.Recorded);
    using var activity = Source.StartActivity(name, ActivityKind.Internal, parent, startTime: start);
    if (activity is null)
      return;

    activity.SetTag(TaskDepthTag, task.Depth);
    activity.SetTag(CallerAgentTag, task.CallerAgentId);
    activity.SetTag(TargetAgentTag, task.TargetAgentId);
    if (status is not null)
      activity.SetTag(TaskStatusTag, status);
    if (name == "task.lifetime" || name == "task.result")
      activity.SetTag(ErrorCodeTag, errorCode ?? "none");

    activity.SetEndTime(end.UtcDateTime);
    activity.Stop();
  }
}
