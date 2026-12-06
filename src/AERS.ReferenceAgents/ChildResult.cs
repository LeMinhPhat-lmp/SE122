using System.Text.Json;
using AERS.AgentClient;

namespace AERS.ReferenceAgents;

/// <summary>
/// The outcome of one child call, plus the id of the child task when the host published it.
/// A rejection at creation and a failed task are both reported as a failed outcome.
/// </summary>
public sealed record ChildResult(TaskOutcome Outcome, Guid? TaskId)
{
  /// <summary>Error codes of AERS protections that an agent must never swallow.</summary>
  private static readonly string[] ProtectionCodes = ["CYCLE_DETECTED", "DEPTH_EXCEEDED"];

  public bool Failed => !string.Equals(Outcome.Status, "completed", StringComparison.Ordinal);

  public string ErrorCode => Outcome.Error?.Code ?? "UNKNOWN_ERROR";

  /// <summary>
  /// True when the failure is a cycle or depth rejection, either direct or reported by the child
  /// through <c>UPSTREAM_FAILED</c> with such a <c>childCode</c>.
  /// </summary>
  public bool IsProtectionFailure
  {
    get
    {
      if (Array.IndexOf(ProtectionCodes, ErrorCode) >= 0)
        return true;
      var details = Outcome.Error?.Details;
      if (ErrorCode != AgentResults.UpstreamFailedCode || details is null || details.Value.ValueKind != JsonValueKind.Object)
        return false;
      return details.Value.TryGetProperty("childCode", out var childCode)
        && childCode.ValueKind == JsonValueKind.String
        && Array.IndexOf(ProtectionCodes, childCode.GetString()) >= 0;
    }
  }
}
