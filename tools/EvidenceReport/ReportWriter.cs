using System.Text;
using System.Text.Json;

namespace EvidenceReport;

public sealed record LevelOutcome(string Status, string Reason);

/// <summary>Builds the eight normalized reports (levels 0-7). A level is PASS only with direct evidence in its raw log.</summary>
public static class ReportWriter
{
  public const string SwitchSkipReason = "Set AERS_RUN_INTEGRATION_TESTS=1 to run Docker-backed tests.";

  public static readonly string[] ExpectedCases = ["T1", "T2", "T3", "T4", "T5", "T6", "T7", "T8", "T9", "T10", "T11", "T12", "T13"];

  public static readonly string[] ExpectedScenarios =
  [
    "async-ab", "caller-offline", "timeout", "target-reconnect", "target-vanishes", "child-deadline",
    "chain-abc", "cycle", "self-call", "depth", "rate-limit", "cross-domain", "revoked-key", "orphan-root",
    "jobhunt-register", "jobhunt-search", "jobhunt-recommend", "jobhunt-loopback"
  ];

  public static void WriteAll(string runDir)
  {
    var info = JsonDocument.Parse(File.ReadAllText(Path.Combine(runDir, "run-info.json"))).RootElement;
    var raw = Path.Combine(runDir, "evidence", "raw");
    var status = Path.Combine(runDir, "evidence", "status");

    Write(runDir, "00-build-test-result.md", Level0(info, raw, status));
    Write(runDir, "01-unit-test-result.md", Level1(info, raw, status));
    Write(runDir, "02-integration-test-result.md", Level2(info, raw, status));
    Write(runDir, "03-agent-simulation-result.md", Level3(info, raw, status));
    Write(runDir, "04-manual-test-result.md", Level4(info, raw, status));
    Write(runDir, "05-compose-smoke-result.md", Level5(info, raw, status));
    Write(runDir, "06-failure-drill-result.md", Level6(info, raw, status));
    Write(runDir, "07-recursive-demo-result.md", Level7(info, raw, status));
  }

  private static void Write(string runDir, string name, string content) => File.WriteAllText(Path.Combine(runDir, name), content);

  // ---- level status ---------------------------------------------------------------------------------------------------

  /// <summary>Returns BLOCKED or NOT RUN when the level did not execute, otherwise null and the exit code.</summary>
  public static (LevelOutcome? NotExecuted, int ExitCode) Execution(string statusDir, int level)
  {
    var blocked = Path.Combine(statusDir, $"level-{level}.blocked");
    if (File.Exists(blocked))
      return (new LevelOutcome("BLOCKED", File.ReadAllText(blocked).Trim()), -1);

    var exit = Path.Combine(statusDir, $"level-{level}.exit");
    if (!File.Exists(exit))
      return (new LevelOutcome("NOT RUN", "the level was not requested (--levels)"), -1);

    return (null, int.Parse(File.ReadAllText(exit).Trim()));
  }

  public static LevelOutcome EvaluateBuild(int exitCode, BuildSummary build) =>
    exitCode == 0 && build.Succeeded
      ? new LevelOutcome("PASS", $"build succeeded, {build.Warnings} warning(s), {build.Errors} error(s)")
      : new LevelOutcome("FAIL", $"exit code {exitCode}, succeeded={build.Succeeded}, {build.Errors} error(s)");

  public static LevelOutcome EvaluateUnit(int exitCode, TrxSummary trx)
  {
    var foreign = trx.SkipReasons.Keys.Where(reason => reason != SwitchSkipReason).ToList();
    if (trx.Total == 0)
      return new LevelOutcome("FAIL", "the trx file contains no test results");
    if (exitCode != 0 || trx.Failed > 0)
      return new LevelOutcome("FAIL", $"{trx.Failed} test(s) failed (exit code {exitCode})");
    if (foreign.Count > 0)
      return new LevelOutcome("FAIL", $"skipped for a reason other than the integration switch: {string.Join("; ", foreign)}");

    return new LevelOutcome("PASS", $"{trx.Passed} passed, {trx.Skipped} skipped by the integration switch only");
  }

