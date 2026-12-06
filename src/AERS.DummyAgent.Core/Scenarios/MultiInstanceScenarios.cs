using System.Diagnostics;
using AERS.AgentClient;

namespace AERS.DummyAgent.Core.Scenarios;

/// <summary>
/// Week 12 scenarios for a stack with two or more AERS instances behind the load balancer (task T-10). Failure scenarios kill
/// containers through <see cref="Chaos.IChaos"/> and assert only outcomes that contract A93 allows, naming the one observed.
/// </summary>
internal static class MultiInstanceScenarios
{
  private static readonly TimeSpan Settle = TimeSpan.FromSeconds(45);
  private const string DemoProfile = "deploy/docker-compose.demo.yml";

  public static IEnumerable<IScenario> All()
  {
    yield return new DelegateScenario("lb-distribution", "Requests and hub connections spread over more than one AERS instance.",
      ["a load balancer in front of two or more instances"], LbDistribution);
    yield return new DelegateScenario("scale-smoke", "Many agents and tasks across the instances: none lost, none handled twice (parameters: agents, tasks, instances).",
      ["a load balancer in front of two or more instances", "rate limit of at least tasks / (agents / 2) per window (demo profile: 20 per 5 s)"], ScaleSmoke);
    yield return new DelegateScenario("instance-failover", "The instance holding the target is killed: the target reconnects, the task ends as A93 allows, a new task completes.",
      [$"demo profile ({DemoProfile})", "docker compose stack"], InstanceFailover, requiresCompose: true);
    yield return new DelegateScenario("caller-failover", "The instance holding the caller is killed while the task runs: the result is redelivered after the reconnect and acknowledged.",
      [$"demo profile ({DemoProfile})", "docker compose stack"], CallerFailover, requiresCompose: true);
    yield return new DelegateScenario("redis-restart", "Redis is restarted (its data is lost): agents are re-bound within 30 s and a new task completes.",
      [$"demo profile ({DemoProfile})", "docker compose stack"], RedisRestart, requiresCompose: true);
  }

  // ---- lb-distribution ---------------------------------------------------------------------------------------------------

  private static async Task<string> LbDistribution(ScenarioRun run, CancellationToken ct)
  {
    var wanted = Math.Min(run.Context.GetInt("instances", 2), 2);
    var headers = new List<string>();
    for (var index = 0; index < 20; index++)
    {
      using var response = await run.Context.Http.GetAsync("health", ct);
      if (response.Headers.TryGetValues("X-Aers-Instance", out var values))
        headers.Add(values.First());
    }

    var httpInstances = headers.Distinct().Order().ToList();
    run.Step($"20 GET /health answered by: {string.Join(", ", httpInstances.Select(id => $"{id} x{headers.Count(item => item == id)}"))}");
    run.Expect(httpInstances.Count >= wanted, $"at least {wanted} distinct instances answered HTTP requests (saw {httpInstances.Count})");

    var hubInstances = new List<string>();
    for (var index = 0; index < 6; index++)
    {
      var agent = await run.StartAgentAsync($"lb{index}", ScenarioHandlers.Only("echo", ScenarioHandlers.Echo()));
      hubInstances.Add((await agent.Connection.GetServerInstanceAsync(ct)).InstanceId);
    }

    var distinct = hubInstances.Distinct().Order().ToList();
    run.Step($"6 hub connections landed on: {string.Join(", ", distinct.Select(id => $"{id} x{hubInstances.Count(item => item == id)}"))}");
    run.Expect(distinct.Count >= wanted, $"hub connections reach at least {wanted} distinct instances (saw {distinct.Count})");
    return $"HTTP spread over {httpInstances.Count} instances, hub connections over {distinct.Count}.";
  }

  // ---- scale-smoke -------------------------------------------------------------------------------------------------------

