using System.Text.Json;
using AERS.AgentClient;

namespace AERS.ReferenceAgents;

internal static class AgentResults
{
  public const string UpstreamFailedCode = "UPSTREAM_FAILED";

  public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

  public static InvocationResult Completed(object output) =>
    new("completed", JsonSerializer.SerializeToElement(output, Json), null);

  public static InvocationResult Failed(string code, string message, object? details = null) =>
    new("failed", null, new TaskError(
      code,
      message,
      details is null ? null : JsonSerializer.SerializeToElement(details, Json),
      Retryable: false));

  public static InvocationResult Validation(string message) => Failed("VALIDATION_ERROR", message);

  /// <summary>Fails the agent's own task because a child failed (contract A78).</summary>
  public static InvocationResult UpstreamFailed(string capability, ChildResult child) =>
    Failed(
      UpstreamFailedCode,
      $"The child call failed with {child.ErrorCode}.",
      new { capability, childCode = child.ErrorCode, childTaskId = child.TaskId });
}
