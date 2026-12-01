using System.Text;
using System.Text.Json;

namespace AERS.AgentConsole.Demo;

/// <summary>Text and JSON rendering of the demo. Nothing here talks to the network.</summary>
internal static class DemoRenderer
{
  private const string Reset = "\u001b[0m";
  private const string Green = "\u001b[32m";
  private const string Red = "\u001b[31m";

  private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

  public static string ShortId(Guid? id) => id is null ? "--------" : TimelineBuilder.Short(id.Value);

  public static string TimelineLine(TimelineEntry entry) => $"+{entry.Ms:D5}ms [{entry.Agent}] {entry.Event}";

  public static IReadOnlyList<string> TreeLines(IReadOnlyList<TreeNode> roots)
  {
    var all = Flatten(roots).ToList();
    var capabilityWidth = all.Count == 0 ? 0 : all.Max(node => node.Capability.Length);
    var statusWidth = all.Count == 0 ? 0 : all.Max(node => node.Status.Length);
    var lines = new List<string>();

    string Describe(TreeNode node)
    {
      if (node.Rejected)
        return $"x {node.Capability} rejected {node.ErrorCode ?? "UNKNOWN_ERROR"} (no task)";
      var text = $"{ShortId(node.TaskId)} {node.Capability.PadRight(capabilityWidth)}  {node.Status.PadRight(statusWidth)}  d{node.Depth}";
      if (node.ErrorCode is not null)
        text += $"  {node.ErrorCode}";
      return node.Orphan ? text + "  [orphan]" : text;
    }

    void Walk(TreeNode node, string prefix, string childPrefix)
    {
      lines.Add(prefix + Describe(node));
      for (var index = 0; index < node.Children.Count; index++)
      {
        var last = index == node.Children.Count - 1;
        Walk(node.Children[index], childPrefix + (last ? "`- " : "|- "), childPrefix + (last ? "   " : "|  "));
      }
    }

    foreach (var root in roots)
      Walk(root, "", "");
    return lines;
  }

  public static IReadOnlyList<string> ActLines(ActReport act, bool color)
  {
    var lines = new List<string>();
    foreach (var entry in act.Timeline)
      lines.Add("   " + TimelineLine(entry));
    if (act.Tree.Count > 0)
    {
      lines.Add("   task tree (built from the client-side trace):");
      lines.AddRange(TreeLines(act.Tree).Select(line => "   " + line));
    }

    foreach (var check in act.Checks)
      lines.Add($"   [{(check.Passed ? "ok" : "!!")}] {check.Name}{(check.Passed || check.Detail.Length == 0 ? "" : $" -- {check.Detail}")}");
    lines.Add($"   Act {act.Id}: {Paint(act.Passed ? "PASS" : "FAIL", act.Passed, color)}");
    return lines;
  }

  public static IReadOnlyList<string> VerdictLines(DemoReport report, bool color)
  {
    var lines = new List<string> { "", "Verdict", $"{"Act",-4} {"Result",-6} Expectation" };
    foreach (var act in report.Acts)
      lines.Add($"{act.Id,-4} {Paint(act.Passed ? "PASS" : "FAIL", act.Passed, color),-6} {act.Expectation}");
    var verdict = report.Verdict;
    lines.Add($"{verdict.Passed}/{verdict.Total} acts matched their expectation.");
    lines.Add(DemoReport.TraceNote);
    return lines;
  }

  public static string Json(DemoReport report) => JsonSerializer.Serialize(report, JsonOptions);

  private static string Paint(string text, bool passed, bool color)
  {
    if (!color)
      return text;
    var builder = new StringBuilder();
    return builder.Append(passed ? Green : Red).Append(text).Append(Reset).ToString();
  }

  private static IEnumerable<TreeNode> Flatten(IReadOnlyList<TreeNode> nodes)
  {
    foreach (var node in nodes)
    {
      yield return node;
      foreach (var child in Flatten(node.Children))
        yield return child;
    }
  }
}