  public static LevelOutcome EvaluateIntegration(int exitCode, TrxSummary trx)
  {
    if (trx.Total == 0)
      return new LevelOutcome("FAIL", "the trx file contains no test results");
    if (exitCode != 0 || trx.Failed > 0)
      return new LevelOutcome("FAIL", $"{trx.Failed} test(s) failed (exit code {exitCode})");
    if (trx.Skipped > 0)
      return new LevelOutcome("FAIL", $"{trx.Skipped} test(s) were skipped although the switch was on");

    return new LevelOutcome("PASS", $"{trx.Passed} passed, 0 failed, 0 skipped");
  }

  public static LevelOutcome Aggregate(IReadOnlyList<MarkedResult> results, int exitCode, IReadOnlyList<string>? expected = null)
  {
    var missing = (expected ?? []).Where(id => results.All(result => result.Id != id)).ToList();
    if (results.Any(result => result.Status == "FAIL") || exitCode != 0)
      return new LevelOutcome("FAIL", $"{results.Count(result => result.Status == "FAIL")} failed item(s), exit code {exitCode}");
    if (results.Count == 0)
      return new LevelOutcome("NOT RUN", "the log contains no result markers");
    if (missing.Count > 0 || results.Any(result => result.Status is "NOT RUN" or "BLOCKED" or "PARTIAL" or "SKIP" or "UNVERIFIED"))
      return new LevelOutcome("PARTIAL", $"not every item has direct evidence{(missing.Count > 0 ? $"; missing: {string.Join(", ", missing)}" : string.Empty)}");

    return new LevelOutcome("PASS", $"{results.Count} item(s) with direct evidence");
  }

  // ---- reports --------------------------------------------------------------------------------------------------------

  private static string Header(string title, JsonElement info, LevelOutcome outcome, string? log)
  {
    var builder = new StringBuilder();
    builder.AppendLine($"# {title}").AppendLine();
    builder.AppendLine($"**Result: {outcome.Status}** — {outcome.Reason}").AppendLine();
    builder.AppendLine("| Field | Value |").AppendLine("|---|---|");
    builder.AppendLine($"| Run id | {info.GetProperty("runId").GetString()} |");
    builder.AppendLine($"| Date (UTC) | {info.GetProperty("dateUtc").GetString()} |");
    builder.AppendLine($"| Git commit | {info.GetProperty("gitCommit").GetString()} (dirty: {info.GetProperty("gitDirty").GetBoolean()}) |");
    builder.AppendLine($"| OS | {info.GetProperty("os").GetString()} |");
    builder.AppendLine($"| dotnet | {info.GetProperty("dotnetVersion").GetString()} |");
    builder.AppendLine($"| Container engine | {info.GetProperty("containerEngine").GetString()} {info.GetProperty("containerEngineVersion").GetString()} |");
    builder.AppendLine($"| Server | {info.GetProperty("server").GetString()} at {info.GetProperty("serverBaseUrl").GetString()} (settings: {info.GetProperty("serverSettings").GetString()}) |");
    builder.AppendLine($"| Raw log | {(log is null ? "none" : $"`evidence/raw/{log}`")} |").AppendLine();
    return builder.ToString();
  }

  private static string ReadOrEmpty(string path) => File.Exists(path) ? File.ReadAllText(path) : string.Empty;

  private static string Level0(JsonElement info, string raw, string status)
  {
    var (skipped, exit) = Execution(status, 0);
    var outcome = skipped ?? EvaluateBuild(exit, BuildLogParser.Parse(ReadOrEmpty(Path.Combine(raw, "level-0_build-test.log"))));
    return Header("Level 0 — Build", info, outcome, "level-0_build-test.log");
  }

