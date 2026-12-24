using EvidenceReport;
using Xunit;

namespace EvidenceReport.Tests;

public sealed class ReportTests
{
  private static readonly TrxSummary Clean = new(10, 7, 0, 3, new Dictionary<string, int> { [ReportWriter.SwitchSkipReason] = 3 }, []);

  [Theory]
  [InlineData(true, "PASS")]
  [InlineData(false, "PARTIAL")]
  public void Manual_report_resolves_T12_and_T13_from_compose_log(bool includeComposeLog, string expectedStatus)
  {
    var runDir = Path.Combine(Path.GetTempPath(), "manual-evidence-" + Guid.NewGuid().ToString("N"));
    var raw = Path.Combine(runDir, "evidence", "raw");
    var status = Path.Combine(runDir, "evidence", "status");
    Directory.CreateDirectory(raw);
    Directory.CreateDirectory(status);
    try
    {
      File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "run-info.json"), Path.Combine(runDir, "run-info.json"));
      File.WriteAllText(Path.Combine(raw, "level-4-manual-scenarios.log"), """
        CASE T12 START
        CASE T12 RESULT PARTIAL API log unavailable
        CASE T12 END
        CASE T13 START
        CASE T13 RESULT PARTIAL API log unavailable
        CASE T13 END
        """);
      if (includeComposeLog)
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "api-compose.log"), Path.Combine(raw, "api-compose.log"));
      File.WriteAllText(Path.Combine(status, "level-4.exit"), "0");

      ReportWriter.WriteAll(runDir);

      var report = File.ReadAllText(Path.Combine(runDir, "04-manual-test-result.md"));
      Assert.Contains($"| T12 | {expectedStatus} |", report);
      Assert.Contains($"| T13 | {expectedStatus} |", report);
    }
    finally
    {
      Directory.Delete(runDir, recursive: true);
    }
  }

  [Fact]
  public void Unit_level_passes_only_when_every_skip_is_the_switch()
  {
    Assert.Equal("PASS", ReportWriter.EvaluateUnit(0, Clean).Status);
    Assert.Equal("FAIL", ReportWriter.EvaluateUnit(0, Clean with { SkipReasons = new Dictionary<string, int> { ["placeholder"] = 3 } }).Status);
    Assert.Equal("FAIL", ReportWriter.EvaluateUnit(1, Clean with { Failed = 1, FailedTests = ["X"] }).Status);
    Assert.Equal("FAIL", ReportWriter.EvaluateUnit(0, new TrxSummary(0, 0, 0, 0, new Dictionary<string, int>(), [])).Status);
  }

  [Fact]
  public void Integration_level_requires_zero_skipped_and_zero_failed()
  {
    Assert.Equal("PASS", ReportWriter.EvaluateIntegration(0, new TrxSummary(5, 5, 0, 0, new Dictionary<string, int>(), [])).Status);
    Assert.Equal("FAIL", ReportWriter.EvaluateIntegration(0, Clean).Status);
  }

  [Fact]
  public void Marked_levels_are_never_pass_without_every_expected_item()
  {
    var passed = new MarkedResult("T1", "PASS", "ok", []);

    Assert.Equal("PARTIAL", ReportWriter.Aggregate([passed], 0, ["T1", "T2"]).Status);
    Assert.Equal("PASS", ReportWriter.Aggregate([passed], 0, ["T1"]).Status);
    Assert.Equal("FAIL", ReportWriter.Aggregate([new MarkedResult("T1", "FAIL", "x", [])], 1, ["T1"]).Status);
    Assert.Equal("NOT RUN", ReportWriter.Aggregate([], 0).Status);
  }

  [Fact]
  public void WriteAll_reports_blocked_levels_with_a_reason_and_never_pass()
  {
    var runDir = Path.Combine(Path.GetTempPath(), "evidence-" + Guid.NewGuid().ToString("N"));
    var raw = Path.Combine(runDir, "evidence", "raw");
    var status = Path.Combine(runDir, "evidence", "status");
    Directory.CreateDirectory(raw);
    Directory.CreateDirectory(status);
    try
    {
      File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "run-info.json"), Path.Combine(runDir, "run-info.json"));
      File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "build-ok.log"), Path.Combine(raw, "level-0_build-test.log"));
      File.WriteAllText(Path.Combine(status, "level-0.exit"), "0");
      File.WriteAllText(Path.Combine(status, "level-3.blocked"), "server not reachable at http://localhost:5161");
      File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "manual-cases.log"), Path.Combine(raw, "level-4-manual-scenarios.log"));
      File.WriteAllText(Path.Combine(status, "level-4.exit"), "1");

      ReportWriter.WriteAll(runDir);

      Assert.Contains("**Result: PASS**", File.ReadAllText(Path.Combine(runDir, "00-build-test-result.md")));
      Assert.Contains("**Result: NOT RUN**", File.ReadAllText(Path.Combine(runDir, "01-unit-test-result.md")));
      var level3 = File.ReadAllText(Path.Combine(runDir, "03-agent-simulation-result.md"));
      Assert.Contains("**Result: BLOCKED** — server not reachable", level3);
      Assert.DoesNotContain("PASS", level3);
      var level4 = File.ReadAllText(Path.Combine(runDir, "04-manual-test-result.md"));
      Assert.Contains("**Result: FAIL**", level4);
      Assert.Contains("| T5 | NOT RUN | no marker in the log |", level4);
    }
    finally
    {
      Directory.Delete(runDir, recursive: true);
    }
  }
}
