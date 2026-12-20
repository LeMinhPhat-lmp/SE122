namespace Application.Interfaces.Observability;

public sealed class NullTaskTracer : ITaskTracer
{
  public void RecordCreate(TaskTraceContext task, DateTimeOffset start, DateTimeOffset end) { }
  public void RecordDispatch(TaskTraceContext task, DateTimeOffset start, DateTimeOffset end) { }
  public void RecordResult(TaskTraceContext task, string status, string? errorCode, DateTimeOffset start, DateTimeOffset end) { }
  public void RecordLifetime(TaskTraceContext task, string status, string? errorCode, DateTimeOffset end) { }
}