  private static string TrxReport(string title, JsonElement info, string raw, string status, int level, string logName, Func<int, TrxSummary, LevelOutcome> evaluate)
  {
    var (skipped, exit) = Execution(status, level);
    if (skipped is not null)
      return Header(title, info, skipped, null);

    var trxFiles = Directory.Exists(Path.Combine(raw, $"trx-level-{level}"))
      ? Directory.GetFiles(Path.Combine(raw, $"trx-level-{level}"), "*.trx").OrderBy(f => f, StringComparer.Ordinal).ToArray()
      : [];
    if (trxFiles.Length == 0)
      return Header(title, info, new LevelOutcome("FAIL", "no trx file was produced"), logName);

    var trx = MergeTrx(trxFiles.Select(file => TrxParser.Parse(File.ReadAllText(file))).ToList());
    var builder = new StringBuilder(Header(title, info, evaluate(exit, trx), logName));
    builder.AppendLine("| Total | Passed | Failed | Skipped |").AppendLine("|---|---|---|---|");
    builder.AppendLine($"| {trx.Total} | {trx.Passed} | {trx.Failed} | {trx.Skipped} |").AppendLine();
    if (trx.SkipReasons.Count > 0)
    {
      builder.AppendLine("Skip reasons:").AppendLine();
      foreach (var (reason, count) in trx.SkipReasons)
        builder.AppendLine($"- {count} × {reason}");
      builder.AppendLine();
    }

    if (trx.FailedTests.Count > 0)
    {
      builder.AppendLine("Failed tests:").AppendLine();
      foreach (var name in trx.FailedTests)
        builder.AppendLine($"- {name}");
    }

    return builder.ToString();
  }

  private static string Level1(JsonElement info, string raw, string status) =>
    TrxReport("Level 1 — Unit tests (no integration switch)", info, raw, status, 1, "level-1_unit-test.log", EvaluateUnit);

  private static string Level2(JsonElement info, string raw, string status) =>
    TrxReport("Level 2 — Integration tests (AERS_RUN_INTEGRATION_TESTS=1)", info, raw, status, 2, "level-2_integration-test.log", EvaluateIntegration);

  private static string Level3(JsonElement info, string raw, string status) =>
    MarkedReport(
      "Level 3 — Agent simulation",
      info,
      raw,
      status,
      3,
      "level-3-agent-simulation.log",
      ScenarioLogParser.Parse,
      [.. ExpectedScenarios, "S9-jobhunt"]);

  private static string MarkedReport(
    string title,
    JsonElement info,
    string raw,
    string status,
    int level,
    string logName,
    string kind,
    IReadOnlyList<string>? expected) =>
    MarkedReport(title, info, raw, status, level, logName, log => MarkerParser.Parse(log, kind), expected);

  private static string MarkedReport(
    string title,
    JsonElement info,
    string raw,
    string status,
    int level,
    string logName,
    Func<string, IReadOnlyList<MarkedResult>> parse,
    IReadOnlyList<string>? expected)
  {
    var (skipped, exit) = Execution(status, level);
    if (skipped is not null)
      return Header(title, info, skipped, null);

    var results = parse(ReadOrEmpty(Path.Combine(raw, logName)));
    var builder = new StringBuilder(Header(title, info, Aggregate(results, exit, expected), logName));
    builder.AppendLine("| Item | Result | Reason |").AppendLine("|---|---|---|");
    foreach (var id in (expected ?? []).Concat(results.Select(result => result.Id)).Distinct())
    {
      var result = results.FirstOrDefault(item => item.Id == id);
      builder.AppendLine(result is null
        ? $"| {id} | NOT RUN | no marker in the log |"
        : $"| {id} | {result.Status} | {result.Reason.Replace("|", "\\|")} |");
    }

    foreach (var result in results.Where(item => item.Evidence.Count > 0))
    {
      builder.AppendLine().AppendLine($"### {result.Id} evidence").AppendLine();
      foreach (var line in result.Evidence)
        builder.AppendLine($"- {line}");
    }

    return builder.ToString();
  }

  public const int ExpectedDemoRows = 7;

