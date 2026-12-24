using System.Text;
using System.Text.RegularExpressions;

namespace EvidenceReport;

/// <summary>Where a test id is defined in the test sources.</summary>
public sealed record TestRef(string Id, string Method, string File, bool NeedsDocker);

/// <summary>Consistency check between documented test ids and the test sources, and generation of the test catalog (T-12).</summary>
public static partial class DocChecks
{
  public const string BeginMarker = "<!-- BEGIN GENERATED CATALOG -->";
  public const string EndMarker = "<!-- END GENERATED CATALOG -->";

  [GeneratedRegex(@"\bIT_W\d+_\d+\b")]
  private static partial Regex IdPattern();

  [GeneratedRegex(@"(?:Task|void)\s+(IT_W\d+_\d+)(\w*)\s*\(")]
  private static partial Regex MethodPattern();

  public static IReadOnlyDictionary<string, TestRef> FindTests(string testDir)
  {
    var tests = new Dictionary<string, TestRef>(StringComparer.Ordinal);
    foreach (var file in Directory.GetFiles(testDir, "*.cs", SearchOption.AllDirectories))
    {
      var lines = File.ReadAllLines(file);
      for (var index = 0; index < lines.Length; index++)
      {
        var match = MethodPattern().Match(lines[index]);
        if (!match.Success)
          continue;

        var needsDocker = lines[index].Contains("DockerFact", StringComparison.Ordinal);
        for (var back = index - 1; back >= 0 && !needsDocker; back--)
        {
          var previous = lines[back].Trim();
          if (previous.Length == 0 || previous.Contains('{') || previous.Contains('}') || previous.EndsWith(';'))
            break;
          if (previous.Contains("DockerFact", StringComparison.Ordinal))
            needsDocker = true;
        }

        var id = match.Groups[1].Value;
        tests[id] = new TestRef(id, id + match.Groups[2].Value, Path.GetRelativePath(testDir, file).Replace('\\', '/'), needsDocker);
      }
    }

    return tests;
  }

  /// <summary>Ids mentioned in top-level docs/*.md outside generated catalogs that no test method defines; docs/archive is history.</summary>
  public static IReadOnlyList<string> MissingIds(string docsDir, IReadOnlyDictionary<string, TestRef> tests)
  {
    var missing = new SortedSet<string>(StringComparer.Ordinal);
    // Keep this check scoped to current top-level docs; docs/archive is read-only history.
    foreach (var file in Directory.GetFiles(docsDir, "*.md"))
    {
      var text = File.ReadAllText(file);
      var begin = text.IndexOf(BeginMarker, StringComparison.Ordinal);
      var end = text.IndexOf(EndMarker, StringComparison.Ordinal);
      if (begin >= 0 && end > begin)
        text = text.Remove(begin, end - begin);

      foreach (Match match in IdPattern().Matches(text))
      {
        if (!tests.ContainsKey(match.Value))
          missing.Add(match.Value);
      }
    }

    return missing.ToList();
  }

  /// <summary>Reverse check: defined test ids in <paramref name="tests"/> that do not appear in the matrix document.</summary>
  public static IReadOnlyList<string> UndocumentedInMatrix(string matrixPath, IReadOnlyDictionary<string, TestRef> tests)
  {
    if (!File.Exists(matrixPath))
      return tests.Keys.OrderBy(id => id, StringComparer.Ordinal).ToList();

    var text = File.ReadAllText(matrixPath);
    var documented = new HashSet<string>(IdPattern().Matches(text).Select(match => match.Value), StringComparer.Ordinal);
    return tests.Keys
      .Where(id => !documented.Contains(id))
      .OrderBy(id => id, StringComparer.Ordinal)
      .ToList();
  }

  /// <summary>Outcome per test method name, from the trx files of the latest run folder under <paramref name="noteDir"/>.</summary>
  public static IReadOnlyDictionary<string, string> LatestResults(string noteDir)
  {
    var results = new Dictionary<string, string>(StringComparer.Ordinal);
    if (!Directory.Exists(noteDir))
      return results;

    var latest = Directory.GetDirectories(noteDir).OrderBy(Path.GetFileName, StringComparer.Ordinal).LastOrDefault();
    if (latest is null)
      return results;

    foreach (var trx in Directory.GetFiles(Path.Combine(latest, "evidence", "raw"), "*.trx", SearchOption.AllDirectories).OrderBy(file => file, StringComparer.Ordinal))
    {
      foreach (var (name, outcome) in TrxParser.Outcomes(File.ReadAllText(trx)))
        results[name] = outcome == "NotExecuted" ? results.GetValueOrDefault(name, "skipped") : outcome;
    }

    return results;
  }

  public static string BuildCatalog(IReadOnlyDictionary<string, TestRef> tests, IReadOnlyDictionary<string, string> results)
  {
    var builder = new StringBuilder();
    builder.AppendLine("| Id | Method | File | Needs Docker | Last known result |").AppendLine("|---|---|---|---|---|");
    foreach (var test in tests.Values.OrderBy(item => item.Id, StringComparer.Ordinal))
    {
      var result = results.FirstOrDefault(pair => pair.Key.EndsWith(test.Method, StringComparison.Ordinal)).Value ?? "not run";
      builder.AppendLine($"| {test.Id} | `{test.Method}` | `{test.File}` | {(test.NeedsDocker ? "yes" : "no")} | {result} |");
    }

    return builder.ToString();
  }

  /// <summary>Replaces the text between the markers of <paramref name="document"/>; throws when a marker is missing.</summary>
  public static string ReplaceCatalog(string document, string catalog)
  {
    var begin = document.IndexOf(BeginMarker, StringComparison.Ordinal);
    var end = document.IndexOf(EndMarker, StringComparison.Ordinal);
    if (begin < 0 || end < begin)
      throw new InvalidOperationException("The document has no generated catalog markers.");

    return document[..(begin + BeginMarker.Length)] + "\n\n" + catalog + "\n" + document[end..];
  }
}
