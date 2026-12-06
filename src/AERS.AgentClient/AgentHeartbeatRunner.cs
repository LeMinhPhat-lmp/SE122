using Microsoft.Extensions.Logging;

namespace AERS.AgentClient;

public sealed class AgentHeartbeatRunner(
  AersClient client,
  ILogger<AgentHeartbeatRunner>? logger = null)
{
  public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(15);

  private readonly ILogger<AgentHeartbeatRunner>? logger = logger;

  public Task RunAsync(Guid agentId, CancellationToken ct = default) =>
    RunAsync(agentId, DefaultInterval, ct);

  public async Task RunAsync(Guid agentId, TimeSpan interval, CancellationToken ct = default)
  {
    if (interval <= TimeSpan.Zero)
      throw new ArgumentOutOfRangeException(nameof(interval));

    var failures = 0;
    while (true)
    {
      try
      {
        await client.SendHeartbeatAsync(agentId, ct);
        failures = 0;
      }
      catch (AersApiException ex) when (ex.StatusCode >= 500)
      {
        logger?.LogWarning("Heartbeat failed with a transient server error; retrying.");
        failures++;
      }
      catch (HttpRequestException)
      {
        logger?.LogWarning("Heartbeat failed due to a transient network error; retrying.");
        failures++;
      }
      catch (OperationCanceledException) when (!ct.IsCancellationRequested)
      {
        logger?.LogWarning("Heartbeat timed out; retrying.");
        failures++;
      }

      // After a failure the next attempt comes sooner than a full interval: 1, 2, 4 ... seconds, never longer than the interval.
      var delay = failures == 0
        ? interval
        : TimeSpan.FromSeconds(Math.Min(interval.TotalSeconds, Math.Pow(2, Math.Min(failures - 1, 6))));
      await Task.Delay(delay, ct);
    }
  }
}
