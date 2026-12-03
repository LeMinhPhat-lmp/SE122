using System.Collections.Concurrent;
using System.Text.Json;
using AERS.AgentClient;
using AERS.ReferenceAgents;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AERS.UnitTests.Recursion;

/// <summary>
/// IT_W11_20 to IT_W11_45 (task T-07, contract A85): the recursion rules with real agents over the real hub, PostgreSQL and
/// Redis. Every test reads the task rows, history and audit events from PostgreSQL and the runtime-state TTLs from Redis
/// (<see cref="ChainHarness.AssertInvariantsAsync"/>); waits are polling with a bounded timeout.
/// </summary>
[Collection("Discovery integration")]
public sealed class RecursiveMatrixIntegrationTests(DiscoveryIntegrationFixture fixture)
{
  private const string Hop = ChainHarness.HopCapability;

  private static readonly object DotnetSearch = new { keywords = new[] { "dotnet" } };
  private static readonly object DotnetRecommendation = new { cvText = "Senior C# developer with dotnet, SQL and Docker experience.", keywords = new[] { "dotnet" } };
  private static readonly object LoopbackRecommendation = new { cvText = "Integration engineer with loopback experience.", keywords = new[] { "loopback" } };

  private Task<ChainHarness> NewAsync(IReadOnlyDictionary<string, string?>? profile = null) => ChainHarness.CreateAsync(fixture, profile);

  private static AgentTask Only(IEnumerable<AgentTask> rows, Func<AgentTask, bool> predicate, string what)
  {
    var matches = rows.Where(predicate).ToList();
    Assert.True(matches.Count == 1, $"expected exactly one task for {what}, found {matches.Count}");
    return matches[0];
  }

  private static JsonElement Details(AgentTask row) =>
    row.Error?.Details ?? throw new Xunit.Sdk.XunitException($"task {row.Id} has no error details");

  private static string? DetailString(AgentTask row, string name) =>
    Details(row).TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

  private static JsonElement Details(TaskOutcome outcome) =>
    outcome.Error?.Details ?? throw new Xunit.Sdk.XunitException("the outcome has no error details");

  // ---- chain lengths with the reference agents -----------------------------------------------------------------------

  [DockerFact]
  public async Task IT_W11_20_ChainLength2_CallerToCompanyResearch()
  {
    await using var h = await NewAsync();
    await h.StartReferenceAsync("company-research");
    await h.StartHopAsync(new HopSpec("caller"));

    var call = await h.CallAsync("caller", "company-research", CompanyResearchAgent.Capability, new { companyName = "Acme" });

    Assert.Equal("completed", call.Outcome.Status);
    var rows = await h.TerminalTreeAsync(call.TaskId, 1);
    var root = rows[0];
    Assert.Equal(h.IdOf("company-research"), root.TargetAgentId);
    Assert.Equal(AgentTaskStatus.Completed, root.Status);
    await h.AssertInvariantsAsync(rows);
  }

  [DockerFact]
  public async Task IT_W11_21_ChainLength3_CallerToJobSearchToCompanyResearch()
  {
    await using var h = await NewAsync();
    await h.StartReferenceAsync("company-research");
    await h.StartReferenceAsync("job-search");
    await h.StartHopAsync(new HopSpec("caller"));

    var call = await h.CallAsync("caller", "job-search", JobSearchAgent.Capability, DotnetSearch);

    Assert.Equal("completed", call.Outcome.Status);
    var submitted = h.Trace.ChildCalls.Count(child => child.ParentTaskId == call.TaskId);
    Assert.InRange(submitted, 1, JobSearchAgent.MaxEnrichedCompanies);
    var rows = await h.TerminalTreeAsync(call.TaskId, 1 + submitted);
    var children = rows.Where(row => row.ParentTaskId == call.TaskId).ToList();
    Assert.All(children, child =>
    {
      Assert.Equal(CompanyResearchAgent.Capability, child.CapabilityName);
      Assert.Equal(1, child.Depth);
      Assert.Equal(AgentTaskStatus.Completed, child.Status);
      Assert.Equal([h.IdOf("caller"), h.IdOf("job-search")], child.AncestorChain);
    });
    await h.AssertInvariantsAsync(rows);
  }