  private static async Task<string> ScaleSmoke(ScenarioRun run, CancellationToken ct)
  {
    var agents = Math.Max(run.Context.GetInt("agents", 20), 2);
    var tasks = run.Context.GetInt("tasks", 200);
    var instances = run.Context.GetInt("instances", 2);
    var targetCount = agents / 2;
    var callerCount = agents - targetCount;

    var targets = new List<ScenarioAgent>();
    var callers = new List<ScenarioAgent>();
    var duplicateResults = 0;
    for (var index = 0; index < targetCount; index++)
      targets.Add(await run.StartAgentAsync($"target{index}", ScenarioHandlers.Only("echo", ScenarioHandlers.Echo())));
    for (var index = 0; index < callerCount; index++)
    {
      var caller = await run.StartAgentAsync($"caller{index}", ScenarioHandlers.Only("probe", ScenarioHandlers.Echo()));
      caller.Connection.ResultReceived += (_, duplicate) =>
      {
        if (duplicate)
          Interlocked.Increment(ref duplicateResults);
      };
      callers.Add(caller);
    }

    var instanceOf = new Dictionary<Guid, string>();
    foreach (var agent in targets.Concat(callers))
      instanceOf[agent.Id] = (await agent.Connection.GetServerInstanceAsync(ct)).InstanceId;

    var perInstance = instanceOf.Values.GroupBy(id => id).OrderBy(group => group.Key).ToDictionary(group => group.Key, group => group.Count());
    run.Step($"connections per instance: {string.Join(", ", perInstance.Select(pair => $"{pair.Key}={pair.Value}"))}");
    run.Expect(perInstance.Count >= instances, $"at least {instances} distinct instances hold connections (saw {perInstance.Count})");
    var minShare = instances == 2 ? 0.30 : 0.6 / instances;
    foreach (var pair in perInstance.Take(Math.Max(instances, 1)))
      run.Expect(pair.Value >= minShare * agents, $"instance {pair.Key} holds at least {minShare:P0} of the connections ({pair.Value} of {agents})");

    var latencies = new List<(string CallerInstance, string TargetInstance, double Milliseconds)>();
    var failures = new List<string>();
    using var gate = new SemaphoreSlim(32);
    var work = Enumerable.Range(0, tasks).Select(async index =>
    {
      var target = targets[index % targets.Count];
      var caller = callers[(index / targets.Count) % callers.Count];
      await gate.WaitAsync(ct);
      try
      {
        var timer = Stopwatch.StartNew();
        var handle = await run.SubmitAsync(caller, target.Id, "echo", new { message = "scale", index });
        var outcome = await handle.WaitAsync(Settle, ct);
        timer.Stop();
        lock (latencies)
        {
          if (outcome.Status == "completed")
            latencies.Add((instanceOf[caller.Id], instanceOf[target.Id], timer.Elapsed.TotalMilliseconds));
          else
            failures.Add($"task {index}: {outcome.Status} {outcome.Error?.Code}");
        }
      }
      catch (Exception ex) when (ex is AersApiException or TimeoutException)
      {
        lock (latencies)
          failures.Add($"task {index}: {ex.GetType().Name} {(ex as AersApiException)?.Code}");
      }
      finally
      {
        gate.Release();
      }
    }).ToList();
    await Task.WhenAll(work);

    run.Step($"{latencies.Count} of {tasks} tasks completed, {failures.Count} did not");
    run.Expect(failures.Count == 0, $"every task completed (first problems: {string.Join("; ", failures.Take(3))})");

    var handled = targets.SelectMany(agent => agent.Received).Select(invocation => invocation.TaskId).ToList();
    var duplicates = handled.Count - handled.Distinct().Count();
    run.Step($"targets handled {handled.Count} invocations, {duplicates} duplicates; callers saw {duplicateResults} redelivered duplicates (deduplicated by the client)");
    run.Expect(handled.Count == tasks, $"exactly {tasks} invocations were handled (was {handled.Count})");
    run.Expect(duplicates == 0, "no invocation was handled twice");

    var crossing = latencies.Count(item => item.CallerInstance != item.TargetInstance);
    run.Step($"{crossing} of {tasks} tasks crossed instances ({(double)crossing / tasks:P0})");
    run.Expect(crossing >= 0.20 * tasks, $"at least 20% of the tasks crossed instances (was {crossing} of {tasks})");

    foreach (var group in latencies.GroupBy(item => item.TargetInstance).OrderBy(item => item.Key))
    {
      var sorted = group.Select(item => item.Milliseconds).Order().ToList();
      run.Step($"target instance {group.Key}: {sorted.Count} tasks, p50 {Percentile(sorted, 0.50):0} ms, p95 {Percentile(sorted, 0.95):0} ms (informational)");
    }

    return $"{tasks}/{tasks} completed over {perInstance.Count} instances, 0 lost, 0 handled twice, {crossing} crossed instances.";
  }

