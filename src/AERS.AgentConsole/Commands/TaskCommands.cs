using System.Text.Json;
using AERS.AgentClient;
using AERS.AgentConsole.Cli;

namespace AERS.AgentConsole.Commands;

/// <summary><c>aers watch &lt;taskId&gt;</c> and <c>aers inspect &lt;taskId&gt; [--follow]</c>. Both use REST only.</summary>
internal static class TaskCommands
{
  public static async Task<int> WatchAsync(
    ConsoleArguments arguments,
    ConsoleSettings settings,
    CancellationToken cancellationToken,
    HttpClient? httpClient = null,
    ICredentialStore? credentialStore = null,
    TextWriter? output = null)
  {
    arguments.RequireOnly("base-url", "url", "registration-key", "api-key", "agent-key", "domain", "timeout", "wait");
    var taskId = ParseTaskId(arguments);
    var writer = output ?? Console.Out;
    using var session = await CliSession.OpenAsync(settings, arguments, cancellationToken, httpClient, credentialStore);
    var timeoutSeconds = arguments.Has("wait") ? arguments.GetDouble("wait", 60) : arguments.GetDouble("timeout", 60);
    var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(timeoutSeconds);
    string? last = null;
    while (true)
    {
      var task = await session.Client.GetTaskAsync(taskId, cancellationToken);
      if (task.Status != last)
      {
        writer.WriteLine($"[{taskId.ToString("N")[..8]}] {task.Capability} depth {task.Depth} status {task.Status}{(task.Error is null ? string.Empty : " " + task.Error.Code)}");
        last = task.Status;
      }

      if (task.Status is "completed" or "failed")
        return task.Status == "completed" ? ExitCodes.Success : ExitCodes.Failed;
      if (DateTimeOffset.UtcNow >= deadline)
      {
        Console.Error.WriteLine("Timed out while watching; the task is still running.");
        return ExitCodes.Failed;
      }

      await Task.Delay(1000, cancellationToken);
    }
  }

  public static async Task<int> InspectAsync(
    ConsoleArguments arguments,
    ConsoleSettings settings,
    CancellationToken cancellationToken,
    HttpClient? httpClient = null,
    ICredentialStore? credentialStore = null,
    TextWriter? output = null)
  {
    arguments.RequireOnly("base-url", "url", "registration-key", "api-key", "agent-key", "domain", "follow");
    var taskId = ParseTaskId(arguments);
    var writer = output ?? Console.Out;
    using var session = await CliSession.OpenAsync(settings, arguments, cancellationToken, httpClient, credentialStore);
    var visited = new HashSet<Guid>();
    while (visited.Add(taskId))
    {
      TaskQueryResult task;
      try
      {
        task = await session.Client.GetTaskAsync(taskId, cancellationToken);
      }
      catch (AersApiException ex) when (ex.Code == "TASK_ACCESS_FORBIDDEN")
      {
        Console.Error.WriteLine($"Task {taskId:D} is not readable by this identity (only its caller and target may read it). Use --agent-key or AERS__ApiKey of one of them.");
        return ExitCodes.Failed;
      }

      writer.WriteLine(JsonSerializer.Serialize(task, CliSession.OutputJson));
      if (!arguments.Has("follow"))
        return ExitCodes.Success;

      // A reference agent that fails because of a child names it in error.details.childTaskId; follow it to the root cause.
      if (task.Error?.Details is { ValueKind: JsonValueKind.Object } details
          && details.TryGetProperty("childTaskId", out var child)
          && child.ValueKind == JsonValueKind.String
          && Guid.TryParse(child.GetString(), out var next))
        taskId = next;
      else
        return ExitCodes.Success;
    }

    return ExitCodes.Success;
  }

  private static Guid ParseTaskId(ConsoleArguments arguments) =>
    arguments.SubArguments.Count == 1 && Guid.TryParse(arguments.SubArguments[0], out var id)
      ? id
      : throw new ArgumentException($"Usage: {arguments.Command} <taskId>");
}
