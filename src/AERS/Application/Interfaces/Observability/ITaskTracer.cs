namespace Application.Interfaces.Observability;

public interface ITaskTracer
{
  void RecordCreate(TaskTraceContext task, DateTimeOffset start, DateTimeOffset end);
  void RecordDispatch(TaskTraceContext task, DateTimeOffset start, DateTimeOffset end);
  void RecordResult(TaskTraceContext task, string status, string? errorCode, DateTimeOffset start, DateTimeOffset end);
  void RecordLifetime(TaskTraceContext task, string status, string? errorCode, DateTimeOffset end);
}

public sealed record TaskTraceContext(
  Guid TaskId,
  Guid RootTaskId,
  Guid? ParentTaskId,
  int Depth,
  DateTimeOffset CreatedAt,
  Guid CallerAgentId,
  Guid TargetAgentId);