  [DockerFact]
  public async Task IT_W11_22_ChainLength4_CallerToRecommendationToJobSearchToCompanyResearch()
  {
    await using var h = await NewAsync();
    await h.StartReferenceAsync("company-research");
    await h.StartReferenceAsync("cv-analysis");
    await h.StartReferenceAsync("job-search");
    await h.StartReferenceAsync("recommendation");
    await h.StartHopAsync(new HopSpec("caller"));

    var call = await h.CallAsync("caller", "recommendation", RecommendationAgent.Capability, DotnetRecommendation);

    Assert.Equal("completed", call.Outcome.Status);
    var rows = await h.RowsAsync(call.TaskId);
    var search = Only(rows, row => row.CapabilityName == JobSearchAgent.Capability, "search_jobs");
    var cv = Only(rows, row => row.CapabilityName == CvAnalysisAgent.Capability, "analyze_cv");
    rows = await h.TerminalTreeAsync(call.TaskId, rows.Count);
    var research = rows.Where(row => row.CapabilityName == CompanyResearchAgent.Capability).ToList();
    Assert.NotEmpty(research);
    Assert.All(research, item =>
    {
      Assert.Equal(search.Id, item.ParentTaskId);
      Assert.Equal(2, item.Depth);
      Assert.Equal([h.IdOf("caller"), h.IdOf("recommendation"), h.IdOf("job-search")], item.AncestorChain);
    });
    Assert.Equal(1, search.Depth);
    Assert.Equal(1, cv.Depth);
    Assert.Equal(call.TaskId, search.ParentTaskId);
    Assert.Equal(call.TaskId, cv.ParentTaskId);
    await h.AssertInvariantsAsync(rows);
  }

  // ---- parallel fan-out -----------------------------------------------------------------------------------------------

  [DockerFact]
  public async Task IT_W11_23_ParallelFanOut_ChildrenRunConcurrently()
  {
    await using var h = await NewAsync();
    h.Barrier("meet", 2);
    await h.StartHopAsync(new HopSpec("B", HopKind.Barrier, BarrierName: "meet"));
    await h.StartHopAsync(new HopSpec("C", HopKind.Barrier, BarrierName: "meet"));
    await h.StartHopAsync(new HopSpec("M", HopKind.Forward, [new HopCall("B"), new HopCall("C")], Parallel: true));
    await h.StartHopAsync(new HopSpec("caller"));

    // Both children wait for each other, so the chain can only complete when they run at the same time.
    var call = await h.CallAsync("caller", "M", Hop, new { });

    Assert.Equal("completed", call.Outcome.Status);
    var rows = await h.TerminalTreeAsync(call.TaskId, 3);
    var children = rows.Where(row => row.ParentTaskId == call.TaskId).ToList();
    Assert.Equal(2, children.Count);
    Assert.True(children.Max(child => child.CreatedAt) < children.Min(child => child.CompletedAt), "both children exist before either completes");
    await h.AssertInvariantsAsync(rows);
  }

  [DockerFact]
  public async Task IT_W11_24_ParallelFanOut_ChildrenCompleteIndependently()
  {
    await using var h = await NewAsync();
    await h.StartHopAsync(new HopSpec("B"));
    await h.StartHopAsync(new HopSpec("C", HopKind.Slow, Delay: TimeSpan.FromMilliseconds(600)));
    await h.StartHopAsync(new HopSpec("M", HopKind.Forward, [new HopCall("B"), new HopCall("C")], Parallel: true));
    await h.StartHopAsync(new HopSpec("caller"));

    var call = await h.CallAsync("caller", "M", Hop, new { });

    Assert.Equal("completed", call.Outcome.Status);
    var rows = await h.TerminalTreeAsync(call.TaskId, 3);
    var fast = Only(rows, row => row.TargetAgentId == h.IdOf("B"), "B");
    var slow = Only(rows, row => row.TargetAgentId == h.IdOf("C"), "C");
    var root = Only(rows, row => row.Id == call.TaskId, "root");
    Assert.True(fast.CompletedAt < slow.CompletedAt, "the fast child completes without waiting for the slow one");
    Assert.True(slow.CompletedAt <= root.CompletedAt, "the parent completes after its slowest child");
    await h.AssertInvariantsAsync(rows);
  }

  // ---- cycles, named after the topology -------------------------------------------------------------------------------

  [DockerFact]
  public async Task IT_W11_25_Cycle_A_A_RootSelfCallIsRejected()
  {
    await using var h = await NewAsync();
    await h.StartHopAsync(new HopSpec("A"));

    var rejection = await Assert.ThrowsAsync<AersApiException>(() => h.CallAsync("A", "A", Hop, new { }));

    Assert.Equal("CYCLE_DETECTED", rejection.Code);
    var selfCaller = h.IdOf("A");
    Assert.Equal(0, await h.Server.QueryDbAsync(db => db.AgentTasks.CountAsync(task => task.CallerAgentId == selfCaller)));
    Assert.Equal(1, await h.CountAuditAsync("policy.rejected", h.IdOf("A"), "CYCLE_DETECTED"));
    Assert.Equal(0, await h.CountAuditAsync("task.created", h.IdOf("A")));
  }

