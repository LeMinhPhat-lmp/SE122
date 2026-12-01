using System.Text.Json;
using AERS.AgentClient;
using AERS.DummyAgent.Core.Behaviors;
using AERS.ReferenceAgents;

namespace AERS.AgentConsole.Demo;

/// <summary>
/// Runs the acts of <c>aers demo recursive</c> (contract A82): every act prints what it expects before it runs, asserts what it
/// observed and prints PASS or FAIL. The agents run in this process through <see cref="AgentFactory"/>; the task trees come from the
/// shared <see cref="TraceCollector"/>, so AERS itself exposes nothing for the demo.
/// </summary>
internal sealed class RecursiveDemoRunner(DemoEnvironment environment, DemoOptions options, Action<string> write)
{
  public const string DemoProfileHint =
    "Start the server with the demo profile (deploy/docker-compose.demo.yml) or set: "
    + "Aers__Tasks__DefaultTaskTimeoutSeconds=8, Aers__Tasks__TimeoutScanIntervalSeconds=1, Aers__Tasks__TargetDisconnectGraceSeconds=4, "
    + "Aers__Policy__MaxRecursionDepth=3, Aers__Policy__RateLimit__WindowSeconds=5, Aers__Policy__RateLimit__MaxTasksPerWindow=20.";

  private const int MinSupportedDepth = 3;
  private const int MaxSupportedDepth = 4;
  private const int ChainNodes = 6;
  private static readonly TimeSpan ParallelWindow = TimeSpan.FromMilliseconds(500);
  private static readonly TimeSpan ParentChildTolerance = TimeSpan.FromMilliseconds(1500);
  private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

  private readonly TraceCollector trace = new(environment.Clock);
  private AgentFactory agents = null!;

  public async Task<DemoReport> RunAsync(CancellationToken cancellationToken)
  {
    var started = environment.Clock.GetUtcNow();
    agents = new AgentFactory(environment, trace);
    var reports = new List<ActReport>();
    var needsDepth = options.Acts.Overlaps([3, 4, 5]);
    var maxDepth = needsDepth ? await ProbeMaxDepthAsync(cancellationToken) : (int?)null;

    if (options.Acts.Overlaps([1, 2, 3, 4]))
    {
      await using var cast = new AgentSet();
      var members = new Dictionary<string, HostedAgent>(StringComparer.Ordinal);
      foreach (var (key, create) in ReferenceAgentCatalog.All)
        members[key] = cast.Add(await agents.StartReferenceAsync(create(), options.Domain, cancellationToken));
      var caller = cast.Add(await agents.StartCallerAsync(options.Domain, cancellationToken));

      if (options.Acts.Contains(1))
        reports.Add(await ExecuteAsync("1", "A -> B", "caller -> Company Research('Acme') completes; the tree has 1 task.",
          run => Act1Async(run, caller, members, cancellationToken)));
      if (options.Acts.Contains(2))
        reports.Add(await ExecuteAsync("2", "A -> B -> C", "caller -> Job Search completes; Job Search calls up to 3 Company Research tasks (depth 0/1).",
          run => Act2Async(run, caller, members, cancellationToken)));
      if (options.Acts.Contains(3))
        reports.Add(await ExecuteAsync("3", "A -> B -> C -> D", "caller -> Recommendation completes; depth >= 2; CV Analysis and Job Search start within 500 ms.",
          run => Act3Async(run, caller, members, cancellationToken)));
      if (options.Acts.Contains(4))
        reports.Add(await ExecuteAsync("4", "Cycle", "Loopback fixture closes a cycle: the child recommend_jobs is rejected CYCLE_DETECTED; the root ends failed/UPSTREAM_FAILED.",
          run => Act4Async(run, caller, members, cancellationToken)));
    }

    if (options.Acts.Contains(5))
    {
      reports.Add(await ExecuteAsync("5a", "Depth overflow",
        $"Chain N0..N5 with MaxRecursionDepth={maxDepth}: the creation at depth {maxDepth + 1} is rejected DEPTH_EXCEEDED.",
        run => Act5DepthAsync(run, maxDepth!.Value, cancellationToken)));
      reports.Add(await ExecuteAsync("5b", "Silent middle agent",
        "caller -> chain -> silent: every task ends failed (TASK_TIMEOUT), the child no later than its parent.",
        run => Act5SilentAsync(run, cancellationToken)));
      reports.Add(await ExecuteAsync("5c", "Middle agent drops",
        "caller -> chain -> dropping agent: the dropped task fails TARGET_UNAVAILABLE after the grace period and the caller is notified.",
        run => Act5DropAsync(run, cancellationToken)));
    }

    return new DemoReport(environment.BaseUrl.ToString(), options.Domain, started, new ServerProfile(maxDepth), reports);
  }

