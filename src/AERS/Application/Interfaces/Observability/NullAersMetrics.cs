namespace Application.Interfaces.Observability;

public sealed class NullAersMetrics : IAersMetrics
{
  public void RecordAgentRegistered() { }
  public void RecordAgentDeregistered() { }
  public void RecordAuthenticationFailure(string scheme, string reason) { }
  public void RecordPolicyRejection(string code) { }
  public void RecordTaskCreated(int depth) { }
  public void RecordTaskTerminal(string status, string? errorCode, double lifetimeSeconds) { }
  public void RecordTaskDispatch(double durationSeconds) { }
  public void RecordRelayFailure(string kind) { }
  public void RecordResultRedelivered() { }
  public void RecordHubMessage(string type, string outcome) { }
  public void RecordThrottleRejection(string kind) { }
  public void SetHubConnections(long count) { }
  public void SetInstanceUp(long value) { }
  public void SetDependencyUp(string dependency, bool isUp) { }
  public void SetActiveTaskCount(string status, long count) { }
}
