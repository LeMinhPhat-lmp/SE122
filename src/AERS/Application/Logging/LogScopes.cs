using Domain.Entities;
using Microsoft.Extensions.Logging;

namespace Application.Logging;

public static class LogScopes
{
  public static IDisposable? BeginTaskScope(ILogger logger, AgentTask task) =>
    logger.BeginScope(new Dictionary<string, object?>
    {
      ["TaskId"] = task.Id,
      ["RootTaskId"] = task.RootTaskId,
      ["ParentTaskId"] = task.ParentTaskId,
      ["CallerAgentId"] = task.CallerAgentId,
      ["TargetAgentId"] = task.TargetAgentId,
      ["Depth"] = task.Depth
    });

  public static IDisposable? BeginTaskScope(ILogger logger, Guid taskId) =>
    logger.BeginScope(new Dictionary<string, object?> { ["TaskId"] = taskId });

  public static IDisposable? BeginAgentScope(ILogger logger, string propertyName, Guid agentId) =>
    logger.BeginScope(new Dictionary<string, object?> { [propertyName] = agentId });
}