  /// <summary>PASS only with exit code 0, typed JSON verdict with total=7, allPassed=true, and acts 1,2,3,4,5a,5b,5c all passed; anything else is FAIL.</summary>
  public static LevelOutcome EvaluateDemo(int exitCode, DemoSummary demo)
  {
    if (!demo.Parsed)
      return new LevelOutcome("FAIL", $"no valid typed demo JSON verdict found in the log (exit code {exitCode})");
    if (exitCode != 0 || demo.Rows != ExpectedDemoRows || !demo.AllPassed || demo.MissingActIds.Count > 0 || demo.FailedActIds.Count > 0)
    {
      var details = new List<string> { $"{demo.Passed} of {demo.Rows} row(s) PASS (expected {ExpectedDemoRows}, exit code {exitCode})" };
      if (demo.MissingActIds.Count > 0)
        details.Add($"missing acts: {string.Join(", ", demo.MissingActIds)}");
      if (demo.FailedActIds.Count > 0)
        details.Add($"failed acts: {string.Join(", ", demo.FailedActIds)}");
      return new LevelOutcome("FAIL", string.Join("; ", details));
    }

    return new LevelOutcome("PASS", $"{demo.Passed} of {ExpectedDemoRows} verdict rows PASS (1, 2, 3, 4, 5a, 5b, 5c)");
  }

  private static TrxSummary MergeTrx(IReadOnlyList<TrxSummary> summaries)
  {
    if (summaries.Count == 1)
      return summaries[0];
    var reasons = new Dictionary<string, int>(StringComparer.Ordinal);
    var failed = new List<string>();
    int total = 0, passed = 0, failedCount = 0, skipped = 0;
    foreach (var summary in summaries)
    {
      total += summary.Total;
      passed += summary.Passed;
      failedCount += summary.Failed;
      skipped += summary.Skipped;
      failed.AddRange(summary.FailedTests);
      foreach (var (reason, count) in summary.SkipReasons)
        reasons[reason] = reasons.GetValueOrDefault(reason) + count;
    }

    return new TrxSummary(total, passed, failedCount, skipped, reasons, failed);
  }

  private static string Level5(JsonElement info, string raw, string status) =>
    MarkedReport("Level 5 — Compose smoke", info, raw, status, 5, "level-5-compose-smoke.log", "STEP", ["compose-smoke"]);

  private static string Level6(JsonElement info, string raw, string status) =>
    MarkedReport("Level 6 — Failure drills", info, raw, status, 6, "level-6-failure-drill.log", "STEP", ["failure-drill"]);

  private static string Level7(JsonElement info, string raw, string status)
  {
    var (skipped, exit) = Execution(status, 7);
    if (skipped is not null)
      return Header("Level 7 — Recursive demo", info, skipped, null);

    var demo = DemoParser.Parse(ReadOrEmpty(Path.Combine(raw, "level-7-recursive-demo.log")));
    return Header("Level 7 — Recursive demo", info, EvaluateDemo(exit, demo), "level-7-recursive-demo.log");
  }

  private static IReadOnlyList<MarkedResult> ManualCaseResults(string log, string apiLogPath)
  {
    var results = MarkerParser.Parse(log, "CASE");
    if (!File.Exists(apiLogPath))
      return results;

    var apiLog = File.ReadAllText(apiLogPath);
    return results.Select(result =>
    {
      if (result.Status != "PARTIAL" || result.Id is not ("T12" or "T13"))
        return result;

      var hasEvent = result.Id == "T12"
        ? apiLog.Contains("Authentication failed:", StringComparison.Ordinal)
        : apiLog.Contains("violates the outputSchema", StringComparison.Ordinal);
      return hasEvent
        ? result with { Status = "PASS", Reason = "expected API event found in captured Compose log" }
        : result with { Status = "FAIL", Reason = "expected API event missing from captured Compose log" };
    }).ToList();
  }

  private static string Level4(JsonElement info, string raw, string status) =>
    MarkedReport(
      "Level 4 — Manual cases T1–T13 (scripted)",
      info,
      raw,
      status,
      4,
      "level-4-manual-scenarios.log",
      log => ManualCaseResults(log, Path.Combine(raw, "api-compose.log")),
      ExpectedCases);
}
