namespace Application.Interfaces.Observability;

public static class ObservabilityExtensions
{
  public static void TryRecord(this IAersMetrics metrics, Action<IAersMetrics> record)
  {
    try
    {
      record(metrics);
    }
    catch (Exception exception) when (exception is not OperationCanceledException)
    {
      // Observability is deliberately best effort and must never alter the application result.
    }
  }

  public static void TryRecord(this ITaskTracer tracer, Action<ITaskTracer> record)
  {
    try
    {
      record(tracer);
    }
    catch (Exception exception) when (exception is not OperationCanceledException)
    {
      // Observability is deliberately best effort and must never alter the application result.
    }
  }
}