  [DockerFact]
  public async Task IT_W11_26_Cycle_A_B_A_IsRejected()
  {
    await using var h = await NewAsync();
    await h.StartHopAsync(new HopSpec("A"));
    await h.StartHopAsync(new HopSpec("B", HopKind.Forward, [new HopCall("A")]));

    var call = await h.CallAsync("A", "B", Hop, new { });

    Assert.Equal("failed", call.Outcome.Status);
    Assert.Equal("CYCLE_DETECTED", call.Outcome.Error!.Code);
    var rows = await h.TerminalTreeAsync(call.TaskId, 1);
    Assert.Equal(AgentTaskStatus.Failed, rows[0].Status);
    Assert.Equal("CYCLE_DETECTED", rows[0].Error!.Code);
    Assert.Equal(1, await h.CountAuditAsync("policy.rejected", h.IdOf("B"), "CYCLE_DETECTED"));
    Assert.Equal(0, await h.CountAuditAsync("task.created", h.IdOf("B")));
    await h.AssertInvariantsAsync(rows);
  }

  [DockerFact]
  public async Task IT_W11_27_Cycle_A_B_C_A_IsRejected()
  {
    await using var h = await NewAsync();
    await h.StartHopAsync(new HopSpec("A"));
    await h.StartHopAsync(new HopSpec("C", HopKind.Forward, [new HopCall("A")]));
    await h.StartHopAsync(new HopSpec("B", HopKind.Forward, [new HopCall("C")]));

    var call = await h.CallAsync("A", "B", Hop, new { });

    Assert.Equal("CYCLE_DETECTED", call.Outcome.Error!.Code);
    var rows = await h.TerminalTreeAsync(call.TaskId, 2);
    Assert.All(rows, row => Assert.Equal("CYCLE_DETECTED", row.Error!.Code));
    Assert.Equal(1, await h.CountAuditAsync("policy.rejected", h.IdOf("C"), "CYCLE_DETECTED"));
    Assert.Equal([h.IdOf("A"), h.IdOf("B")], Only(rows, row => row.Depth == 1, "the second task").AncestorChain);
    await h.AssertInvariantsAsync(rows);
  }

  [DockerFact]
  public async Task IT_W11_28_Cycle_A_B_C_B_IsRejected()
  {
    await using var h = await NewAsync();
    await h.StartHopAsync(new HopSpec("A"));
    await h.StartHopAsync(new HopSpec("C", HopKind.Forward, [new HopCall("B")]));
    await h.StartHopAsync(new HopSpec("B", HopKind.Forward, [new HopCall("C")]));

    // A -> B -> C -> B: B is in C's ancestor chain [A, B], so the last call is rejected.
    var call = await h.CallAsync("A", "B", Hop, new { });

    Assert.Equal("CYCLE_DETECTED", call.Outcome.Error!.Code);
    var rows = await h.TerminalTreeAsync(call.TaskId, 2);
    Assert.Equal(1, await h.CountAuditAsync("policy.rejected", h.IdOf("C"), "CYCLE_DETECTED"));
    var rejectedCaller = h.IdOf("C");
    Assert.Equal(0, await h.Server.QueryDbAsync(db => db.AgentTasks.CountAsync(task => task.CallerAgentId == rejectedCaller)));
    await h.AssertInvariantsAsync(rows);
  }

  [DockerFact]
  public async Task IT_W11_29_Cycle_A_B_B_SelfCallInsideChainIsRejected()
  {
    await using var h = await NewAsync();
    await h.StartHopAsync(new HopSpec("A"));
    await h.StartHopAsync(new HopSpec("B", HopKind.Forward, [new HopCall("B")]));

    var call = await h.CallAsync("A", "B", Hop, new { });

    Assert.Equal("CYCLE_DETECTED", call.Outcome.Error!.Code);
    var rows = await h.TerminalTreeAsync(call.TaskId, 1);
    Assert.Equal(1, await h.CountAuditAsync("policy.rejected", h.IdOf("B"), "CYCLE_DETECTED"));
    await h.AssertInvariantsAsync(rows);
  }

  // ---- two non-cycles that must pass ----------------------------------------------------------------------------------

