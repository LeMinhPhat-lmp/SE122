using System.Text.Json;
using AERS.AgentClient;

namespace AERS.DummyAgent.Core.Scenarios;

/// <summary>Recursive call scenarios: chains, cycles, self call, depth limit and the orphan-root hint.</summary>
internal static class RecursionScenarios
{
  private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
  private const int DepthChainAgents = 8;

  public static IEnumerable<IScenario> All()
  {
    yield return new DelegateScenario("chain-abc", "A calls B, B calls C: parent, root and depth are linked by AERS.", [], ChainAbc);
    yield return new DelegateScenario("cycle", "C calls back into A: the child is rejected with CYCLE_DETECTED.", [], Cycle);
    yield return new DelegateScenario("self-call", "An agent calling itself is a cycle of length one.", [], SelfCall);
    yield return new DelegateScenario("depth", "The recursion limit is discovered from the first DEPTH_EXCEEDED.",
      ["MaxRecursionDepth <= 6 (demo profile: 3)"], Depth);
    yield return new DelegateScenario("orphan-root", "A busy agent starting a root task is accepted; only the audit event carries a hint.", [], OrphanRoot);
  }

  private static async Task<string> ChainAbc(ScenarioRun run, CancellationToken ct)
  {
    var c = await run.StartAgentAsync("C", ScenarioHandlers.Only("echo", ScenarioHandlers.Echo()));
    var record = new ForwardRecord();
    ScenarioAgent? b = null;
    b = await run.StartAgentAsync("B", ScenarioHandlers.Only("forward", ScenarioHandlers.Forward(() => b!.Connection, c.Id, "echo", record)));
    var a = await run.StartAgentAsync("A", ScenarioHandlers.Only("probe", ScenarioHandlers.Echo()));

    var handle = await run.SubmitAsync(a, b.Id, "forward", new { message = "chain-abc" });
    run.Step($"A submitted T1 {ScenarioRun.Short(handle.TaskId)} to B");
    var outcome = await run.AwaitAsync(handle, Wait, "A to B to C");
    run.Expect(outcome.Status == "completed", $"T1 completed (was {outcome.Status} {outcome.Error?.Code})");
    run.Expect(record.ChildTaskId is not null, "B created a child task");
    run.Step($"B created T2 {ScenarioRun.Short(record.ChildTaskId!.Value)} for C");

    var seen = c.Received.Single();
    run.Expect(seen.ParentTaskId == handle.TaskId, "C's invocation has parentTaskId = T1");
    run.Expect(seen.RootTaskId == handle.TaskId, "C's invocation has rootTaskId = T1");
    run.Expect(seen.Depth == 1, $"C's invocation has depth 1 (was {seen.Depth})");
    var rootSeen = b.Received.Single();
    run.Expect(rootSeen.Depth == 0 && rootSeen.ParentTaskId is null, "B's invocation is the root at depth 0");

    var child = await b.Connection.GetTaskAsync(record.ChildTaskId.Value, ct);
    run.Expect(child.ParentTaskId == handle.TaskId && child.RootTaskId == handle.TaskId && child.Depth == 1, "T2 is linked to T1 in the registry");
    run.Expect(child.CallerAgentId == b.Id && child.TargetAgentId == c.Id, "T2 is B to C");
    run.Expect(ScenarioHandlers.GetString(outcome.Output, "via") == "forward", "the result travelled back through B");
    return $"A -> B -> C: T2 has parent T1, root T1, depth 1; the result returned through B.";
  }

