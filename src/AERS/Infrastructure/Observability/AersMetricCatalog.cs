namespace Infrastructure.Observability;

public sealed record AersMetricDescriptor(string Name, string Unit, string[] Labels, string Description);

public static class AersMetricCatalog
{
  public static IReadOnlyList<AersMetricDescriptor> Descriptors { get; } =
  [
    new("aers.agents.registered", "1", [], "Agents registered."),
    new("aers.agents.deregistered", "1", [], "Agents deregistered."),
    new("aers.auth.failures", "1", ["scheme", "reason"], "Authentication failures."),
    new("aers.policy.rejections", "1", ["code"], "Requests rejected by task policy."),
    new("aers.tasks.created", "1", [], "Tasks created."),
    new("aers.tasks.terminal", "1", ["status", "error_code"], "Tasks reaching a terminal state."),
    new("aers.relay.failures", "1", ["kind"], "Relay delivery failures."),
    new("aers.results.redelivered", "1", [], "Terminal results redelivered."),
    new("aers.hub.messages", "1", ["type", "outcome"], "Hub messages received."),
    new("aers.throttle.rejections", "1", ["kind"], "Requests rejected by throttling."),
    new("aers.task.lifetime", "s", ["status"], "Time from task creation to terminal state."),
    new("aers.task.dispatch.duration", "s", [], "Time spent dispatching a task."),
    new("aers.task.depth", "1", [], "Task recursion depth."),
    new("aers.hub.connections", "1", [], "Open hub connections on this instance."),
    new("aers.instance.up", "1", [], "Whether this instance is accepting requests."),
    new("aers.dependency.up", "1", ["dependency"], "Whether a dependency is reachable."),
    new("aers.tasks.active", "1", ["status"], "Active task count by status."),
    new("aers.build.info", "1", ["version", "commit"], "Build identity.")
  ];
}
