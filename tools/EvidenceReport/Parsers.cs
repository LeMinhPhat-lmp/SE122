using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace EvidenceReport;

public sealed record TrxSummary(int Total, int Passed, int Failed, int Skipped, IReadOnlyDictionary<string, int> SkipReasons, IReadOnlyList<string> FailedTests);

public static class TrxParser
{
  private static readonly XNamespace Ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

  /// <summary>Test name and outcome of every result, in file order.</summary>
  public static IEnumerable<(string Name, string Outcome)> Outcomes(string xml) =>
    XDocument.Parse(xml).Descendants(Ns + "UnitTestResult")
      .Select(result => ((string?)result.Attribute("testName") ?? "(unnamed)", (string?)result.Attribute("outcome") ?? string.Empty));

  public static TrxSummary Parse(string xml)
  {
    var results = XDocument.Parse(xml).Descendants(Ns + "UnitTestResult").ToList();
    var reasons = new Dictionary<string, int>(StringComparer.Ordinal);
    var failed = new List<string>();
    int passed = 0, skipped = 0;

    foreach (var result in results)
    {
      var outcome = (string?)result.Attribute("outcome") ?? string.Empty;
      switch (outcome)
      {
        case "Passed":
          passed++;
          break;
        case "Failed":
          failed.Add((string?)result.Attribute("testName") ?? "(unnamed)");
          break;
        default:
          skipped++;
          var reason = (string?)result.Descendants(Ns + "Message").FirstOrDefault()
            ?? (string?)result.Descendants(Ns + "StdOut").FirstOrDefault()
            ?? "(no reason recorded)";
          reason = reason.Trim();
          reasons[reason] = reasons.GetValueOrDefault(reason) + 1;
          break;
      }
    }

    return new TrxSummary(results.Count, passed, failed.Count, skipped, reasons, failed);
  }
}

public sealed record BuildSummary(bool Succeeded, int Warnings, int Errors);

public static partial class BuildLogParser
{
  public static BuildSummary Parse(string log)
  {
    var succeeded = log.Contains("Build succeeded", StringComparison.OrdinalIgnoreCase)
      && !log.Contains("Build FAILED", StringComparison.OrdinalIgnoreCase);
    return new BuildSummary(succeeded, LastCount(WarningPattern(), log), LastCount(ErrorPattern(), log));
  }

  private static int LastCount(Regex pattern, string log)
  {
    var match = pattern.Matches(log).LastOrDefault();
    return match is null ? 0 : int.Parse(match.Groups[1].Value);
  }

  [GeneratedRegex(@"^\s*(\d+) Warning\(s\)", RegexOptions.Multiline)]
  private static partial Regex WarningPattern();

  [GeneratedRegex(@"^\s*(\d+) Error\(s\)", RegexOptions.Multiline)]
  private static partial Regex ErrorPattern();
}

/// <summary>One scripted case or scenario: result from "KIND id RESULT STATUS reason" markers, evidence from "EVIDENCE id text" lines.</summary>
public sealed record MarkedResult(string Id, string Status, string Reason, IReadOnlyList<string> Evidence);

public static class MarkerParser
{
  /// <param name="kind">"CASE" or "SCENARIO".</param>
  public static IReadOnlyList<MarkedResult> Parse(string log, string kind)
  {
    var results = new List<MarkedResult>();
    var evidence = new Dictionary<string, List<string>>(StringComparer.Ordinal);
    var started = new List<string>();
    var finished = new Dictionary<string, (string Status, string Reason)>(StringComparer.Ordinal);

    foreach (var line in log.Split('\n').Select(item => item.TrimEnd('\r')))
    {
      var marker = Regex.Match(line, $@"^{kind} (\S+) (START|END|RESULT)(?: (.*))?$");
      if (marker.Success)
      {
        var id = marker.Groups[1].Value;
        if (marker.Groups[2].Value == "START")
          started.Add(id);
        else if (marker.Groups[2].Value == "RESULT")
        {
          var rest = marker.Groups[3].Value.Trim();
          var split = rest.IndexOf(' ');
          finished[id] = split < 0 ? (rest, string.Empty) : (rest[..split], rest[(split + 1)..].Trim());
        }
        continue;
      }

      var note = Regex.Match(line, @"^EVIDENCE (\S+) (.*)$");
      if (note.Success)
      {
        if (!evidence.TryGetValue(note.Groups[1].Value, out var list))
          evidence[note.Groups[1].Value] = list = [];
        list.Add(note.Groups[2].Value.Trim());
      }
    }

    foreach (var id in started.Distinct())
    {
      finished.TryGetValue(id, out var outcome);
      results.Add(new MarkedResult(
        id,
        string.IsNullOrEmpty(outcome.Status) ? "NOT RUN" : outcome.Status,
        string.IsNullOrEmpty(outcome.Status) ? "no RESULT marker was printed" : outcome.Reason,
        evidence.GetValueOrDefault(id) ?? []));
    }

    return results;
  }
}

/// <summary>
/// Parses Level 3 agent-simulation logs: extracts each individual <c>PASS|FAIL|SKIP|UNVERIFIED &lt;name&gt;: &lt;reason&gt;</c>
/// verdict line emitted by <c>scenario all</c> together with explicit <c>SCENARIO</c> markers (such as <c>S9-jobhunt</c>).
/// </summary>
public static partial class ScenarioLogParser
{
  [GeneratedRegex(@"^(PASS|FAIL|SKIP|UNVERIFIED) ([a-z0-9-]+): (.*)$", RegexOptions.CultureInvariant)]
  private static partial Regex VerdictLinePattern();

  public static IReadOnlyList<MarkedResult> Parse(string log)
  {
    var ordered = new List<string>();
    var byId = new Dictionary<string, MarkedResult>(StringComparer.Ordinal);

    foreach (var line in log.Split('\n').Select(item => item.TrimEnd('\r')))
    {
      var match = VerdictLinePattern().Match(line);
      if (!match.Success)
        continue;
      var status = match.Groups[1].Value;
      var id = match.Groups[2].Value;
      var reason = match.Groups[3].Value.Trim();
      if (!byId.ContainsKey(id))
        ordered.Add(id);
      byId[id] = new MarkedResult(id, status, reason, []);
    }

    var hasIndividualLines = ordered.Count > 0;
    foreach (var marked in MarkerParser.Parse(log, "SCENARIO"))
    {
      if (hasIndividualLines && marked.Id == "all")
        continue;
      if (!byId.ContainsKey(marked.Id))
        ordered.Add(marked.Id);
      byId[marked.Id] = marked;
    }

    return ordered.Select(id => byId[id]).ToList();
  }
}
