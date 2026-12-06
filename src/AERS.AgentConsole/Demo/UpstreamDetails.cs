using System.Text.Json;
using AERS.AgentClient;

namespace AERS.AgentConsole.Demo;

/// <summary>Reads the <c>details</c> of an <c>UPSTREAM_FAILED</c> error (contract A78): the child code and the child task id, null when the child was rejected.</summary>
internal static class UpstreamDetails
{
  public static (string? ChildCode, Guid? ChildTaskId) Read(TaskError? error)
  {
    if (error?.Details is not { ValueKind: JsonValueKind.Object } details)
      return (null, null);

    var code = details.TryGetProperty("childCode", out var codeElement) && codeElement.ValueKind == JsonValueKind.String
      ? codeElement.GetString()
      : null;
    var id = details.TryGetProperty("childTaskId", out var idElement) && idElement.ValueKind == JsonValueKind.String
      && Guid.TryParse(idElement.GetString(), out var parsed)
        ? parsed
        : (Guid?)null;
    return (code, id);
  }

  /// <summary>Reads an integer member of the error details, or null.</summary>
  public static int? ReadInt(TaskError? error, string name) =>
    error?.Details is { ValueKind: JsonValueKind.Object } details
      && details.TryGetProperty(name, out var element)
      && element.TryGetInt32(out var value)
        ? value
        : null;
}
