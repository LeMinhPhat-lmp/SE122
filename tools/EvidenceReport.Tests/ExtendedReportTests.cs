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

  [Fact]
  public void Demo_parser_counts_rows_after_console_output()
  {
    var log = "act 1 ...\n{\"verdict\":[{\"act\":\"1\",\"result\":\"PASS\"},{\"act\":\"2\",\"passed\":false}]}";

    var demo = DemoParser.Parse(log);

    Assert.True(demo.Parsed);
    Assert.Equal(2, demo.Rows);
    Assert.Equal(1, demo.Passed);
  }

  [Fact]
  public void Demo_is_pass_only_with_seven_passing_rows_and_exit_zero()
  {
    Assert.Equal("PASS", ReportWriter.EvaluateDemo(0, new DemoSummary(true, 7, 7)).Status);
    Assert.Equal("PARTIAL", ReportWriter.EvaluateDemo(0, new DemoSummary(true, 5, 5)).Status);
    Assert.Equal("FAIL", ReportWriter.EvaluateDemo(1, new DemoSummary(true, 7, 6)).Status);
    Assert.Equal("FAIL", ReportWriter.EvaluateDemo(0, new DemoSummary(false, 0, 0)).Status);
  }

  [Fact]
  public void WriteAll_writes_blocked_reports_for_levels_5_to_7_and_never_pass()
  {
    var runDir = Path.Combine(_root, "run");
    Write("run/run-info.json", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "run-info.json")));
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
}