  [DockerFact]
  public async Task IT_W11_30_NotACycle_SiblingBranchesCallTheSameAgentConcurrently()
  {
    await using var h = await NewAsync();
    await h.StartHopAsync(new HopSpec("D"));
    await h.StartHopAsync(new HopSpec("B", HopKind.Forward, [new HopCall("D")]));
    await h.StartHopAsync(new HopSpec("C", HopKind.Forward, [new HopCall("D")]));
    await h.StartHopAsync(new HopSpec("M", HopKind.Forward, [new HopCall("B"), new HopCall("C")], Parallel: true));
    await h.StartHopAsync(new HopSpec("caller"));

    var call = await h.CallAsync("caller", "M", Hop, new { });

    Assert.Equal("completed", call.Outcome.Status);
    var rows = await h.TerminalTreeAsync(call.TaskId, 5);
    var toD = rows.Where(row => row.TargetAgentId == h.IdOf("D")).ToList();
    Assert.Equal(2, toD.Count);
    Assert.Equal(2, toD.Select(row => row.ParentTaskId).Distinct().Count());
    Assert.Contains(toD, row => row.AncestorChain.SequenceEqual([h.IdOf("caller"), h.IdOf("M"), h.IdOf("B")]));
    Assert.Contains(toD, row => row.AncestorChain.SequenceEqual([h.IdOf("caller"), h.IdOf("M"), h.IdOf("C")]));
    foreach (var name in new[] { "caller", "M", "B", "C", "D" })
      Assert.Equal(0, await h.CountAuditAsync("policy.rejected", h.IdOf(name)));
    await h.AssertInvariantsAsync(rows);
  }

  [DockerFact]
  public async Task IT_W11_31_NotACycle_SameAgentAppearsInTwoSequentialBranches()
  {
    await using var h = await NewAsync();
    await h.StartHopAsync(new HopSpec("D"));
    await h.StartHopAsync(new HopSpec("B", HopKind.Forward, [new HopCall("D")]));
    await h.StartHopAsync(new HopSpec("C", HopKind.Forward, [new HopCall("D")]));
    await h.StartHopAsync(new HopSpec("M", HopKind.Forward, [new HopCall("B"), new HopCall("C")]));
    await h.StartHopAsync(new HopSpec("caller"));

    var call = await h.CallAsync("caller", "M", Hop, new { });

    Assert.Equal("completed", call.Outcome.Status);
    var rows = await h.TerminalTreeAsync(call.TaskId, 5);
    var branchB = Only(rows, row => row.TargetAgentId == h.IdOf("B"), "B");
    var branchC = Only(rows, row => row.TargetAgentId == h.IdOf("C"), "C");
    Assert.True(branchB.CompletedAt <= branchC.CreatedAt, "the second branch starts after the first one completed");
    Assert.Equal(2, rows.Count(row => row.TargetAgentId == h.IdOf("D")));
    Assert.Equal(0, await h.CountAuditAsync("policy.rejected", h.IdOf("M")));
    await h.AssertInvariantsAsync(rows);
  }

  // ---- depth boundary (MaxRecursionDepth = 3) ---------------------------------------------------------------------------

  [DockerFact]
  public async Task IT_W11_32_Depth_LastTaskExactlyAtTheLimitCompletes()
  {
    await using var h = await NewAsync();
    await h.StartLinearChainAsync(4);
    await h.StartHopAsync(new HopSpec("caller"));

    var call = await h.CallAsync("caller", "chain-1", "chain", new { });

    Assert.Equal("completed", call.Outcome.Status);
    var rows = await h.TerminalTreeAsync(call.TaskId, 4);
    Assert.Equal(new[] { 0, 1, 2, 3 }, rows.Select(row => row.Depth).OrderBy(depth => depth).ToArray());
    Assert.All(rows, row => Assert.Equal(AgentTaskStatus.Completed, row.Status));
    for (var index = 1; index <= 4; index++)
      Assert.Equal(0, await h.CountAuditAsync("policy.rejected", h.IdOf($"chain-{index}")));
    await h.AssertInvariantsAsync(rows);
  }

  [DockerFact]
  public async Task IT_W11_33_Depth_OneAboveTheLimitIsRejectedWithoutARow()
  {
    await using var h = await NewAsync();
    await h.StartLinearChainAsync(5);
    await h.StartHopAsync(new HopSpec("caller"));

    var call = await h.CallAsync("caller", "chain-1", "chain", new { });

    Assert.Equal("failed", call.Outcome.Status);
    Assert.Equal("DEPTH_EXCEEDED", call.Outcome.Error!.Code);
    Assert.Equal(3, Details(call.Outcome).GetProperty("maxDepth").GetInt32());
    Assert.Equal(4, Details(call.Outcome).GetProperty("depth").GetInt32());
    var rows = await h.TerminalTreeAsync(call.TaskId, 4);
    Assert.Equal(3, rows.Max(row => row.Depth));
    Assert.All(rows, row =>
    {
      Assert.Equal(AgentTaskStatus.Failed, row.Status);
      Assert.Equal("DEPTH_EXCEEDED", row.Error!.Code);
    });
    Assert.Equal(1, await h.CountAuditAsync("policy.rejected", h.IdOf("chain-4"), "DEPTH_EXCEEDED"));
    Assert.Equal(0, await h.CountAuditAsync("task.created", h.IdOf("chain-4")));
    await h.AssertInvariantsAsync(rows);
  }

