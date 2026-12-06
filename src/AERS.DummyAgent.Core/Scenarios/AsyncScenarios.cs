using AERS.AgentClient;
using AERS.DummyAgent.Core.Behaviors;

namespace AERS.DummyAgent.Core.Scenarios;

/// <summary>Task lifecycle scenarios: async completion, caller offline, timeout, target reconnect and vanishing, child deadline.</summary>
internal static class AsyncScenarios
{
  private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
  private const string DemoProfile = "deploy/docker-compose.demo.yml";

  /// <summary>
  /// Quiet observation window after the second reconnect in <c>caller-offline</c> to prove an acknowledged result is not
  /// redelivered. <c>GET /tasks/{id}</c> does not expose <c>acknowledged_at</c>, so proving the absence of a push requires
  /// waiting longer than a normal reconnect redelivery round-trip.
  /// </summary>
  internal static readonly TimeSpan RedeliveryQuietPeriod = TimeSpan.FromMilliseconds(1500);

  public static IEnumerable<IScenario> All()
  {
    yield return new DelegateScenario("async-ab", "A submits a task to B; the result arrives later and is persisted.", [], AsyncAb);
    yield return new DelegateScenario("caller-offline",
      "The caller disconnects while B works; on reconnect the result is redelivered once and acknowledged.", [], CallerOffline);
    yield return new DelegateScenario("timeout", "A silent target makes the task fail with TASK_TIMEOUT.",
      ["DefaultTaskTimeoutSeconds <= 60 (demo profile: 8)"], Timeout);
    yield return new DelegateScenario("target-reconnect",
      "The target drops its connection, returns within the grace period and still answers.",
      ["TargetDisconnectGraceSeconds >= 3 (demo profile: 4)"], TargetReconnect);
    yield return new DelegateScenario("target-vanishes", "The target disconnects and never returns: TARGET_UNAVAILABLE, retryable.",
      ["TargetDisconnectGraceSeconds < DefaultTaskTimeoutSeconds, both <= 60"], TargetVanishes);
    yield return new DelegateScenario("child-deadline", "A child task never outlives its parent's deadline.",
      ["DefaultTaskTimeoutSeconds >= 6 and <= 60", "TimeoutScanIntervalSeconds <= 1"], ChildDeadline);
  }

  private static async Task<string> AsyncAb(ScenarioRun run, CancellationToken ct)
  {
    var b = await run.StartAgentAsync("B", ScenarioHandlers.Only("echo", ScenarioHandlers.Slow(800)));
    var a = await run.StartAgentAsync("A", ScenarioHandlers.Only("probe", ScenarioHandlers.Echo()));

    var handle = await run.SubmitAsync(a, b.Id, "echo", new { message = "async-ab" });
    run.Step($"A submitted task {ScenarioRun.Short(handle.TaskId)}, ack status {handle.Status}");
    run.Expect(handle.Status is "submitted" or "working", $"submit ack status is submitted or working (was {handle.Status})");

    var outcome = await run.AwaitAsync(handle, Wait, "A to B");
    run.Step($"result received: {outcome.Status}");
    run.Expect(outcome.Status == "completed", $"outcome completed (was {outcome.Status})");
    run.Expect(ScenarioHandlers.GetString(outcome.Output, "message") == "async-ab", "output echoes the input");

    var query = await a.Connection.GetTaskAsync(handle.TaskId, ct);
    run.Step($"GET /tasks/{ScenarioRun.Short(handle.TaskId)} -> {query.Status}");
    run.Expect(query.Status == "completed", "persisted status completed");
    run.Expect(query.CallerAgentId == a.Id && query.TargetAgentId == b.Id, "caller and target match");
    run.Expect(query.Depth == 0 && query.ParentTaskId is null && query.RootTaskId == query.TaskId, "root task at depth 0");
    return $"task {ScenarioRun.Short(handle.TaskId)} completed through AERS and is persisted as completed (depth 0, root = itself).";
  }

