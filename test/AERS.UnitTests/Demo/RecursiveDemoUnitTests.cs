using System.Text.Json;
using AERS.AgentConsole.Demo;
using AERS.ReferenceAgents;
using Xunit;

namespace AERS.UnitTests.Demo;

public sealed class RecursiveDemoUnitTests
{
  private static readonly DateTimeOffset T0 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

  private static readonly Guid Root = Guid.Parse("a1b2c3d4-0000-0000-0000-000000000001");
  private static readonly Guid Search = Guid.Parse("e5f6a7b8-0000-0000-0000-000000000002");
  private static readonly Guid Cv = Guid.Parse("9c8b7a6d-0000-0000-0000-000000000003");
  private static readonly Guid Company = Guid.Parse("0d1e2f3a-0000-0000-0000-000000000004");

  private static InvocationRecord Invocation(int ms, string agent, Guid id, Guid? parent, int depth, string capability) =>
    new(T0.AddMilliseconds(ms), agent, id, parent, Root, depth, capability);

  private static ChildCallRecord Call(int ms, string agent, Guid parent, string capability, Guid? child, string status, string? code = null) =>
    new(T0.AddMilliseconds(ms), agent, parent, capability, Guid.NewGuid(), child, status, code);

  [Fact]
  public void Tree_OrdersChildrenByTimeAndNestsThem()
  {
    var invocations = new[]
    {
      Invocation(50, "job-search", Search, Root, 1, "search_jobs"),
      Invocation(0, "recommendation", Root, null, 0, "recommend_jobs"),
      Invocation(40, "cv-analysis", Cv, Root, 1, "analyze_cv"),
      Invocation(90, "company-research", Company, Search, 2, "research_company")
    };
    var calls = new[]
    {
      Call(30, "recommendation", Root, "analyze_cv", Cv, "completed"),
      Call(120, "recommendation", Root, "search_jobs", Search, "completed"),
      Call(100, "job-search", Search, "research_company", Company, "completed")
    };

    var roots = TraceTreeBuilder.Build(Root, "recommend_jobs", "completed", null, invocations, calls);

    var root = Assert.Single(roots);
    Assert.Equal(Root, root.TaskId);
    Assert.Equal(["analyze_cv", "search_jobs"], root.Children.Select(child => child.Capability));
    Assert.Equal("completed", root.Children[1].Status);
    Assert.Equal(Company, Assert.Single(root.Children[1].Children).TaskId);
    Assert.Equal(2, root.Children[1].Children[0].Depth);
  }

  [Fact]
  public void Tree_ShowsRejectedChildWithoutTask()
  {
    var invocations = new[] { Invocation(0, "company-research", Root, null, 0, "research_company") };
    var calls = new[] { Call(10, "company-research", Root, "recommend_jobs", null, "failed", "CYCLE_DETECTED") };

    var root = Assert.Single(TraceTreeBuilder.Build(Root, "research_company", "failed", "UPSTREAM_FAILED", invocations, calls));

    var rejected = Assert.Single(root.Children);
    Assert.True(rejected.Rejected);
    Assert.Null(rejected.TaskId);
    Assert.Equal("CYCLE_DETECTED", rejected.ErrorCode);
    Assert.Contains(DemoRenderer.TreeLines([root]), line => line.Contains("x recommend_jobs rejected CYCLE_DETECTED (no task)", StringComparison.Ordinal));
  }

  [Fact]
  public void Tree_AttachesOrphansToSyntheticRootAndFlagsThem()
  {
    var missingParent = Guid.NewGuid();
    var invocations = new[]
    {
      Invocation(0, "recommendation", Root, null, 0, "recommend_jobs"),
      Invocation(20, "cv-analysis", Cv, missingParent, 1, "analyze_cv")
    };

    var roots = TraceTreeBuilder.Build(Root, "recommend_jobs", "completed", null, invocations, []);

    Assert.Equal(2, roots.Count);
    Assert.Empty(roots[0].Children);
    Assert.Equal(TraceTreeBuilder.OrphanRootCapability, roots[1].Capability);
    var orphan = Assert.Single(roots[1].Children);
    Assert.True(orphan.Orphan);
    Assert.Equal(Cv, orphan.TaskId);
  }

  [Fact]
  public void Tree_WithoutRootInvocationUsesSyntheticRoot()
  {
    var invocations = new[] { Invocation(10, "job-search", Search, Root, 1, "search_jobs") };

    var root = Assert.Single(TraceTreeBuilder.Build(Root, "recommend_jobs", "failed", "TASK_TIMEOUT", invocations, []));

    Assert.Equal("?", root.Agent);
    Assert.Equal(Search, Assert.Single(root.Children).TaskId);
  }

