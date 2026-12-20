namespace Application.Interfaces.Observability;

public interface IAersMetrics
{
  void RecordAgentRegistered();
  void RecordAgentDeregistered();
  void RecordAuthenticationFailure(string scheme, string reason);
  void RecordPolicyRejection(string code);
  void RecordTaskCreated(int depth);
  void RecordTaskTerminal(string status, string? errorCode, double lifetimeSeconds);
  void RecordTaskDispatch(double durationSeconds);
  void RecordRelayFailure(string kind);
  void RecordResultRedelivered();
  void RecordHubMessage(string type, string outcome);
  void RecordThrottleRejection(string kind);
  void SetHubConnections(long count);
  void SetInstanceUp(long value);
  void SetDependencyUp(string dependency, bool isUp);
  void SetActiveTaskCount(string status, long count);
}
