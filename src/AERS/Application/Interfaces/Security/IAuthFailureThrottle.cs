namespace Application.Interfaces.Security;

public sealed record AuthThrottleDecision(bool IsThrottled, int RetryAfterSeconds);

public interface IAuthFailureThrottle
{
  Task<AuthThrottleDecision> CheckAsync(string clientAddress, CancellationToken cancellationToken = default);
  Task RecordFailureAsync(string clientAddress, CancellationToken cancellationToken = default);
}