  private static async Task<string> Cycle(ScenarioRun run, CancellationToken ct)
  {
    ScenarioAgent? a = null;
    ScenarioAgent? b = null;
    ScenarioAgent? c = null;
    var cRecord = new ForwardRecord();
    var bRecord = new ForwardRecord();
    a = await run.StartAgentAsync("A", ScenarioHandlers.Only("echo", ScenarioHandlers.Echo()));
    c = await run.StartAgentAsync("C", ScenarioHandlers.Only("forward", ScenarioHandlers.Forward(() => c!.Connection, a.Id, "echo", cRecord)));
    b = await run.StartAgentAsync("B", ScenarioHandlers.Only("forward", ScenarioHandlers.Forward(() => b!.Connection, c.Id, "forward", bRecord)));

    var handle = await run.SubmitAsync(a, b.Id, "forward");
    run.Step($"A submitted T1 {ScenarioRun.Short(handle.TaskId)}: A -> B -> C -> A");
    var outcome = await run.AwaitAsync(handle, Wait, "the cycle chain");

    var rejection = cRecord.Rejection ?? throw new ScenarioFailedException("Expectation failed: C's call back to A was not rejected.");
    run.Step($"C's child task was rejected: {rejection.Code}");
    run.Expect(rejection.Code == "CYCLE_DETECTED", $"rejection code CYCLE_DETECTED (was {rejection.Code})");
    var root = run.Detail(rejection.Details, "rootTaskId", "the rejection");
    run.Expect(root.GetString() == handle.TaskId.ToString("D"), "details.rootTaskId is T1");
    run.Expect(cRecord.ChildTaskId is null, "no task id exists for the rejected child");
    run.Expect(outcome.Status == "failed" && outcome.Error?.Code == "CHILD_REJECTED",
      $"T1 failed with the rejection reported by C (was {outcome.Status} {outcome.Error?.Code})");
    return "A -> B -> C -> A: the last hop was rejected with CYCLE_DETECTED (details.rootTaskId = T1); no task row exists for it.";
  }

  private static async Task<string> SelfCall(ScenarioRun run, CancellationToken ct)
  {
    var a = await run.StartAgentAsync("A", ScenarioHandlers.Only("echo", ScenarioHandlers.Echo()));
    var rejection = await run.ExpectRejectionAsync(a, a.Id, "echo", "CYCLE_DETECTED");
    run.Step($"A -> A rejected: {rejection.Code}");
    var root = run.Detail(rejection.Details, "rootTaskId", "the rejection");
    run.Expect(Guid.TryParse(root.GetString(), out _), "details.rootTaskId is a UUID");
    run.Expect(a.Received.Count == 0, "A never received an invocation");
    return "A -> A is rejected at creation with CYCLE_DETECTED.";
  }

  private static async Task<string> Depth(ScenarioRun run, CancellationToken ct)
  {
    var records = new ForwardRecord[DepthChainAgents];
    var chain = new ScenarioAgent?[DepthChainAgents];
    for (var index = DepthChainAgents - 1; index >= 0; index--)
    {
      var position = index;
      records[position] = new ForwardRecord();
      var handlers = position == DepthChainAgents - 1
        ? ScenarioHandlers.Only("forward", ScenarioHandlers.Echo())
        : ScenarioHandlers.Only("forward", ScenarioHandlers.Forward(() => chain[position]!.Connection, chain[position + 1]!.Id, "forward", records[position]));
      chain[position] = await run.StartAgentAsync($"D{position + 1}", handlers);
    }

    var caller = await run.StartAgentAsync("A", ScenarioHandlers.Only("probe", ScenarioHandlers.Echo()));
    var handle = await run.SubmitAsync(caller, chain[0]!.Id, "forward");
    run.Step($"A submitted the root task to D1; every agent forwards to the next ({DepthChainAgents} agents)");
    var outcome = await run.AwaitAsync(handle, Wait, "the depth chain");

    var rejected = records.Where(item => item.Rejection is not null).ToList();
    run.Expect(rejected.Count == 1,
      $"exactly one hop is rejected with DEPTH_EXCEEDED (found {rejected.Count}); MaxRecursionDepth must be at most {DepthChainAgents - 2} (demo profile: 3)");
    var rejection = rejected[0].Rejection!;
    run.Expect(rejection.Code == "DEPTH_EXCEEDED", $"rejection code DEPTH_EXCEEDED (was {rejection.Code})");
    var maxDepth = run.Detail(rejection.Details, "maxDepth", "the rejection").GetInt32();
    var depth = run.Detail(rejection.Details, "depth", "the rejection").GetInt32();
    run.Step($"limit discovered from the server: maxDepth={maxDepth}, rejected depth={depth}");
    run.Expect(depth == maxDepth + 1, $"the first rejected depth is maxDepth + 1 ({depth} vs {maxDepth})");
    var deepest = chain.Where(agent => agent!.Received.Count > 0).Max(agent => agent!.Received[0].Depth);
    run.Expect(deepest == maxDepth, $"the deepest accepted invocation is at depth {maxDepth} (was {deepest})");
    run.Expect(outcome.Status == "failed", "the root task failed because of the rejection");
    return $"depth limit {maxDepth}: tasks at depth {maxDepth} are accepted, depth {depth} is rejected with DEPTH_EXCEEDED.";
  }

