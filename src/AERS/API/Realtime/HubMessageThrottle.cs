using System.Collections.Concurrent;
using Application.Options;
using Microsoft.Extensions.Options;

namespace API.Realtime;

public sealed class HubMessageThrottle(IOptions<SecurityOptions> options, TimeProvider timeProvider)
{
  private const int MaxTrackedConnections = 20_000;
  private static readonly TimeSpan AbortAfter = TimeSpan.FromSeconds(5);
  private readonly ConcurrentDictionary<string, Bucket> buckets = new(StringComparer.Ordinal);
  private int trackedConnections;

  public HubThrottleDecision TryAcquire(string connectionId)
  {
    if (!buckets.TryGetValue(connectionId, out var bucket))
    {
      if (Interlocked.Increment(ref trackedConnections) > MaxTrackedConnections)
      {
        Interlocked.Decrement(ref trackedConnections);
        return new HubThrottleDecision(false, true, true);
      }

      var created = new Bucket(options.Value.Hub.Burst, timeProvider.GetUtcNow());
      if (!buckets.TryAdd(connectionId, created))
        Interlocked.Decrement(ref trackedConnections);
      bucket = buckets.GetValueOrDefault(connectionId) ?? created;
    }

    lock (bucket.Gate)
    {
      Refill(bucket, timeProvider.GetUtcNow());
      if (bucket.Tokens >= 1)
      {
        bucket.Tokens -= 1;
        if (bucket.Tokens >= 1)
        {
          bucket.EmptySince = null;
          bucket.LastDeniedAt = null;
        }
        return new HubThrottleDecision(true, false, false);
      }

      var now = timeProvider.GetUtcNow();
      var firstRejection = bucket.EmptySince is null;
      bucket.EmptySince ??= now;
      bucket.LastDeniedAt = now;
      var shouldAbort = now - bucket.EmptySince >= AbortAfter;
      return new HubThrottleDecision(false, shouldAbort, firstRejection);
    }
  }

  public bool IsContinuouslyThrottled(string connectionId)
  {
    if (!buckets.TryGetValue(connectionId, out var bucket))
      return false;

    lock (bucket.Gate)
    {
      var now = timeProvider.GetUtcNow();
      Refill(bucket, now);
      if (bucket.EmptySince is null || bucket.LastDeniedAt is null || bucket.Tokens >= 1
        || now - bucket.EmptySince < AbortAfter
        || now - bucket.LastDeniedAt > TimeSpan.FromMilliseconds(250))
      {
        if (bucket.Tokens >= 1 || bucket.LastDeniedAt is null || now - bucket.LastDeniedAt > TimeSpan.FromMilliseconds(250))
        {
          bucket.EmptySince = null;
          bucket.LastDeniedAt = null;
        }
        return false;
      }

      return true;
    }
  }

  public void Remove(string connectionId)
  {
    if (buckets.TryRemove(connectionId, out _))
      Interlocked.Decrement(ref trackedConnections);
  }

  private void Refill(Bucket bucket, DateTimeOffset now)
  {
    var elapsed = Math.Max(0, (now - bucket.LastRefill).TotalSeconds);
    bucket.Tokens = Math.Min(options.Value.Hub.Burst, bucket.Tokens + elapsed * options.Value.Hub.MaxMessagesPerSecond);
    bucket.LastRefill = now;
  }

  private sealed class Bucket(double tokens, DateTimeOffset lastRefill)
  {
    public object Gate { get; } = new();
    public double Tokens { get; set; } = tokens;
    public DateTimeOffset LastRefill { get; set; } = lastRefill;
    public DateTimeOffset? EmptySince { get; set; }
    public DateTimeOffset? LastDeniedAt { get; set; }
  }
}

public sealed record HubThrottleDecision(bool Allowed, bool AbortConnection, bool FirstRejection);