  private async Task Act1Async(ActRun run, HostedAgent caller, Dictionary<string, HostedAgent> members, CancellationToken cancellationToken)
  {
    run.RootCapability = CompanyResearchAgent.Capability;
    var outcome = await CallRootAsync(run, caller, members["company-research"].AgentId, CompanyResearchAgent.Capability,
      new { companyName = "Acme" }, false, cancellationToken);
    run.Check("the root task completed", outcome.Status == "completed", Describe(outcome));
    run.Check("the output names Acme", ReadString(outcome.Output, "companyName") == "Acme", outcome.Output?.GetRawText() ?? "no output");
    var tasks = TreeInvocations(run);
    run.Check("the tree has exactly 1 task", tasks.Count == 1, $"{tasks.Count} tasks");
  }

  private async Task Act2Async(ActRun run, HostedAgent caller, Dictionary<string, HostedAgent> members, CancellationToken cancellationToken)
  {
    run.RootCapability = JobSearchAgent.Capability;
    var outcome = await CallRootAsync(run, caller, members["job-search"].AgentId, JobSearchAgent.Capability,
      new { keywords = new[] { "dotnet" } }, false, cancellationToken);
    run.Check("the root task completed", outcome.Status == "completed", Describe(outcome));

    var tasks = TreeInvocations(run);
    var children = tasks.Where(task => task.ParentTaskId == run.RootTaskId).ToList();
    run.Check("Job Search ran at depth 0", tasks.Any(task => task.TaskId == run.RootTaskId && task.Depth == 0 && task.Capability == JobSearchAgent.Capability), "root invocation not observed");
    run.Check("1 to 3 Company Research children ran at depth 1",
      children.Count is >= 1 and <= 3 && children.All(child => child.Capability == CompanyResearchAgent.Capability && child.Depth == 1),
      $"{children.Count} children: {string.Join(", ", children.Select(child => $"{child.Capability} d{child.Depth}"))}");
  }

  private async Task Act3Async(ActRun run, HostedAgent caller, Dictionary<string, HostedAgent> members, CancellationToken cancellationToken)
  {
    run.RootCapability = RecommendationAgent.Capability;
    var outcome = await CallRootAsync(run, caller, members["recommendation"].AgentId, RecommendationAgent.Capability,
      new { cvText = "Senior C# developer with dotnet, SQL and Docker experience.", keywords = new[] { "dotnet" } }, false, cancellationToken);
    run.Check("the root task completed", outcome.Status == "completed", Describe(outcome));
    run.Check("the output has at least one recommendation",
      outcome.Output is { } output && output.TryGetProperty("recommendations", out var items) && items.ValueKind == JsonValueKind.Array && items.GetArrayLength() > 0,
      outcome.Output?.GetRawText() ?? "no output");

    var tasks = TreeInvocations(run);
    var deepest = tasks.Count == 0 ? -1 : tasks.Max(task => task.Depth);
    run.Check("the tree is at least 3 levels deep (depth >= 2)", deepest >= 2, $"deepest depth {deepest}");

    var search = tasks.FirstOrDefault(task => task.ParentTaskId == run.RootTaskId && task.Capability == JobSearchAgent.Capability);
    var cv = tasks.FirstOrDefault(task => task.ParentTaskId == run.RootTaskId && task.Capability == CvAnalysisAgent.Capability);
    run.Check("CV Analysis and Job Search started within 500 ms of each other",
      search is not null && cv is not null && (search.At - cv.At).Duration() <= ParallelWindow,
      search is null || cv is null ? "a child invocation was not observed" : $"{(search.At - cv.At).Duration().TotalMilliseconds:0} ms apart");
  }