  private static async Task<string> CallerOffline(ScenarioRun run, CancellationToken ct)
  {
    var b = await run.StartAgentAsync("B", ScenarioHandlers.Only("echo", ScenarioHandlers.Slow(1500)));
    var a = await run.StartAgentAsync("A", ScenarioHandlers.Only("probe", ScenarioHandlers.Echo()));

    var deliveries = new List<(Guid TaskId, bool Duplicate)>();
    var acknowledged = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
    a.Connection.ResultReceived += (id, duplicate) =>
    {
      lock (deliveries)
        deliveries.Add((id, duplicate));
    };
    a.Connection.Acknowledged += id => acknowledged.TrySetResult(id);

    var handle = await run.SubmitAsync(a, b.Id, "echo", new { message = "caller-offline" });
    await a.Connection.StopAsync(ct);
    run.Step($"A submitted task {ScenarioRun.Short(handle.TaskId)} and disconnected");

    await run.WaitForTaskAsync(a.Connection, handle.TaskId, query => query.Status == "completed", Wait, "completion while A is offline");
    run.Step("the task completed while A was offline (GET /tasks/{id} works without the hub)");
    run.Expect(!handle.Completion.IsCompleted, "A has not seen the result yet");

    await a.Connection.ReconnectAsync(ct);
    var outcome = await run.AwaitAsync(handle, TimeSpan.FromSeconds(10), "redelivery after reconnect");
    run.Step("A reconnected and received the redelivered result");
    run.Expect(outcome.Status == "completed", "redelivered outcome completed");
    run.Expect(acknowledged.Task.IsCompleted || await Task.WhenAny(acknowledged.Task, Task.Delay(5000, ct)) == acknowledged.Task,
      "the client acknowledged the result (task.ack accepted)");
    run.Step("task.ack accepted by the server");

    await a.Connection.StopAsync(ct);
    await a.Connection.ReconnectAsync(ct);
    await Task.Delay(run.Context.RedeliveryQuietPeriod, ct);
    int count;
    lock (deliveries)
      count = deliveries.Count(item => item.TaskId == handle.TaskId);
    run.Step($"second reconnect: {count} delivery in total for the task");
    run.Expect(count == 1, $"the acknowledged result is not delivered again (deliveries: {count})");
    return $"task {ScenarioRun.Short(handle.TaskId)}: result persisted while the caller was offline, redelivered once, acknowledged, not redelivered.";
  }

  private static async Task<string> Timeout(ScenarioRun run, CancellationToken ct)
  {
    var b = await run.StartAgentAsync("B", ScenarioHandlers.Only("echo", ScenarioHandlers.Silent()));
    var a = await run.StartAgentAsync("A", ScenarioHandlers.Only("probe", ScenarioHandlers.Echo()));

    var started = run.Context.Clock.GetTimestamp();
    var handle = await run.SubmitAsync(a, b.Id, "echo");
    run.Step($"A submitted task {ScenarioRun.Short(handle.TaskId)} to a silent target");
    TaskOutcome outcome;
    try
    {
      outcome = await handle.WaitAsync(run.Context.TimeoutProbe, ct);
    }
    catch (TimeoutException)
    {
      throw new ScenarioFailedException(
        $"Expectation failed: server timeout > {run.Context.TimeoutProbe.TotalSeconds:0} s; start the demo profile ({DemoProfile}).");
    }

    var elapsed = run.Context.Clock.GetElapsedTime(started);
    run.Step($"result after {elapsed.TotalSeconds:0.0} s: {outcome.Status} {outcome.Error?.Code}");
    run.Expect(outcome.Status == "failed" && outcome.Error?.Code == "TASK_TIMEOUT", $"failed TASK_TIMEOUT (was {outcome.Status} {outcome.Error?.Code})");

    var query = await a.Connection.GetTaskAsync(handle.TaskId, ct);
    run.Expect(query.Status == "failed" && query.Error?.Code == "TASK_TIMEOUT", "persisted as failed TASK_TIMEOUT");
    return $"silent target: task failed with TASK_TIMEOUT after {elapsed.TotalSeconds:0.0} s.";
  }

  private static async Task<string> TargetReconnect(ScenarioRun run, CancellationToken ct)
  {
    ScenarioAgent? b = null;
    var behavior = new DummyBehaviorOptions("drop-after-receive", ReconnectAfterMilliseconds: 1000, AnswerAfterReconnect: true);
    var handler = DummyCatalog.Create(behavior, token => b!.Connection.StopAsync(token), token => b!.Connection.ReconnectAsync(token));
    b = await run.StartAgentAsync("B", ScenarioHandlers.Only("echo", handler));
    var a = await run.StartAgentAsync("A", ScenarioHandlers.Only("probe", ScenarioHandlers.Echo()));

    var started = run.Context.Clock.GetTimestamp();
    var handle = await run.SubmitAsync(a, b.Id, "echo", new { message = "target-reconnect" });
    run.Step($"A submitted task {ScenarioRun.Short(handle.TaskId)}; B drops its connection on receive and returns after 1 s");
    var outcome = await run.AwaitAsync(handle, Wait, "A to B through a reconnect");
    var elapsed = run.Context.Clock.GetElapsedTime(started);
    run.Step($"result after {elapsed.TotalSeconds:0.0} s: {outcome.Status} {outcome.Error?.Code}");
    run.Expect(outcome.Status == "completed", $"completed, not {outcome.Status} {outcome.Error?.Code} (grace period too short?)");
    run.Expect(b.Received.Count == 1, "B received the invocation exactly once");
    run.Expect(elapsed >= TimeSpan.FromMilliseconds(900), "the answer came after the reconnect, not before");
    return $"target dropped and reconnected; the task completed after {elapsed.TotalSeconds:0.0} s without TARGET_UNAVAILABLE.";
  }

