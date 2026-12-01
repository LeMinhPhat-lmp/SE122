using EvidenceReport;
using Xunit;

namespace EvidenceReport.Tests;

public sealed class ParserTests
{
  private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", name));

  [Fact]
  public void Trx_counts_outcomes_and_skip_reasons()
  {
    var trx = TrxParser.Parse(Fixture("sample.trx"));

    Assert.Equal((5, 2, 1, 2), (trx.Total, trx.Passed, trx.Failed, trx.Skipped));
    Assert.Single(trx.FailedTests, "B.Breaks");
    Assert.Equal(1, trx.SkipReasons[ReportWriter.SwitchSkipReason]);
    Assert.Equal(1, trx.SkipReasons["Requires the B-05 SignalR flow harness."]);
  }

  [Fact]
  public void Build_log_reports_success_warnings_and_errors()
  {
    Assert.Equal(new BuildSummary(true, 0, 0), BuildLogParser.Parse(Fixture("build-ok.log")));
    Assert.Equal(new BuildSummary(false, 2, 1), BuildLogParser.Parse(Fixture("build-failed.log")));
  }

  [Fact]
  public void Markers_map_to_results_evidence_and_missing_results()
  {
    var results = MarkerParser.Parse(Fixture("manual-cases.log"), "CASE");

    Assert.Equal(["T1", "T2", "T3", "T12"], results.Select(result => result.Id));
    Assert.Equal("PASS", results[0].Status);
    Assert.Single(results[0].Evidence, "row: 3|TASK_TIMEOUT");
    Assert.Equal("BLOCKED", results[1].Status);
    Assert.Equal("NOT RUN", results[2].Status);   // started, never printed a RESULT marker
    Assert.Equal("FAIL", results[3].Status);
  }
}