  private async Task Act4Async(ActRun run, HostedAgent caller, Dictionary<string, HostedAgent> members, CancellationToken cancellationToken)
  {
    run.RootCapability = RecommendationAgent.Capability;
    var outcome = await CallRootAsync(run, caller, members["recommendation"].AgentId, RecommendationAgent.Capability,
      new { cvText = "Integration engineer with loopback experience.", keywords = new[] { "loopback" } }, false, cancellationToken);
    run.Check("the root task failed with UPSTREAM_FAILED", outcome.Status == "failed" && outcome.Error?.Code == "UPSTREAM_FAILED", Describe(outcome));

    var treeIds = TreeInvocations(run).Select(task => task.TaskId).ToHashSet();
    var rejected = trace.ChildCalls.Where(call => treeIds.Contains(call.ParentTaskId)
      && call.Capability == RecommendationAgent.Capability && call.ErrorCode == "CYCLE_DETECTED" && call.ChildTaskId is null).ToList();
    run.Check("the trace shows the rejected child recommend_jobs (CYCLE_DETECTED, no task id)", rejected.Count == 1, $"{rejected.Count} matching child calls");

    // Follow childTaskId through GET /tasks/{id} until the level whose child was rejected (A78).
    var error = outcome.Error;
    string? rootCause = null;
    for (var hop = 0; hop < 8 && error is not null; hop++)
    {
      var (childCode, childTaskId) = UpstreamDetails.Read(error);
      if (childTaskId is null)
      {
        rootCause = childCode;
        break;
      }

      error = (await agents.ReadTaskAsync(childTaskId.Value, cancellationToken))?.Error;
    }

    run.Check("following childTaskId ends at a rejected child with childCode CYCLE_DETECTED", rootCause == "CYCLE_DETECTED", $"root cause: {rootCause ?? "not reached"}");
  }

  private async Task Act5DepthAsync(ActRun run, int maxDepth, CancellationToken cancellationToken)
  {
    var outcome = await RunDepthChainAsync(run, cancellationToken);
    run.Check("the creation was rejected with DEPTH_EXCEEDED", outcome.Error?.Code == "DEPTH_EXCEEDED", Describe(outcome));
    run.Check($"details.maxDepth is {maxDepth}", UpstreamDetails.ReadInt(outcome.Error, "maxDepth") == maxDepth, outcome.Error?.Details?.GetRawText() ?? "no details");
    run.Check($"details.depth is {maxDepth + 1}", UpstreamDetails.ReadInt(outcome.Error, "depth") == maxDepth + 1, outcome.Error?.Details?.GetRawText() ?? "no details");
    var invoked = TreeInvocations(run).Count;
    run.Check($"exactly {maxDepth + 1} chain agents ran (depth 0..{maxDepth})", invoked == maxDepth + 1, $"{invoked} invocations");
  }

  private async Task Act5SilentAsync(ActRun run, CancellationToken cancellationToken)
  {
    var domain = UniqueDomain();
    await using var set = new AgentSet();
    var silent = set.Add(await agents.StartDummyAsync("silent", domain, new DummyBehaviorOptions("silent"), cancellationToken));
    var head = set.Add(await agents.StartDummyAsync("head", domain,
      new DummyBehaviorOptions("chain", NextAgentId: silent.AgentId, NextCapability: "silent"), cancellationToken));
    var caller = set.Add(await agents.StartCallerAsync(domain, cancellationToken));

    run.RootCapability = "chain";
    var outcome = await CallRootAsync(run, caller, head.AgentId, "chain", new { }, true, cancellationToken);
    run.Check("the root task failed", outcome.Status == "failed", Describe(outcome));
    run.Check("the root error is TASK_TIMEOUT or UPSTREAM_FAILED", outcome.Error?.Code is "TASK_TIMEOUT" or "UPSTREAM_FAILED", Describe(outcome));

    var tasks = TreeInvocations(run);
    var rows = new List<TaskQueryResult>();
    foreach (var task in tasks)
      if (await agents.ReadTaskAsync(task.TaskId, cancellationToken) is { } row)
        rows.Add(row);
    run.Check("every task of the tree was readable and is terminal", rows.Count == tasks.Count && rows.All(row => row.Status is "completed" or "failed"),
      $"{rows.Count}/{tasks.Count} readable; statuses {string.Join(", ", rows.Select(row => row.Status))}");

    var child = rows.FirstOrDefault(row => row.ParentTaskId == run.RootTaskId);
    var parent = rows.FirstOrDefault(row => row.TaskId == run.RootTaskId);
    run.Check("the silent task failed with TASK_TIMEOUT", child?.Error?.Code == "TASK_TIMEOUT", child?.Error?.Code ?? "no error");
    run.Check("the child ended no later than its parent",
      child?.CompletedAt is { } childEnd && parent?.CompletedAt is { } parentEnd && childEnd <= parentEnd + ParentChildTolerance,
      $"child {child?.CompletedAt:O}, parent {parent?.CompletedAt:O}");
  }

