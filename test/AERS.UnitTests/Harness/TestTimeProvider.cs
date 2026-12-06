namespace AERS.UnitTests;

/// <summary>
/// Deterministic <see cref="TimeProvider"/> for unit tests: records every requested timer delay and advances time only when
/// <see cref="Advance"/> is called, so backoff schedules can be asserted without wall-clock sleeps.
/// </summary>
internal sealed class TestTimeProvider : TimeProvider
{
  private readonly object gate = new();
  private readonly List<ScheduledTimer> timers = [];
  private readonly List<TimeSpan> recordedDelays = [];
  private DateTimeOffset now;

  public TestTimeProvider(DateTimeOffset? start = null) =>
    now = start ?? new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

  public IReadOnlyList<TimeSpan> RecordedDelays
  {
    get
    {
      lock (gate)
        return recordedDelays.ToArray();
    }
  }

  public override DateTimeOffset GetUtcNow()
  {
    lock (gate)
      return now;
  }

  public override long GetTimestamp() => GetUtcNow().UtcTicks;

  public override long TimestampFrequency => TimeSpan.TicksPerSecond;

  public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
  {
    var timer = new ScheduledTimer(this, callback, state);
    if (dueTime != Timeout.InfiniteTimeSpan)
      timer.Change(dueTime, period);
    return timer;
  }

  public void Advance(TimeSpan delta)
  {
    List<ScheduledTimer> ready;
    lock (gate)
    {
      now += delta;
      ready = timers.Where(t => !t.Disposed && t.DueAt is { } due && due <= now).ToList();
      foreach (var timer in ready)
      {
        if (timer.Period != Timeout.InfiniteTimeSpan && timer.Period > TimeSpan.Zero)
          timer.DueAt = now + timer.Period;
        else
          timer.DueAt = null;
      }
    }

    foreach (var timer in ready)
      timer.Fire();
  }

  private void Register(ScheduledTimer timer, TimeSpan dueTime, TimeSpan period)
  {
    var fireNow = false;
    lock (gate)
    {
      if (timer.Disposed)
        return;
      if (!timers.Contains(timer))
        timers.Add(timer);
      timer.Period = period;
      if (dueTime == Timeout.InfiniteTimeSpan)
      {
        timer.DueAt = null;
        return;
      }

      recordedDelays.Add(dueTime);
      if (dueTime <= TimeSpan.Zero)
      {
        timer.DueAt = null;
        fireNow = true;
      }
      else
      {
        timer.DueAt = now + dueTime;
      }
    }

    if (fireNow)
      timer.Fire();
  }

  private void Remove(ScheduledTimer timer)
  {
    lock (gate)
      timers.Remove(timer);
  }

  private sealed class ScheduledTimer(TestTimeProvider owner, TimerCallback callback, object? state) : ITimer
  {
    public DateTimeOffset? DueAt { get; set; }
    public TimeSpan Period { get; set; } = Timeout.InfiniteTimeSpan;
    public bool Disposed { get; private set; }

    public bool Change(TimeSpan dueTime, TimeSpan period)
    {
      if (Disposed)
        return false;
      owner.Register(this, dueTime, period);
      return true;
    }

    public void Fire()
    {
      if (!Disposed)
        callback(state);
    }

    public void Dispose()
    {
      Disposed = true;
      DueAt = null;
      owner.Remove(this);
    }

    public ValueTask DisposeAsync()
    {
      Dispose();
      return ValueTask.CompletedTask;
    }
  }
}