  // ---- failure propagation (A78) ------------------------------------------------------------------------------------------

  [DockerFact]
  public async Task IT_W11_34_Failure_UpstreamFailedThroughThreeLevelsKeepsTheChildCode()
  {
    await using var h = await NewAsync();
    await h.StartReferenceAsync("company-research");
    await h.StartReferenceAsync("cv-analysis");
    await h.StartReferenceAsync("job-search");
    await h.StartReferenceAsync("recommendation");
    await h.StartHopAsync(new HopSpec("caller"));

    var call = await h.CallAsync("caller", "recommendation", RecommendationAgent.Capability, LoopbackRecommendation);

    Assert.Equal("failed", call.Outcome.Status);
    Assert.Equal("UPSTREAM_FAILED", call.Outcome.Error!.Code);
    var rows = await h.RowsAsync(call.TaskId);
    rows = await h.TerminalTreeAsync(call.TaskId, rows.Count);
    var root = Only(rows, row => row.Id == call.TaskId, "root (Recommendation)");
    var middle = Only(rows, row => row.CapabilityName == JobSearchAgent.Capability, "Job Search");
    var leaf = Only(rows, row => row.CapabilityName == CompanyResearchAgent.Capability && row.Status == AgentTaskStatus.Failed, "failed Company Research");

    Assert.Equal("UPSTREAM_FAILED", root.Error!.Code);
    Assert.Equal("UPSTREAM_FAILED", DetailString(root, "childCode"));
    Assert.Equal(middle.Id.ToString(), DetailString(root, "childTaskId"));
    Assert.Equal("UPSTREAM_FAILED", middle.Error!.Code);
    Assert.Equal("UPSTREAM_FAILED", DetailString(middle, "childCode"));
    Assert.Equal(leaf.Id.ToString(), DetailString(middle, "childTaskId"));
    Assert.Equal("UPSTREAM_FAILED", leaf.Error!.Code);
    Assert.Equal("CYCLE_DETECTED", DetailString(leaf, "childCode"));
    Assert.False(Details(leaf).TryGetProperty("childTaskId", out var childTaskId) && childTaskId.ValueKind == JsonValueKind.String,
      "the level whose child was rejected has no child task id");
    Assert.Equal(1, await h.CountAuditAsync("policy.rejected", h.IdOf("company-research"), "CYCLE_DETECTED"));
    await h.AssertInvariantsAsync(rows);
  }

  [DockerFact]
  public async Task IT_W11_35_Failure_OrdinaryEnrichmentFailureIsSkippedAndSearchCompletes()
  {
    await using var h = await NewAsync();
    await h.StartHopAsync(new HopSpec("company-stub", HopKind.Fail, FailureCode: "COMPANY_SERVICE_DOWN", Capability: CompanyResearchAgent.Capability));
    await h.StartReferenceAsync("job-search");
    await h.StartHopAsync(new HopSpec("caller"));

    var call = await h.CallAsync("caller", "job-search", JobSearchAgent.Capability, DotnetSearch);

    Assert.Equal("completed", call.Outcome.Status);
    var jobs = call.Outcome.Output!.Value.GetProperty("jobs").EnumerateArray().ToList();
    Assert.NotEmpty(jobs);
    Assert.All(jobs, job => Assert.DoesNotContain("Company:", job.GetProperty("summary").GetString()));
    var children = h.Trace.ChildCalls.Count(child => child.ParentTaskId == call.TaskId);
    var rows = await h.TerminalTreeAsync(call.TaskId, 1 + children);
    Assert.Equal(AgentTaskStatus.Completed, Only(rows, row => row.Id == call.TaskId, "root").Status);
    Assert.All(rows.Where(row => row.ParentTaskId == call.TaskId), child =>
    {
      Assert.Equal(AgentTaskStatus.Failed, child.Status);
      Assert.Equal("COMPANY_SERVICE_DOWN", child.Error!.Code);
    });
    await h.AssertInvariantsAsync(rows);
  }

