using EvidenceReport;

// Usage:
//   EvidenceReport --run-dir <note/yyyyMMdd-HHmmss>     writes the reports 00..07 into the run directory
//   EvidenceReport --check-docs --repo <solution root>  fails (exit 1) when current docs/*.md mention an undefined test id (archive excluded)
//   EvidenceReport --matrix --repo <solution root>      refreshes the generated catalog of docs/week-10-test-matrix.md
static string? Option(string[] arguments, string name)
{
  var index = Array.IndexOf(arguments, name);
  return index >= 0 && index + 1 < arguments.Length ? arguments[index + 1] : null;
}

var repo = Option(args, "--repo");
if (args.Contains("--check-docs") || args.Contains("--matrix"))
{
  if (repo is null || !Directory.Exists(Path.Combine(repo, "test")) || !Directory.Exists(Path.Combine(repo, "docs")))
  {
    Console.Error.WriteLine("Usage: EvidenceReport --check-docs|--matrix --repo <solution root with test/ and docs/>");
    return 2;
  }

  var tests = DocChecks.FindTests(Path.Combine(repo, "test"));
  if (args.Contains("--matrix"))
  {
    var matrix = Path.Combine(repo, "docs", "week-10-test-matrix.md");
    var catalog = DocChecks.BuildCatalog(tests, DocChecks.LatestResults(Path.Combine(repo, "note")));
    File.WriteAllText(matrix, DocChecks.ReplaceCatalog(File.ReadAllText(matrix), catalog));
    Console.WriteLine($"catalog of {tests.Count} test(s) written to {matrix}");
    return 0;
  }

  var missing = DocChecks.MissingIds(Path.Combine(repo, "docs"), tests);
  foreach (var id in missing)
    Console.Error.WriteLine($"test id mentioned in docs but not defined in test/: {id}");
  var undocumented = DocChecks.UndocumentedInMatrix(Path.Combine(repo, "docs", "week-10-test-matrix.md"), tests);
  foreach (var id in undocumented)
    Console.Error.WriteLine($"test id defined in test/ but missing from docs/week-10-test-matrix.md: {id}");
  var ok = missing.Count == 0 && undocumented.Count == 0;
  Console.WriteLine(ok
    ? $"docs consistent: {tests.Count} test id(s) defined and present in matrix"
    : $"{missing.Count} missing test id(s), {undocumented.Count} undocumented in matrix");
  return ok ? 0 : 1;
}

var runDir = Option(args, "--run-dir");
if (runDir is null || !File.Exists(Path.Combine(runDir, "run-info.json")))
{
  Console.Error.WriteLine("Usage: EvidenceReport --run-dir <run directory containing run-info.json>");
  return 2;
}

ReportWriter.WriteAll(runDir);
var leaks = SecretScanner.ScanDirectory(runDir, Environment.GetEnvironmentVariable("AERS_REGISTRATION_KEY"));
if (leaks.Count > 0)
{
  foreach (var leak in leaks)
    Console.Error.WriteLine($"SECRET LEAK DETECTED: {leak}");
  return 1;
}

Console.WriteLine($"reports written to {runDir}");
return 0;
