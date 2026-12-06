using Microsoft.AspNetCore.SignalR.Client;

namespace AERS.AgentClient;

/// <summary>
/// Reconnect schedule of an agent connection (contract A92): 0, 1, 2, 5 and 10 seconds, then every 10 seconds forever.
/// An agent must survive a full outage of the server or of the load balancer, so the policy never gives up.
/// </summary>
public sealed class AgentReconnectPolicy : IRetryPolicy
{
  private static readonly TimeSpan[] Schedule =
  [
    TimeSpan.Zero,
    TimeSpan.FromSeconds(1),
    TimeSpan.FromSeconds(2),
    TimeSpan.FromSeconds(5),
    TimeSpan.FromSeconds(10)
  ];

  public static TimeSpan SteadyDelay { get; } = TimeSpan.FromSeconds(10);

  public static TimeSpan DelayFor(long previousRetryCount) =>
    previousRetryCount < Schedule.Length ? Schedule[previousRetryCount] : SteadyDelay;

  public TimeSpan? NextRetryDelay(RetryContext retryContext) => DelayFor(retryContext.PreviousRetryCount);
}