  // ---- instance-failover -------------------------------------------------------------------------------------------------

  private static async Task<string> InstanceFailover(ScenarioRun run, CancellationToken ct)
  {
    var chaos = run.Context.Chaos!;
    var b = await run.StartAgentAsync("B", ScenarioHandlers.Only("echo", ScenarioHandlers.Slow(2500)));
    var a = await run.StartAgentAsync("A", ScenarioHandlers.Only("probe", ScenarioHandlers.Echo()));
    var victim = (await b.Connection.GetServerInstanceAsync(ct)).InstanceId;
    run.Step($"B is connected to instance {victim}");

    var first = await run.SubmitAsync(a, b.Id, "echo", new { message = "before-kill" });
    await UntilAsync(run, () => b.Received.Count >= 1, TimeSpan.FromSeconds(10), "B to receive the invocation");
    run.Step($"B holds working task {ScenarioRun.Short(first.TaskId)}; killing {victim}");
    await chaos.KillInstanceAsync(victim, ct);
    run.AddCleanup(() => chaos.StartInstanceAsync(victim, CancellationToken.None));

    var settled = await run.WaitForTaskAsync(a.Connection, first.TaskId, query => query.Status is "completed" or "failed", Settle, "the task held by the killed instance to end");
    var observed = settled.Status == "completed" ? "completed" : $"failed {settled.Error?.Code}";
    run.Step($"task {ScenarioRun.Short(first.TaskId)} ended: {observed}");
    run.Expect(settled.Status == "completed" || settled.Error?.Code is "TARGET_UNAVAILABLE" or "TASK_TIMEOUT",
      $"outcome allowed by A93: completed, TARGET_UNAVAILABLE or TASK_TIMEOUT (was {observed})");

    var second = await CompleteWithRetryAsync(run, a, b.Id, "echo", new { message = "after-kill" }, TimeSpan.FromSeconds(40));
    run.Step($"a task created after the kill completed: {second.Status}");
    run.Expect(second.Status == "completed", "a task created after the kill completes");
    return $"instance {victim} killed; the working task ended as '{observed}' (allowed by A93); a new task completed.";
  }

  // ---- caller-failover ---------------------------------------------------------------------------------------------------

  private static async Task<string> CallerFailover(ScenarioRun run, CancellationToken ct)
  {
    var chaos = run.Context.Chaos!;
    var b = await run.StartAgentAsync("B", ScenarioHandlers.Only("echo", ScenarioHandlers.Slow(2500)));
    var targetInstance = (await b.Connection.GetServerInstanceAsync(ct)).InstanceId;

    // The caller must not share its instance with the target, otherwise killing it would also kill the target.
    ScenarioAgent? a = null;
    string callerInstance = targetInstance;
    for (var attempt = 0; attempt < 8 && callerInstance == targetInstance; attempt++)
    {
      if (a is not null)
        await a.Host.StopAsync(ct);
      a = await run.StartAgentAsync($"A{attempt}", ScenarioHandlers.Only("probe", ScenarioHandlers.Echo()));
      callerInstance = (await a.Connection.GetServerInstanceAsync(ct)).InstanceId;
    }

    run.Expect(a is not null && callerInstance != targetInstance, "the caller and the target are on different instances (is a load balancer in front of 2+ instances?)");
    var caller = a!;
    run.Step($"B on {targetInstance}, caller on {callerInstance}");

    var acknowledged = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
    caller.Connection.Acknowledged += id => acknowledged.TrySetResult(id);
    var handle = await run.SubmitAsync(caller, b.Id, "echo", new { message = "caller-failover" });
    await UntilAsync(run, () => b.Received.Count >= 1, TimeSpan.FromSeconds(10), "B to receive the invocation");
    run.Step($"task {ScenarioRun.Short(handle.TaskId)} is running; killing the caller's instance {callerInstance}");
    await chaos.KillInstanceAsync(callerInstance, ct);
    run.AddCleanup(() => chaos.StartInstanceAsync(callerInstance, CancellationToken.None));

    var persisted = await run.WaitForTaskAsync(b.Connection, handle.TaskId, query => query.Status is "completed" or "failed", Settle, "the task to end while the caller's instance is down");
    run.Step($"GET /tasks/{ScenarioRun.Short(handle.TaskId)} through a surviving instance: {persisted.Status}");
    run.Expect(persisted.Status == "completed", $"the task completed although the caller's instance died (was {persisted.Status} {persisted.Error?.Code})");

    var outcome = await run.AwaitAsync(handle, Settle, "the result after the caller reconnected");
    run.Step("the caller reconnected and received the result");
    run.Expect(outcome.Status == "completed", "the redelivered outcome is completed");
    var done = await Task.WhenAny(acknowledged.Task, Task.Delay(TimeSpan.FromSeconds(10), ct));
    run.Expect(done == acknowledged.Task, "the client acknowledged the redelivered result (task.ack accepted)");
    return $"caller instance {callerInstance} killed; the result was persisted, redelivered after the reconnect and acknowledged.";
  }