  private async Task Act5DropAsync(ActRun run, CancellationToken cancellationToken)
  {
    var domain = UniqueDomain();
    await using var set = new AgentSet();
    var dropping = set.Add(await agents.StartDummyAsync("dropper", domain, new DummyBehaviorOptions("drop-after-receive"), cancellationToken));
    var head = set.Add(await agents.StartDummyAsync("head", domain,
      new DummyBehaviorOptions("chain", NextAgentId: dropping.AgentId, NextCapability: "drop-after-receive"), cancellationToken));
    var caller = set.Add(await agents.StartCallerAsync(domain, cancellationToken));

    run.RootCapability = "chain";
    var outcome = await CallRootAsync(run, caller, head.AgentId, "chain", new { }, true, cancellationToken);
    run.Check("the caller was notified of a failed root task", outcome.Status == "failed", Describe(outcome));
    run.Check("the error is TARGET_UNAVAILABLE", outcome.Error?.Code == "TARGET_UNAVAILABLE", Describe(outcome));

    var dropped = TreeInvocations(run).FirstOrDefault(task => task.Capability == "drop-after-receive");
    var row = dropped is null ? null : await agents.ReadTaskAsync(dropped.TaskId, cancellationToken);
    run.Check("the dropped task is failed with TARGET_UNAVAILABLE", row?.Status == "failed" && row.Error?.Code == "TARGET_UNAVAILABLE",
      row is null ? "task not readable" : $"{row.Status} {row.Error?.Code}");
  }

  /// <summary>
  /// Runs the chain N0..N5 of Dummy agents: every agent calls the next one, so the creation at depth MaxRecursionDepth + 1 is rejected.
  /// The rejection travels back to the root caller unchanged.
  /// </summary>
  private async Task<TaskOutcome> RunDepthChainAsync(ActRun run, CancellationToken cancellationToken)
  {
    var domain = UniqueDomain();
    await using var set = new AgentSet();
    var nodes = new HostedAgent[ChainNodes];
    nodes[ChainNodes - 1] = set.Add(await agents.StartDummyAsync($"n{ChainNodes - 1}", domain, new DummyBehaviorOptions("echo"), cancellationToken));
    for (var index = ChainNodes - 2; index >= 0; index--)
    {
      var nextCapability = index == ChainNodes - 2 ? "echo" : "chain";
      nodes[index] = set.Add(await agents.StartDummyAsync($"n{index}", domain,
        new DummyBehaviorOptions("chain", NextAgentId: nodes[index + 1].AgentId, NextCapability: nextCapability), cancellationToken));
    }

    var caller = set.Add(await agents.StartCallerAsync(domain, cancellationToken));
    run.RootCapability = "chain";
    return await CallRootAsync(run, caller, nodes[0].AgentId, "chain", new { }, false, cancellationToken);
  }

  /// <summary>Measures MaxRecursionDepth from the rejection of a throwaway chain and refuses a server the demo cannot work with.</summary>
  private async Task<int> ProbeMaxDepthAsync(CancellationToken cancellationToken)
  {
    var probe = new ActRun("probe", "probe", "", environment.Clock.GetUtcNow());
    var outcome = await RunDepthChainAsync(probe, cancellationToken);
    var maxDepth = outcome.Error?.Code == "DEPTH_EXCEEDED" ? UpstreamDetails.ReadInt(outcome.Error, "maxDepth") : null;
    if (maxDepth is null)
      throw new ProfileMismatchException($"The depth limit of the server could not be measured (the probe chain ended {Describe(outcome)}), so it is probably above {MaxSupportedDepth}. {DemoProfileHint}");
    if (maxDepth is < MinSupportedDepth or > MaxSupportedDepth)
      throw new ProfileMismatchException($"The demo needs MaxRecursionDepth between {MinSupportedDepth} and {MaxSupportedDepth}, the server has {maxDepth}. {DemoProfileHint}");
    return maxDepth.Value;
  }