  private static async Task<string> OrphanRoot(ScenarioRun run, CancellationToken ct)
  {
    var c = await run.StartAgentAsync("C", ScenarioHandlers.Only("echo", ScenarioHandlers.Echo()));
    Guid? orphanId = null;
    Guid? childId = null;
    AersApiException? failure = null;
    ScenarioAgent? b = null;
    b = await run.StartAgentAsync("B", ScenarioHandlers.Only("hold", async invocation =>
    {
      try
      {
        // A root task (no parentTaskId) while B holds a working task: AERS accepts it and only hints in the audit event.
        var orphan = await b!.Connection.SubmitAsync(c.Id, "echo", ScenarioRun.Json(new { message = "orphan" }));
        orphanId = orphan.TaskId;
        await orphan.WaitAsync(Wait);
        var child = await b.Connection.SubmitAsync(c.Id, "echo", ScenarioRun.Json(new { message = "child" }), invocation.TaskId);
        childId = child.TaskId;
        await child.WaitAsync(Wait);
      }
      catch (AersApiException ex)
      {
        failure = ex;
      }

      return new InvocationResult("completed", ScenarioRun.Json(new { held = true }), null);
    }));
    var a = await run.StartAgentAsync("A", ScenarioHandlers.Only("probe", ScenarioHandlers.Echo()));

    var handle = await run.SubmitAsync(a, b.Id, "hold");
    var outcome = await run.AwaitAsync(handle, Wait, "the holding task");
    run.Expect(failure is null, $"neither task was rejected (rejected with {failure?.Code})");
    run.Expect(outcome.Status == "completed", "the holding task completed");
    run.Expect(orphanId is not null && childId is not null, "B created both tasks");
    run.Step($"B created root task {ScenarioRun.Short(orphanId!.Value)} and child task {ScenarioRun.Short(childId!.Value)} while working");

    var orphan = await b.Connection.GetTaskAsync(orphanId.Value, ct);
    run.Expect(orphan.ParentTaskId is null && orphan.RootTaskId == orphan.TaskId && orphan.Depth == 0, "the orphan is a root task at depth 0");
    var child = await b.Connection.GetTaskAsync(childId.Value, ct);
    run.Expect(child.ParentTaskId == handle.TaskId && child.Depth == 1, "the control child is linked to the holding task");

    if (run.Context.AuditProbe is { } probe)
    {
      var orphanAudit = await probe(orphanId.Value, ct);
      var childAudit = await probe(childId.Value, ct);
      run.Expect(Flag(orphanAudit), "audit task.created of the orphan has orphanSuspect = true");
      run.Expect(!Flag(childAudit), "audit task.created of the linked child has no orphanSuspect");
      return "orphan root accepted; its audit event carries orphanSuspect, the linked child's does not.";
    }

    run.Step($"audit check unverified (no audit probe): select details from audit_events where task_id = '{orphanId}';");
    throw new ScenarioUnverifiedException(
      $"orphan root accepted, but orphanSuspect audit hint could not be verified (no audit probe). Run against the compose stack or verify with: select details from audit_events where task_id = '{orphanId}';");

    static bool Flag(JsonElement? details) =>
      details is { ValueKind: JsonValueKind.Object } root
      && root.TryGetProperty("orphanSuspect", out var value)
      && value.ValueKind == JsonValueKind.True;
  }
}