  [DockerFact]
  public async Task IT_W11_36_Failure_CycleDetectedFromEnrichmentIsNeverSkipped()
  {
    await using var h = await NewAsync();
    await h.StartHopAsync(new HopSpec("company-stub", HopKind.Fail, FailureCode: "CYCLE_DETECTED", Capability: CompanyResearchAgent.Capability));
    await h.StartReferenceAsync("job-search");
    await h.StartHopAsync(new HopSpec("caller"));

    var call = await h.CallAsync("caller", "job-search", JobSearchAgent.Capability, DotnetSearch);

    Assert.Equal("failed", call.Outcome.Status);
    Assert.Equal("UPSTREAM_FAILED", call.Outcome.Error!.Code);
    var rows = await h.RowsAsync(call.TaskId);
    rows = await h.TerminalTreeAsync(call.TaskId, rows.Count);
    var child = Only(rows, row => row.ParentTaskId == call.TaskId, "the only enrichment child (the search stops at the first protection failure)");
    var root = Only(rows, row => row.Id == call.TaskId, "root");
    Assert.Equal("CYCLE_DETECTED", DetailString(root, "childCode"));
    Assert.Equal(child.Id.ToString(), DetailString(root, "childTaskId"));
    await h.AssertInvariantsAsync(rows);
  }

  [DockerFact]
  public async Task IT_W11_37_Failure_DepthExceededOnEnrichmentIsNeverSkipped()
  {
    await using var h = await NewAsync();
    await h.StartReferenceAsync("company-research");
    await h.StartReferenceAsync("job-search");
    await h.StartHopAsync(new HopSpec("X3", HopKind.Forward, [new HopCall("job-search", JobSearchAgent.Capability, DotnetSearch)]));
    await h.StartHopAsync(new HopSpec("X2", HopKind.Forward, [new HopCall("X3")]));
    await h.StartHopAsync(new HopSpec("X1", HopKind.Forward, [new HopCall("X2")]));
    await h.StartHopAsync(new HopSpec("caller"));

    // caller -> X1 (depth 0) -> X2 (1) -> X3 (2) -> Job Search (3) -> Company Research would be depth 4: rejected by AERS.
    var call = await h.CallAsync("caller", "X1", Hop, new { });

    Assert.Equal("failed", call.Outcome.Status);
    var rows = await h.TerminalTreeAsync(call.TaskId, 4);
    var search = Only(rows, row => row.CapabilityName == JobSearchAgent.Capability, "Job Search");
    Assert.Equal(3, search.Depth);
    Assert.Equal("UPSTREAM_FAILED", search.Error!.Code);
    Assert.Equal("DEPTH_EXCEEDED", DetailString(search, "childCode"));
    Assert.DoesNotContain(rows, row => row.CapabilityName == CompanyResearchAgent.Capability);
    Assert.Equal(1, await h.CountAuditAsync("policy.rejected", h.IdOf("job-search"), "DEPTH_EXCEEDED"));
    await h.AssertInvariantsAsync(rows);
  }

  [DockerFact]
  public async Task IT_W11_38_Failure_UpstreamFailedWithCycleChildCodeIsNeverSkipped()
  {
    await using var h = await NewAsync();
    await h.StartHopAsync(new HopSpec(
      "company-stub",
      HopKind.Fail,
      FailureCode: "UPSTREAM_FAILED",
      FailureDetails: new { capability = "research_company", childCode = "CYCLE_DETECTED", childTaskId = (string?)null },
      Capability: CompanyResearchAgent.Capability));
    await h.StartReferenceAsync("job-search");
    await h.StartHopAsync(new HopSpec("caller"));

    var call = await h.CallAsync("caller", "job-search", JobSearchAgent.Capability, DotnetSearch);

    Assert.Equal("failed", call.Outcome.Status);
    Assert.Equal("UPSTREAM_FAILED", call.Outcome.Error!.Code);
    var rows = await h.RowsAsync(call.TaskId);
    rows = await h.TerminalTreeAsync(call.TaskId, rows.Count);
    Assert.Equal(AgentTaskStatus.Failed, Only(rows, row => row.Id == call.TaskId, "root").Status);
    await h.AssertInvariantsAsync(rows);
  }

  // ---- timeout inside a chain -----------------------------------------------------------------------------------------

