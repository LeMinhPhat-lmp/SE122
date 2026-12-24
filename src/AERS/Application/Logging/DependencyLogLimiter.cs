namespace Application.Logging;

public sealed class DependencyLogLimiter(TimeProvider timeProvider)
{
  public const string Postgres = "postgres";
  public const string Redis = "redis";
  private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);
  private readonly Dictionary<string, DateTimeOffset> lastLogged = new(StringComparer.Ordinal);
  private readonly object gate = new();

  public bool TryAcquire(string dependency)
  {
    if (dependency is not (Postgres or Redis))
      return false;

    var now = timeProvider.GetUtcNow();
    lock (gate)
    {
      if (lastLogged.TryGetValue(dependency, out var previous) && now - previous < Interval)
        return false;

      lastLogged[dependency] = now;
      return true;
    }
  }
}