  private async Task<TaskOutcome> CallRootAsync(
    ActRun run, HostedAgent caller, Guid target, string capability, object input, bool profileBound, CancellationToken cancellationToken)
  {
    var element = JsonSerializer.SerializeToElement(input, Json);
    TaskHandle handle;
    try
    {
      handle = await caller.Host.Connection.SubmitAsync(target, capability, element, null, cancellationToken);
    }
    catch (AersApiException ex)
    {
      run.RootStatus = "rejected";
      run.RootErrorCode = ex.Code;
      run.Events.Add(Event(run, caller.Name, $"submit {capability} rejected {ex.Code} (no task)", null, capability, null));
      return new TaskOutcome("failed", null, new TaskError(ex.Code, ex.Message, ex.Details));
    }

    run.RootTaskId = handle.TaskId;
    run.Events.Add(Event(run, caller.Name, $"submitted {TimelineBuilder.Short(handle.TaskId)} {capability}", handle.TaskId, capability, 0));
    TaskOutcome outcome;
    try
    {
      outcome = await handle.WaitAsync(environment.MaxWait, cancellationToken);
    }
    catch (TimeoutException) when (profileBound)
    {
      throw new ProfileMismatchException($"The root task did not end within {environment.MaxWait.TotalSeconds:0} s, so the server timeouts are longer than the demo profile. {DemoProfileHint}");
    }

    run.RootStatus = outcome.Status;
    run.RootErrorCode = outcome.Error?.Code;
    run.Events.Add(Event(run, caller.Name, $"received {Describe(outcome)} for {TimelineBuilder.Short(handle.TaskId)}", handle.TaskId, capability, null));
    return outcome;
  }

  private async Task<ActReport> ExecuteAsync(string id, string title, string expectation, Func<ActRun, Task> body)
  {
    var run = new ActRun(id, title, expectation, environment.Clock.GetUtcNow());
    write($"== Act {id}: {title}");
    write($"   expected: {expectation}");
    try
    {
      await body(run);
    }
    catch (Exception ex) when (ex is not (OperationCanceledException or ProfileMismatchException))
    {
      run.Check("the act ran without an unexpected error", false, $"{ex.GetType().Name}: {ex.Message}");
    }

    var invocations = trace.Invocations;
    var calls = trace.ChildCalls;
    IReadOnlyList<TreeNode> tree = run.RootTaskId is { } root
      ? TraceTreeBuilder.Build(root, run.RootCapability, run.RootStatus, run.RootErrorCode, invocations, calls)
      : [];
    var report = new ActReport(
      run.Id, run.Title, run.Expectation, run.RootTaskId, run.RootStatus, run.RootErrorCode, run.Checks,
      TimelineBuilder.Build(run.StartedAt, run.RootTaskId, invocations, calls, run.Events), tree);
    foreach (var line in DemoRenderer.ActLines(report, !options.NoColor))
      write(line);
    return report;
  }

  private TimelineEntry Event(ActRun run, string agent, string text, Guid? taskId, string? capability, int? depth) =>
    new(Math.Max(0, (long)(environment.Clock.GetUtcNow() - run.StartedAt).TotalMilliseconds), agent, text, taskId, capability, depth);

  private IReadOnlyList<InvocationRecord> TreeInvocations(ActRun run) =>
    trace.Invocations.Where(invocation => invocation.RootTaskId == run.RootTaskId).ToList();

  private static string Describe(TaskOutcome outcome) => outcome.Error is null ? outcome.Status : $"{outcome.Status} {outcome.Error.Code}";

  private static string? ReadString(JsonElement? element, string name) =>
    element is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var property) ? property.GetString() : null;

  private static string UniqueDomain() => $"d{Guid.NewGuid():N}"[..9];
}