  private static async Task<string> TargetVanishes(ScenarioRun run, CancellationToken ct)
  {
    ScenarioAgent? b = null;
    var handler = DummyCatalog.Create(new DummyBehaviorOptions("drop-after-receive"), token => b!.Connection.StopAsync(token));
    b = await run.StartAgentAsync("B", ScenarioHandlers.Only("echo", handler));
    var a = await run.StartAgentAsync("A", ScenarioHandlers.Only("probe", ScenarioHandlers.Echo()));

    var started = run.Context.Clock.GetTimestamp();
    var handle = await run.SubmitAsync(a, b.Id, "echo");
    run.Step($"A submitted task {ScenarioRun.Short(handle.TaskId)}; B disconnects and never returns");
    TaskOutcome outcome;
    try
    {
      outcome = await handle.WaitAsync(run.Context.TimeoutProbe, ct);
    }
    catch (TimeoutException)
    {
      throw new ScenarioFailedException(
        $"Expectation failed: no result within {run.Context.TimeoutProbe.TotalSeconds:0} s; start the demo profile ({DemoProfile}).");
    }

    var elapsed = run.Context.Clock.GetElapsedTime(started);
    run.Step($"result after {elapsed.TotalSeconds:0.0} s: {outcome.Status} {outcome.Error?.Code}");
    run.Expect(outcome.Status == "failed" && outcome.Error?.Code == "TARGET_UNAVAILABLE",
      $"failed TARGET_UNAVAILABLE (was {outcome.Status} {outcome.Error?.Code})");
    run.Expect(outcome.Error!.Retryable, "TARGET_UNAVAILABLE is retryable");
    return $"target vanished: task failed with TARGET_UNAVAILABLE (retryable) after {elapsed.TotalSeconds:0.0} s, before the task deadline.";
  }

  private static async Task<string> ChildDeadline(ScenarioRun run, CancellationToken ct)
  {
    var childDelay = TimeSpan.FromSeconds(3);
    var tolerance = TimeSpan.FromMilliseconds(1500);
    var c = await run.StartAgentAsync("C", ScenarioHandlers.Only("wait", ScenarioHandlers.Silent()));
    Guid? childId = null;
    AersApiException? rejection = null;
    ScenarioAgent? b = null;
    b = await run.StartAgentAsync("B", ScenarioHandlers.Only("hold", async invocation =>
    {
      await Task.Delay(childDelay);
      try
      {
        childId = (await b!.Connection.SubmitAsync(c.Id, "wait", invocation.Input, invocation.TaskId)).TaskId;
      }
      catch (AersApiException ex)
      {
        rejection = ex;
      }

      return new InvocationResult("completed", null, null, SuppressReply: true);
    }));
    var a = await run.StartAgentAsync("A", ScenarioHandlers.Only("probe", ScenarioHandlers.Echo()));

    var handle = await run.SubmitAsync(a, b.Id, "hold");
    run.Step($"A submitted task {ScenarioRun.Short(handle.TaskId)}; B waits 3 s, then creates a child for a silent C");
    TaskOutcome outcome;
    try
    {
      outcome = await handle.WaitAsync(run.Context.TimeoutProbe, ct);
    }
    catch (TimeoutException)
    {
      throw new ScenarioFailedException(
        $"Expectation failed: server timeout > {run.Context.TimeoutProbe.TotalSeconds:0} s; start the demo profile ({DemoProfile}).");
    }

    run.Expect(outcome.Error?.Code == "TASK_TIMEOUT", $"parent failed TASK_TIMEOUT (was {outcome.Status} {outcome.Error?.Code})");
    run.Expect(rejection is null, $"the child was created (rejected with {rejection?.Code}: DefaultTaskTimeoutSeconds must be at least 6)");
    run.Expect(childId is not null, "B created a child task");

    var parent = await a.Connection.GetTaskAsync(handle.TaskId, ct);
    var child = await run.WaitForTaskAsync(b.Connection, childId!.Value, query => query.Status is "completed" or "failed", TimeSpan.FromSeconds(15), "the child reaching a final state");
    run.Step($"parent completed {parent.CompletedAt:O}, child completed {child.CompletedAt:O}");
    run.Expect(child.Status == "failed" && child.Error?.Code == "TASK_TIMEOUT", "child failed TASK_TIMEOUT");
    var lag = child.CompletedAt!.Value - parent.CompletedAt!.Value;
    run.Expect(lag <= tolerance, $"the child ends no later than the parent plus one scan interval (child ended {lag.TotalSeconds:0.0} s after the parent)");
    return $"child task ended {lag.TotalSeconds:0.0} s after its parent although it was created 3 s later: its deadline was clamped to the parent's.";
  }
}
