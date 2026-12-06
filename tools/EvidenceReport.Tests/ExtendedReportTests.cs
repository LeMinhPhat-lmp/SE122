using EvidenceReport;
using Xunit;

namespace EvidenceReport.Tests;

public sealed class ExtendedReportTests : IDisposable
{
  private readonly string _root = Path.Combine(Path.GetTempPath(), "evidence-ext-" + Guid.NewGuid().ToString("N"));

  public ExtendedReportTests() => Directory.CreateDirectory(_root);

  public void Dispose() => Directory.Delete(_root, recursive: true);

  private string Write(string relative, string content)
  {
    var path = Path.Combine(_root, relative);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, content);
    return path;
  }

  private static string Fixture(string name) =>
    File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", name));

  [Fact]
  public void Demo_parser_parses_typed_seven_pass_sample()
  {
    var demo = DemoParser.Parse("prefix console line\n" + Fixture("demo-7-pass.json"));

    Assert.True(demo.Parsed);
    Assert.Equal(7, demo.Rows);
    Assert.Equal(7, demo.Passed);
    Assert.True(demo.AllPassed);
    Assert.Empty(demo.MissingActIds);
    Assert.Empty(demo.FailedActIds);
    Assert.Equal("PASS", ReportWriter.EvaluateDemo(0, demo).Status);
  }

  [Fact]
  public void Demo_parser_marks_six_pass_one_fail_sample_as_fail()
  {
    var demo = DemoParser.Parse(Fixture("demo-6-pass-1-fail.json"));

    Assert.True(demo.Parsed);
    Assert.Equal(7, demo.Rows);
    Assert.Equal(6, demo.Passed);
    Assert.False(demo.AllPassed);
    Assert.Empty(demo.MissingActIds);
    Assert.Equal(["5c"], demo.FailedActIds);
    Assert.Equal("FAIL", ReportWriter.EvaluateDemo(1, demo).Status);
    Assert.Equal("FAIL", ReportWriter.EvaluateDemo(0, demo).Status);
  }

  [Fact]
  public void Demo_parser_rejects_untyped_json_arrays_and_marks_fail()
  {
    var untyped = "{\"verdict\":[{\"act\":\"1\",\"result\":\"PASS\"},{\"act\":\"2\",\"passed\":true}]}";

    var demo = DemoParser.Parse(untyped);

    Assert.False(demo.Parsed);
    Assert.Equal("FAIL", ReportWriter.EvaluateDemo(0, demo).Status);
  }

  [Fact]
  public void Demo_with_missing_act_is_fail_not_partial_or_blocked()
  {
    var partial = new DemoSummary(true, 5, 5, false, ["5b", "5c"], []);

    var outcome = ReportWriter.EvaluateDemo(0, partial);

    Assert.Equal("FAIL", outcome.Status);
    Assert.Contains("5b", outcome.Reason, StringComparison.Ordinal);
  }

  [Fact]
  public void SecretScanner_detects_api_keys_and_registration_keys()
  {
    var runDir = Path.Combine(_root, "secret-run");
    Write("secret-run/00-build-test-result.md", "clean report");
    Assert.Empty(SecretScanner.ScanDirectory(runDir, "super-secret-reg-key"));

    Write("secret-run/evidence/raw/api.log", "header aers_1234567890abcdef leaked");
    Write("secret-run/run-info.json", """{"commands":["demo --key super-secret-reg-key"]}""");

    var leaks = SecretScanner.ScanDirectory(runDir, "super-secret-reg-key");

    Assert.Equal(2, leaks.Count);
    Assert.Contains(leaks, item => item.Contains("api.log", StringComparison.Ordinal));
    Assert.Contains(leaks, item => item.Contains("run-info.json", StringComparison.Ordinal));
  }

  [Fact]
  public void WriteAll_writes_blocked_reports_for_levels_5_to_7_and_never_pass()
  {
    var runDir = Path.Combine(_root, "run");
    Write("run/run-info.json", Fixture("run-info.json"));
    Write("run/evidence/status/level-5.blocked", "no container engine available");
    Write("run/evidence/status/level-6.blocked", "no container engine available");
    Write("run/evidence/status/level-7.blocked", "server not reachable");

    ReportWriter.WriteAll(runDir);

    foreach (var name in new[] { "05-compose-smoke-result.md", "06-failure-drill-result.md", "07-recursive-demo-result.md" })
    {
      var report = File.ReadAllText(Path.Combine(runDir, name));
      Assert.Contains("**Result: BLOCKED**", report);
      Assert.DoesNotContain("PASS", report);
    }
  }

  [Fact]
  public void Check_reports_ids_that_no_test_defines_and_ignores_the_generated_catalog()
  {
    Write("test/A.cs", "public class A {\n  [DockerFact]\n  public async Task IT_W12_10_Relay() {}\n  [Fact]\n  public void IT_W6_01_Connects() {}\n}");
    Write("docs/m.md", $"IT_W12_10 and IT_W11_99 are mentioned.\n{DocChecks.BeginMarker}\n| IT_W5_05 |\n{DocChecks.EndMarker}\n");

    var tests = DocChecks.FindTests(Path.Combine(_root, "test"));
    var missing = DocChecks.MissingIds(Path.Combine(_root, "docs"), tests);

    Assert.Equal(new[] { "IT_W11_99" }, missing);
    Assert.True(tests["IT_W12_10"].NeedsDocker);
    Assert.False(tests["IT_W6_01"].NeedsDocker);

    var matrix = Write("docs/week-10-test-matrix.md", "| IT_W12_10 |\n");
    Assert.Equal(new[] { "IT_W6_01" }, DocChecks.UndocumentedInMatrix(matrix, tests));
  }

  [Fact]
  public void Catalog_marks_unknown_results_as_not_run_and_replaces_only_the_marked_region()
  {
    var tests = new Dictionary<string, TestRef> { ["IT_W6_01"] = new("IT_W6_01", "IT_W6_01_Connects", "A.cs", false) };

    var catalog = DocChecks.BuildCatalog(tests, new Dictionary<string, string>());
    var document = DocChecks.ReplaceCatalog($"head\n{DocChecks.BeginMarker}\nold\n{DocChecks.EndMarker}\ntail", catalog);

    Assert.Contains("| IT_W6_01 | `IT_W6_01_Connects` | `A.cs` | no | not run |", document);
    Assert.StartsWith("head", document);
    Assert.EndsWith("tail", document);
    Assert.DoesNotContain("old", document);
  }

  [Fact]
  public void Level3_parser_extracts_all_18_scenarios_and_passes_only_when_all_18_pass()
  {
    var fullLog = Fixture("level-3-18-scenarios.log");
    var parsed = ScenarioLogParser.Parse(fullLog);
    Assert.Equal(19, parsed.Count); // 18 scenarios + S9-jobhunt
    foreach (var name in ReportWriter.ExpectedScenarios)
      Assert.Contains(parsed, item => item.Id == name && item.Status == "PASS");

    var runDir = Path.Combine(_root, "run-level3-pass");
    Write("run-level3-pass/run-info.json", Fixture("run-info.json"));
    Write("run-level3-pass/evidence/status/level-3.exit", "0");
    Write("run-level3-pass/evidence/raw/level-3-agent-simulation.log", fullLog);
    ReportWriter.WriteAll(runDir);

    var report = File.ReadAllText(Path.Combine(runDir, "03-agent-simulation-result.md"));
    Assert.Contains("**Result: PASS**", report);
    foreach (var name in ReportWriter.ExpectedScenarios)
      Assert.Contains($"| {name} | PASS |", report);

    // Replacing one scenario PASS with UNVERIFIED or removing one scenario must prevent PASS.
    var unverifiedLog = fullLog.Replace("PASS orphan-root:", "UNVERIFIED orphan-root:", StringComparison.Ordinal);
    var unverifiedDir = Path.Combine(_root, "run-level3-unverified");
    Write("run-level3-unverified/run-info.json", Fixture("run-info.json"));
    Write("run-level3-unverified/evidence/status/level-3.exit", "0");
    Write("run-level3-unverified/evidence/raw/level-3-agent-simulation.log", unverifiedLog);
    ReportWriter.WriteAll(unverifiedDir);

    var unverifiedReport = File.ReadAllText(Path.Combine(unverifiedDir, "03-agent-simulation-result.md"));
    Assert.Contains("**Result: PARTIAL**", unverifiedReport);
    Assert.Contains("| orphan-root | UNVERIFIED |", unverifiedReport);

    var missingLog = string.Join('\n', fullLog.Split('\n').Where(line => !line.StartsWith("PASS jobhunt-loopback:", StringComparison.Ordinal)));
    var missingDir = Path.Combine(_root, "run-level3-missing");
    Write("run-level3-missing/run-info.json", Fixture("run-info.json"));
    Write("run-level3-missing/evidence/status/level-3.exit", "0");
    Write("run-level3-missing/evidence/raw/level-3-agent-simulation.log", missingLog);
    ReportWriter.WriteAll(missingDir);

    var missingReport = File.ReadAllText(Path.Combine(missingDir, "03-agent-simulation-result.md"));
    Assert.Contains("**Result: PARTIAL**", missingReport);
    Assert.Contains("| jobhunt-loopback | NOT RUN |", missingReport);
  }
}