  [DockerFact]
  public async Task IT_W11_39_Timeout_SilentDeepDescendantExpiresTheWholeChainAndItsLateResultIsRejected()
  {
    await using var h = await NewAsync(ChainProfile.With(("Aers:Tasks:DefaultTaskTimeoutSeconds", "2")));
    var silent = await h.StartRawAsync("D");
    await h.StartHopAsync(new HopSpec("C", HopKind.Forward, [new HopCall("D")]));
    await h.StartHopAsync(new HopSpec("B", HopKind.Forward, [new HopCall("C")]));
    await h.StartHopAsync(new HopSpec("caller"));

    var call = await h.CallAsync("caller", "B", Hop, new { }, TimeSpan.FromSeconds(15));

    Assert.Equal("failed", call.Outcome.Status);
    Assert.Equal("TASK_TIMEOUT", call.Outcome.Error!.Code);
    var rows = await h.TerminalTreeAsync(call.TaskId, 3);
    Assert.All(rows, row =>
    {
      Assert.Equal(AgentTaskStatus.Failed, row.Status);
      Assert.Equal("TASK_TIMEOUT", row.Error!.Code);
      Assert.True(row.CompletedAt >= row.DeadlineAt, "no task ends before its deadline");
    });

    // A child's deadline never exceeds its parent's (A47). The worker may expire all three in one tick in any order, so the
    // completion times are compared with the scan interval as tolerance, not strictly.
    var ordered = rows.OrderByDescending(row => row.Depth).ToList();
    Assert.True(ordered[0].DeadlineAt <= ordered[1].DeadlineAt && ordered[1].DeadlineAt <= ordered[2].DeadlineAt);
    var spread = rows.Max(row => row.CompletedAt!.Value) - rows.Min(row => row.CompletedAt!.Value);
    Assert.True(spread <= TimeSpan.FromSeconds(1.5), $"the chain ended within one scan interval, spread was {spread.TotalMilliseconds:0} ms");

    // The silent agent finally answers: the task is no longer working.
    var leafTaskId = Assert.Single(silent.Invocations).TaskId!.Value;
    var late = await silent.SendResultAsync(leafTaskId, "completed", new { late = true }, null);
    Assert.False(late.Accepted());
    Assert.Equal("TASK_STATE_CONFLICT", late.ErrorCode());
    var after = await h.Server.GetTaskAsync(leafTaskId);
    Assert.Equal(AgentTaskStatus.Failed, after!.Status);
    Assert.Equal("TASK_TIMEOUT", after.Error!.Code);
    await h.AssertInvariantsAsync(rows);
  }

  // ---- disconnect and recovery ----------------------------------------------------------------------------------------

  [DockerFact]
  public async Task IT_W11_40_Recovery_MiddleAgentDropsAndReconnectsWithinGraceAndTheChainCompletes()
  {
    await using var h = await NewAsync();
    await h.StartHopAsync(new HopSpec("C"));
    await h.StartHopAsync(new HopSpec("B", HopKind.ReconnectThenForward, [new HopCall("C")]));
    await h.StartHopAsync(new HopSpec("caller"));

    var call = await h.CallAsync("caller", "B", Hop, new { });

    Assert.Equal("completed", call.Outcome.Status);
    var rows = await h.TerminalTreeAsync(call.TaskId, 2);
    Assert.All(rows, row => Assert.Equal(AgentTaskStatus.Completed, row.Status));
    Assert.Single(h.Trace.Invocations, record => record.Agent == "B");
    await h.AssertInvariantsAsync(rows);
  }

  [DockerFact]
  public async Task IT_W11_41_Recovery_ResultReachesADisconnectedRootCallerAfterReconnectAndIsAcknowledgedOnce()
  {
    await using var h = await NewAsync();
    await h.StartHopAsync(new HopSpec("C", HopKind.Slow, Delay: TimeSpan.FromSeconds(1)));
    await h.StartHopAsync(new HopSpec("B", HopKind.Forward, [new HopCall("C")]));
    await h.StartHopAsync(new HopSpec("caller"));
    var connection = h.HostOf("caller").Connection;
    var received = new ConcurrentQueue<(Guid TaskId, bool Duplicate)>();
    var acknowledged = new ConcurrentQueue<Guid>();
    connection.ResultReceived += (taskId, duplicate) => received.Enqueue((taskId, duplicate));
    connection.Acknowledged += taskId => acknowledged.Enqueue(taskId);

    var handle = await h.Submit("caller", "B", Hop, new { });
    await connection.StopAsync();
    await TestWait.UntilAsync(async () => (await h.Server.GetTaskAsync(handle.TaskId))?.Status == AgentTaskStatus.Completed, "the chain to complete while the caller is away");
    Assert.DoesNotContain(received, item => item.TaskId == handle.TaskId);

    await connection.ReconnectAsync();
    var outcome = await handle.WaitAsync(TimeSpan.FromSeconds(10));
    Assert.Equal("completed", outcome.Status);
    await TestWait.UntilAsync(() => acknowledged.Contains(handle.TaskId), "the client to acknowledge the redelivered result");
    await TestWait.UntilAsync(async () => (await h.Server.GetTaskAsync(handle.TaskId))!.AcknowledgedAt is not null, "acknowledged_at to be set");
    Assert.True(received.Count(item => item.TaskId == handle.TaskId) >= 1, "delivered at least once");
    var deliveries = received.Count(item => item.TaskId == handle.TaskId);

    // Acknowledged results are not delivered again.
    await connection.StopAsync();
    await connection.ReconnectAsync();
    await TestWait.StaysFalseAsync(() => received.Count(item => item.TaskId == handle.TaskId) > deliveries, TimeSpan.FromSeconds(1.5), "a second delivery after the acknowledgement");
  }

