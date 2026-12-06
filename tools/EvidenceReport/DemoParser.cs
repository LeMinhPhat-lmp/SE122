using System.Text.Json;

namespace EvidenceReport;

/// <summary>Typed verdict of <c>aers demo recursive --json</c>.</summary>
public sealed record DemoSummary(
  bool Parsed,
  int Rows,
  int Passed,
  bool AllPassed,
  IReadOnlyList<string> MissingActIds,
  IReadOnlyList<string> FailedActIds);

/// <summary>
/// Parses the typed JSON shape emitted by <c>aers demo recursive --json</c>:
/// <c>verdict: { total, passed, failed, allPassed }</c> and <c>acts: [{ id, passed, checks[] }]</c>
/// covering the seven required act ids <c>1, 2, 3, 4, 5a, 5b, 5c</c>.
/// </summary>
public static class DemoParser
{
  public static readonly string[] ExpectedActIds = ["1", "2", "3", "4", "5a", "5b", "5c"];

  public static DemoSummary Parse(string log)
  {
    var lines = log.Split('\n');
    var start = Array.FindIndex(lines, line => line.TrimStart().StartsWith('{'));
    if (start < 0)
      return Invalid();

    try
    {
      using var document = JsonDocument.Parse(string.Join('\n', lines[start..]));
      var root = document.RootElement;
      if (root.ValueKind != JsonValueKind.Object)
        return Invalid();

      if (!root.TryGetProperty("verdict", out var verdict) || verdict.ValueKind != JsonValueKind.Object)
        return Invalid();
      if (!verdict.TryGetProperty("total", out var totalProp) || totalProp.ValueKind != JsonValueKind.Number || !totalProp.TryGetInt32(out var total))
        return Invalid();
      if (!verdict.TryGetProperty("allPassed", out var allPassedProp) || allPassedProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        return Invalid();
      if (!root.TryGetProperty("acts", out var acts) || acts.ValueKind != JsonValueKind.Array)
        return Invalid();

      var byId = new Dictionary<string, bool>(StringComparer.Ordinal);
      var actPassedCount = 0;
      var actCount = 0;
      foreach (var item in acts.EnumerateArray())
      {
        if (item.ValueKind != JsonValueKind.Object)
          return Invalid();
        if (!item.TryGetProperty("id", out var idProp) || idProp.ValueKind != JsonValueKind.String)
          return Invalid();
        if (!item.TryGetProperty("passed", out var passedProp) || passedProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
          return Invalid();

        var id = idProp.GetString() ?? string.Empty;
        var ok = passedProp.GetBoolean();
        byId[id] = ok;
        actCount++;
        if (ok)
          actPassedCount++;
      }

      var missing = ExpectedActIds.Where(id => !byId.ContainsKey(id)).ToList();
      var failed = ExpectedActIds.Where(id => byId.TryGetValue(id, out var ok) && !ok).ToList();
      var allPassed = allPassedProp.GetBoolean() && total == actCount && missing.Count == 0 && failed.Count == 0;
      return new DemoSummary(true, total, actPassedCount, allPassed, missing, failed);
    }
    catch (JsonException)
    {
      return Invalid();
    }
  }

  private static DemoSummary Invalid() => new(false, 0, 0, false, ExpectedActIds, []);
}