  // ---- redis-restart -----------------------------------------------------------------------------------------------------

  private static async Task<string> RedisRestart(ScenarioRun run, CancellationToken ct)
  {
    var chaos = run.Context.Chaos!;
    var b = await run.StartAgentAsync("B", ScenarioHandlers.Only("echo", ScenarioHandlers.Echo()));
    var a = await run.StartAgentAsync("A", ScenarioHandlers.Only("probe", ScenarioHandlers.Echo()));
    var before = await CompleteWithRetryAsync(run, a, b.Id, "echo", new { message = "before-redis" }, TimeSpan.FromSeconds(15));
    run.Expect(before.Status == "completed", "a task completes before the restart");

    run.Step("restarting Redis (connection mappings and liveness keys are lost)");
    var started = Stopwatch.StartNew();
    await chaos.RestartRedisAsync(ct);
    run.Step($"Redis is healthy again after {started.Elapsed.TotalSeconds:0} s");

    var after = await CompleteWithRetryAsync(run, a, b.Id, "echo", new { message = "after-redis" }, TimeSpan.FromSeconds(30));
    run.Step($"first task after the restart completed after {started.Elapsed.TotalSeconds:0} s in total");
    run.Expect(after.Status == "completed", "a task completes within 30 s after Redis is back (the agents were re-bound)");
    return $"Redis restarted; agents were re-bound and a new task completed {started.Elapsed.TotalSeconds:0} s after the restart began.";
  }

  // ---- helpers -----------------------------------------------------------------------------------------------------------

  /// <summary>Submits until a task completes: a rejected, failed or timed out attempt is retried every second until the budget is used.</summary>
  private static async Task<TaskOutcome> CompleteWithRetryAsync(
    ScenarioRun run, ScenarioAgent caller, Guid target, string capability, object input, TimeSpan budget)
  {
    var deadline = run.Context.Clock.GetUtcNow() + budget;
    TaskOutcome? last = null;
    string lastProblem = "no attempt was made";
    while (run.Context.Clock.GetUtcNow() < deadline)
    {
      try
      {
        var handle = await run.SubmitAsync(caller, target, capability, input);
        last = await handle.WaitAsync(TimeSpan.FromSeconds(15), run.Cancellation);
        if (last.Status == "completed")
          return last;
        lastProblem = $"{last.Status} {last.Error?.Code}";
      }
      catch (Exception ex) when (ex is AersApiException or NotConnectedException or TimeoutException)
      {
        lastProblem = $"{ex.GetType().Name} {(ex as AersApiException)?.Code}";
      }

      await Task.Delay(1000, run.Cancellation);
    }

    throw new ScenarioFailedException($"Expectation failed: no task completed within {budget.TotalSeconds:0} s (last attempt: {lastProblem}).");
  }

  private static async Task UntilAsync(ScenarioRun run, Func<bool> condition, TimeSpan timeout, string what)
  {
    var deadline = run.Context.Clock.GetUtcNow() + timeout;
    while (!condition())
    {
      if (run.Context.Clock.GetUtcNow() >= deadline)
        throw new ScenarioFailedException($"Expectation failed: timed out waiting for {what}.");
      await Task.Delay(100, run.Cancellation);
    }
  }

  private static double Percentile(IReadOnlyList<double> sorted, double fraction) =>
    sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(fraction * sorted.Count) - 1)];
}
