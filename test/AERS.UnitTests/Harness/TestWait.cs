namespace AERS.UnitTests;

/// <summary>Polling helpers. Tests never sleep for a production default; they poll with short intervals up to a bounded timeout.</summary>
public static class TestWait
{
  public static readonly TimeSpan Default = TimeSpan.FromSeconds(8);
  private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(50);

  public static async Task UntilAsync(Func<Task<bool>> condition, string description, TimeSpan? timeout = null)
  {
    var deadline = DateTime.UtcNow + (timeout ?? Default);
    while (true)
    {
      if (await condition())
        return;
      if (DateTime.UtcNow >= deadline)
        throw new TimeoutException($"Timed out waiting for: {description}");
      await Task.Delay(Interval);
    }
  }

  public static Task UntilAsync(Func<bool> condition, string description, TimeSpan? timeout = null) =>
    UntilAsync(() => Task.FromResult(condition()), description, timeout);

  /// <summary>Polls until the value is not null and returns it.</summary>
  public static async Task<T> ForAsync<T>(Func<Task<T?>> read, string description, TimeSpan? timeout = null) where T : class
  {
    T? value = null;
    await UntilAsync(async () => (value = await read()) is not null, description, timeout);
    return value!;
  }

  /// <summary>
  /// Asserts that a condition stays false for a short observation period (used to prove that something does NOT happen, such as
  /// a duplicate push). The period is intentionally brief; it is bounded, never a production default.
  /// </summary>
  public static async Task StaysFalseAsync(Func<bool> condition, TimeSpan period, string description)
  {
    var deadline = DateTime.UtcNow + period;
    while (DateTime.UtcNow < deadline)
    {
      if (condition())
        throw new Xunit.Sdk.XunitException($"Unexpectedly became true: {description}");
      await Task.Delay(Interval);
    }
  }

  /// <summary>Waits until at least <paramref name="minRemaining"/> is left in the current fixed rate-limit window, so a burst cannot straddle a window boundary.</summary>
  public static async Task UntilFreshWindowAsync(int windowSeconds, TimeSpan minRemaining)
  {
    while (true)
    {
      var now = DateTimeOffset.UtcNow;
      var elapsed = now.ToUnixTimeMilliseconds() % (windowSeconds * 1000L);
      var remaining = TimeSpan.FromMilliseconds(windowSeconds * 1000L - elapsed);
      if (remaining >= minRemaining)
        return;
      await Task.Delay(Interval);
    }
  }
}