  // ---- rate limit -----------------------------------------------------------------------------------------------------

  [DockerFact]
  public async Task IT_W11_42_RateLimit_FanOutBurstIsLimitedPerCaller()
  {
    await using var h = await NewAsync(ChainProfile.With(
      ("Aers:Policy:RateLimit:WindowSeconds", "5"),
      ("Aers:Policy:RateLimit:MaxTasksPerWindow", "5")));
    await h.StartHopAsync(new HopSpec("L"));
    await h.StartHopAsync(new HopSpec("M", HopKind.Forward, Enumerable.Range(0, 8).Select(_ => new HopCall("L")).ToList(), Parallel: true));
    await h.StartHopAsync(new HopSpec("caller"));
    await TestWait.UntilFreshWindowAsync(5, TimeSpan.FromSeconds(3));

    var call = await h.CallAsync("caller", "M", Hop, new { });

    Assert.Equal("failed", call.Outcome.Status);
    Assert.Equal("RATE_LIMITED", call.Outcome.Error!.Code);
    var rows = await h.TerminalTreeAsync(call.TaskId, 1 + 5);
    Assert.Equal(5, rows.Count(row => row.ParentTaskId == call.TaskId && row.Status == AgentTaskStatus.Completed));
    Assert.Equal(3, await h.CountAuditAsync("policy.rejected", h.IdOf("M"), "RATE_LIMITED"));
    Assert.Equal(5, await h.CountAuditAsync("task.created", h.IdOf("M")));
    await h.AssertInvariantsAsync(rows);
  }

  // ---- more properties of the tree ------------------------------------------------------------------------------------

  [DockerFact]
  public async Task IT_W11_43_TwoConcurrentRootsDoNotShareAncestry()
  {
    await using var h = await NewAsync();
    await h.StartHopAsync(new HopSpec("C"));
    await h.StartHopAsync(new HopSpec("B", HopKind.Forward, [new HopCall("C")]));
    await h.StartHopAsync(new HopSpec("caller"));

    var first = h.Submit("caller", "B", Hop, new { });
    var second = h.Submit("caller", "B", Hop, new { });
    var handles = await Task.WhenAll(first, second);
    var outcomes = await Task.WhenAll(handles.Select(handle => handle.WaitAsync(TimeSpan.FromSeconds(15))));

    Assert.All(outcomes, outcome => Assert.Equal("completed", outcome.Status));
    Assert.NotEqual(handles[0].TaskId, handles[1].TaskId);
    foreach (var handle in handles)
    {
      var rows = await h.TerminalTreeAsync(handle.TaskId, 2);
      Assert.All(rows, row => Assert.Equal(handle.TaskId, row.RootTaskId));
      await h.AssertInvariantsAsync(rows);
    }
  }

  [DockerFact]
  public async Task IT_W11_44_RuntimeState_CarriesTheTerminalStatusAndTtlForEveryTaskOfAChain()
  {
    await using var h = await NewAsync();
    await h.StartLinearChainAsync(3);
    await h.StartHopAsync(new HopSpec("caller"));

    var call = await h.CallAsync("caller", "chain-1", "chain", new { });

    Assert.Equal("completed", call.Outcome.Status);
    var rows = await h.TerminalTreeAsync(call.TaskId, 3);
    await h.AssertInvariantsAsync(rows);
    foreach (var row in rows)
    {
      var state = await h.Server.RedisDb.HashGetAsync($"{h.Server.KeyPrefix}task:{row.Id:D}", "status");
      Assert.Equal("completed", state.ToString());
    }
  }

  [DockerFact]
  public async Task IT_W11_45_Output_FlowsBackToTheRootCallerThroughEveryLevel()
  {
    await using var h = await NewAsync();
    await h.StartLinearChainAsync(3);
    await h.StartHopAsync(new HopSpec("caller"));

    var call = await h.CallAsync("caller", "chain-1", "chain", new { marker = "m-45" });

    Assert.Equal("completed", call.Outcome.Status);
    var output = call.Outcome.Output!.Value;
    Assert.Equal("chain", output.GetProperty("via").GetString());
    Assert.Equal("chain", output.GetProperty("child").GetProperty("via").GetString());
    Assert.Equal("m-45", output.GetProperty("child").GetProperty("child").GetProperty("marker").GetString());
    var rows = await h.TerminalTreeAsync(call.TaskId, 3);
    Assert.All(rows, row => Assert.NotNull(row.Output));
    await h.AssertInvariantsAsync(rows);
  }
}
