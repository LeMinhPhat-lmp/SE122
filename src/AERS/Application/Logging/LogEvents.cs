using Microsoft.Extensions.Logging;

namespace Application.Logging;

public static partial class LogEvents
{
  public const int AgentRegisteredEventId = 1000;
  public const int AgentDeregisteredEventId = 1001;
  public const int AuthFailedEventId = 1100;
  public const int AuthThrottledEventId = 1101;
  public const int PolicyRejectedEventId = 1200;
  public const int TaskCreatedEventId = 1300;
  public const int TaskDispatchedEventId = 1301;
  public const int TaskStatusChangedEventId = 1302;
  public const int TaskTimeoutEventId = 1303;
  public const int TaskRedeliveredEventId = 1304;
  public const int TaskResultRejectedEventId = 1305;
  public const int RelayFailedEventId = 1400;
  public const int HubConnectedEventId = 1500;
  public const int HubDisconnectedEventId = 1501;
  public const int HubThrottledEventId = 1502;
  public const int InstanceStartedEventId = 1600;
  public const int InstanceStoppingEventId = 1601;
  public const int DependencyUnavailableEventId = 1700;
  public const int WorkerIterationFailedEventId = 1800;
  public const int UnhandledExceptionEventId = 1900;

  [LoggerMessage(EventId = AgentRegisteredEventId, EventName = "agent.registered", Level = LogLevel.Information, Message = "Agent registration completed.")]
  public static partial void AgentRegistered(ILogger logger);

  [LoggerMessage(EventId = AgentDeregisteredEventId, EventName = "agent.deregistered", Level = LogLevel.Information, Message = "Agent deregistration completed.")]
  public static partial void AgentDeregistered(ILogger logger);

  [LoggerMessage(EventId = AuthFailedEventId, EventName = "auth.failed", Level = LogLevel.Warning, Message = "Authentication failed: scheme {Scheme}, reason {Reason}, path {Path}, hub {IsHub}.")]
  public static partial void AuthFailed(ILogger logger, string scheme, string reason, string path, bool isHub);

  [LoggerMessage(EventId = AuthThrottledEventId, EventName = "auth.throttled", Level = LogLevel.Warning, Message = "Authentication attempts were throttled.")]
  public static partial void AuthThrottled(ILogger logger);

  [LoggerMessage(EventId = PolicyRejectedEventId, EventName = "policy.rejected", Level = LogLevel.Information, Message = "Task request was rejected with {ErrorCode}.")]
  public static partial void PolicyRejected(ILogger logger, string errorCode);

  [LoggerMessage(EventId = TaskCreatedEventId, EventName = "task.created", Level = LogLevel.Information, Message = "Task was created.")]
  public static partial void TaskCreated(ILogger logger);

  [LoggerMessage(EventId = TaskDispatchedEventId, EventName = "task.dispatched", Level = LogLevel.Debug, Message = "Task was dispatched.")]
  public static partial void TaskDispatched(ILogger logger);

  [LoggerMessage(EventId = TaskStatusChangedEventId, EventName = "task.status_changed", Level = LogLevel.Information, Message = "Task status changed from {FromStatus} to {ToStatus}.")]
  public static partial void TaskStatusChanged(ILogger logger, string fromStatus, string toStatus);

  [LoggerMessage(EventId = TaskTimeoutEventId, EventName = "task.timeout", Level = LogLevel.Warning, Message = "Task timed out or its target did not reconnect.")]
  public static partial void TaskTimeout(ILogger logger);

  [LoggerMessage(EventId = TaskRedeliveredEventId, EventName = "task.redelivered", Level = LogLevel.Information, Message = "Unacknowledged task results were redelivered ({Delivered}).")]
  public static partial void TaskRedelivered(ILogger logger, int delivered);

  [LoggerMessage(EventId = TaskResultRejectedEventId, EventName = "task.result_rejected", Level = LogLevel.Warning, Message = "Task result was rejected or failed output validation ({ErrorCode}, {ViolationCount} violations).")]
  public static partial void TaskResultRejected(ILogger logger, string errorCode, int violationCount);

  [LoggerMessage(EventId = RelayFailedEventId, EventName = "relay.failed", Level = LogLevel.Warning, Message = "Relay operation {Operation} failed ({ExceptionType}).")]
  public static partial void RelayFailed(ILogger logger, string operation, string exceptionType);

  [LoggerMessage(EventId = HubConnectedEventId, EventName = "hub.connected", Level = LogLevel.Information, Message = "Agent hub connection established.")]
  public static partial void HubConnected(ILogger logger);

  [LoggerMessage(EventId = HubDisconnectedEventId, EventName = "hub.disconnected", Level = LogLevel.Information, Message = "Agent hub connection closed.")]
  public static partial void HubDisconnected(ILogger logger);

  [LoggerMessage(EventId = HubThrottledEventId, EventName = "hub.throttled", Level = LogLevel.Warning, Message = "Hub message was throttled.")]
  public static partial void HubThrottled(ILogger logger);

  [LoggerMessage(EventId = InstanceStartedEventId, EventName = "instance.started", Level = LogLevel.Information, Message = "AERS instance started.")]
  public static partial void InstanceStarted(ILogger logger);

  [LoggerMessage(EventId = InstanceStoppingEventId, EventName = "instance.stopping", Level = LogLevel.Information, Message = "AERS instance is stopping.")]
  public static partial void InstanceStopping(ILogger logger);

  [LoggerMessage(EventId = DependencyUnavailableEventId, EventName = "dependency.unavailable", Level = LogLevel.Warning, Message = "Dependency {Dependency} is unavailable ({ExceptionType}).")]
  public static partial void DependencyUnavailable(ILogger logger, string dependency, string exceptionType);

  [LoggerMessage(EventId = WorkerIterationFailedEventId, EventName = "worker.iteration_failed", Level = LogLevel.Error, Message = "Worker iteration failed for {Worker} ({ExceptionType}).")]
  public static partial void WorkerIterationFailed(ILogger logger, string worker, string exceptionType);

  [LoggerMessage(EventId = UnhandledExceptionEventId, EventName = "unhandled.exception", Level = LogLevel.Error, Message = "Unhandled exception {ExceptionType} ({ErrorCode}).")]
  public static partial void UnhandledException(ILogger logger, string exceptionType, string errorCode);
}
