using System.Text.Json;

namespace EvidenceReport;

/// <summary>Result rows of the recursive demo (<c>aers demo recursive --json</c>): how many rows, how many passed.</summary>
public sealed record DemoSummary(bool Parsed, int Rows, int Passed);

/// <summary>
/// Reads the machine-readable verdict of the recursive demo. The exact document shape is owned by the demo; this parser accepts
/// any JSON document that contains an array of objects with a "result" or "status" string (PASS/FAIL) or a boolean "passed".
/// The JSON starts at the first line that begins with '{' (earlier lines are console output).
/// </summary>
public static class DemoParser
{
  public static DemoSummary Parse(string log)
  {
    var lines = log.Split('\n');
    var start = Array.FindIndex(lines, line => line.StartsWith('{'));
    if (start < 0)
      return new DemoSummary(false, 0, 0);

    try
    {
      using var document = JsonDocument.Parse(string.Join('\n', lines[start..]));
      var rows = 0;
      var passed = 0;
      Walk(document.RootElement, ref rows, ref passed);
      return new DemoSummary(rows > 0, rows, passed);
    }
    catch (JsonException)
    {
      return new DemoSummary(false, 0, 0);
    }
  }

  private static void Walk(JsonElement element, ref int rows, ref int passed)
  {
    if (element.ValueKind == JsonValueKind.Array)
    {
      foreach (var item in element.EnumerateArray())
      {
        if (item.ValueKind == JsonValueKind.Object && TryVerdict(item, out var ok))
        {
          rows++;
          if (ok)
            passed++;
        }
        else
        {
          Walk(item, ref rows, ref passed);
        }
      }
    }
    else if (element.ValueKind == JsonValueKind.Object)
    {
      foreach (var property in element.EnumerateObject())
        Walk(property.Value, ref rows, ref passed);
    }
  }

  private static bool TryVerdict(JsonElement item, out bool ok)
  {
    ok = false;
    if (item.TryGetProperty("passed", out var flag) && flag.ValueKind is JsonValueKind.True or JsonValueKind.False)
    {
      ok = flag.GetBoolean();
      return true;
    }

    foreach (var name in new[] { "result", "status" })
    {
      if (item.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String)
      {
        ok = string.Equals(text.GetString(), "PASS", StringComparison.OrdinalIgnoreCase);
        return true;
      }
    }

    return false;
  }
}