  [Fact]
  public void Tree_IsStableForEqualTimes()
  {
    var first = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    var second = Guid.Parse("00000000-0000-0000-0000-00000000000b");
    var invocations = new[]
    {
      Invocation(0, "recommendation", Root, null, 0, "recommend_jobs"),
      Invocation(5, "a", second, Root, 1, "same"),
      Invocation(5, "a", first, Root, 1, "same")
    };

    var root = Assert.Single(TraceTreeBuilder.Build(Root, "recommend_jobs", "completed", null, invocations, []));

    Assert.Equal([first, second], root.Children.Select(child => child.TaskId!.Value));
  }

  [Fact]
  public void Timeline_UsesRelativeMillisecondsAndSpecFormat()
  {
    var invocations = new[] { Invocation(123, "recommendation", Root, null, 0, "recommend_jobs") };

    var timeline = TimelineBuilder.Build(T0, Root, invocations, [], []);

    Assert.Equal("+00123ms [recommendation] invoked a1b2c3d4 recommend_jobs depth=0", DemoRenderer.TimelineLine(Assert.Single(timeline)));
  }

  private static ActReport Act(string id, bool passed) => new(
    id, "title", "expectation", Root, "completed", null,
    [new CheckResult("check", passed, passed ? "" : "observed value")], [], []);

  [Fact]
  public void Verdict_PassesOnlyWhenEveryActPasses()
  {
    var good = new DemoReport("http://x/", "jobhunt", T0, new ServerProfile(3), [Act("1", true), Act("2", true)]);
    var bad = new DemoReport("http://x/", "jobhunt", T0, new ServerProfile(3), [Act("1", true), Act("2", false)]);
    var empty = new DemoReport("http://x/", "jobhunt", T0, new ServerProfile(3), []);

    Assert.Equal(0, good.ExitCode);
    Assert.Equal(1, bad.ExitCode);
    Assert.Equal(1, empty.ExitCode);
    Assert.Equal(new VerdictSummary(2, 1, 1, false), bad.Verdict);
  }

  [Fact]
  public void Act_WithoutChecksDoesNotPass()
  {
    Assert.False(new ActReport("1", "t", "e", null, "unknown", null, [], [], []).Passed);
  }

  [Fact]
  public void Verdict_TableHasOneRowPerAct()
  {
    var report = new DemoReport("http://x/", "jobhunt", T0, new ServerProfile(3), [Act("1", true), Act("5a", false)]);

    var lines = DemoRenderer.VerdictLines(report, color: false);

    Assert.Contains(lines, line => line.StartsWith("1    PASS"));
    Assert.Contains(lines, line => line.StartsWith("5a   FAIL"));
  }

  [Fact]
  public void Json_HasTheDocumentedShape()
  {
    var report = new DemoReport("http://x/", "jobhunt", T0, new ServerProfile(3), [Act("1", true)]);

    using var document = JsonDocument.Parse(DemoRenderer.Json(report));
    var root = document.RootElement;

    Assert.Equal("recursive", root.GetProperty("demo").GetString());
    Assert.Equal(3, root.GetProperty("serverProfile").GetProperty("maxRecursionDepth").GetInt32());
    var act = root.GetProperty("acts")[0];
    Assert.Equal("1", act.GetProperty("id").GetString());
    Assert.True(act.GetProperty("passed").GetBoolean());
    Assert.Equal(JsonValueKind.Array, act.GetProperty("checks").ValueKind);
    Assert.Equal(JsonValueKind.Array, act.GetProperty("timeline").ValueKind);
    Assert.Equal(JsonValueKind.Array, act.GetProperty("tree").ValueKind);
    Assert.True(root.GetProperty("verdict").GetProperty("allPassed").GetBoolean());
    Assert.Contains("client-side", root.GetProperty("note").GetString());
  }

  [Theory]
  [InlineData("all", 5)]
  [InlineData("3", 1)]
  [InlineData("1,2,5", 3)]
  public void ParseActs_AcceptsAllNumbersAndLists(string value, int count) =>
    Assert.Equal(count, DemoOptions.ParseActs(value).Count);

  [Theory]
  [InlineData("0")]
  [InlineData("6")]
  [InlineData("x")]
  public void ParseActs_RejectsOutOfRangeValues(string value) =>
    Assert.Throws<ArgumentException>(() => DemoOptions.ParseActs(value));

  [Fact]
  public void UpstreamDetails_ReadsChildCodeAndNullChildTask()
  {
    var details = JsonSerializer.SerializeToElement(new { capability = "x", childCode = "CYCLE_DETECTED", childTaskId = (string?)null });

    var (code, id) = UpstreamDetails.Read(new AERS.AgentClient.TaskError("UPSTREAM_FAILED", "m", details));

    Assert.Equal("CYCLE_DETECTED", code);
    Assert.Null(id);
  }
}
