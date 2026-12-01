namespace AERS.AgentConsole.Demo;

/// <summary>One assertion of an act, with the observed value when it failed.</summary>
internal sealed record CheckResult(string Name, bool Passed, string Detail);

/// <summary>One line of the timeline of an act. <see cref="Ms"/> is relative to the start of the act.</summary>
internal sealed record TimelineEntry(long Ms, string Agent, string Event, Guid? TaskId, string? Capability, int? Depth);

/// <summary>
/// One node of the task tree. A <see cref="Rejected"/> node is a child call that AERS refused (no task exists, <see cref="TaskId"/> is null);
/// an <see cref="Orphan"/> node is an invocation whose parent was not observed.
/// </summary>
internal sealed record TreeNode(
  Guid? TaskId,
  string Agent,
  string Capability,
  int Depth,
  string Status,
  string? ErrorCode,
  bool Rejected,
  bool Orphan,
  IReadOnlyList<TreeNode> Children);

internal sealed record ActReport(
  string Id,
  string Title,
  string Expectation,
  Guid? RootTaskId,
  string RootStatus,
  string? RootErrorCode,
  IReadOnlyList<CheckResult> Checks,
  IReadOnlyList<TimelineEntry> Timeline,
  IReadOnlyList<TreeNode> Tree)
{
  /// <summary>An act passes only when it made at least one assertion and every assertion held.</summary>
  public bool Passed => Checks.Count > 0 && Checks.All(check => check.Passed);
}

internal sealed record ServerProfile(int? MaxRecursionDepth);

internal sealed record VerdictSummary(int Total, int Passed, int Failed, bool AllPassed);

internal sealed record DemoReport(
  string BaseUrl,
  string Domain,
  DateTimeOffset StartedAt,
  ServerProfile ServerProfile,
  IReadOnlyList<ActReport> Acts)
{
  public const string TraceNote = "The trace is collected client-side; AERS only relays.";

  public string Demo => "recursive";

  public string Note => TraceNote;

  public VerdictSummary Verdict
  {
    get
    {
      var passed = Acts.Count(act => act.Passed);
      return new VerdictSummary(Acts.Count, passed, Acts.Count - passed, Acts.Count > 0 && passed == Acts.Count);
    }
  }

  /// <summary>0 only when at least one act ran and every act matched its expectation; otherwise 1 (contract A82).</summary>
  public int ExitCode => Verdict.AllPassed ? 0 : 1;
}

/// <summary>Raised when the server runs with settings the demo cannot work with (maps to exit code 2 and a pointer to the demo profile).</summary>
internal sealed class ProfileMismatchException(string message) : Exception(message);

/// <summary>Mutable state of the act that is running.</summary>
internal sealed class ActRun(string id, string title, string expectation, DateTimeOffset startedAt)
{
  public string Id { get; } = id;
  public string Title { get; } = title;
  public string Expectation { get; } = expectation;
  public DateTimeOffset StartedAt { get; } = startedAt;
  public Guid? RootTaskId { get; set; }
  public string RootCapability { get; set; } = "";
  public string RootStatus { get; set; } = "unknown";
  public string? RootErrorCode { get; set; }
  public List<CheckResult> Checks { get; } = [];
  public List<TimelineEntry> Events { get; } = [];

  public void Check(string name, bool passed, string detail = "") => Checks.Add(new CheckResult(name, passed, passed ? "" : detail));
}
