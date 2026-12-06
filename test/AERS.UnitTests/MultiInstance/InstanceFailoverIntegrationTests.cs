using Domain.Enums;
using Xunit;

namespace AERS.UnitTests.MultiInstance;

/// <summary>
/// IT_W12_50 to IT_W12_60 (task T-10): in-process variants of the failover drills for CI, without the Docker CLI. "Kill" means
/// disposing a host whose shutdown clean-up is disabled, so it leaves no trace and is detected through its liveness key only.
/// Outcomes asserted are the ones contract A93 allows.
/// </summary>
[Collection("Discovery integration")]
public sealed class InstanceFailoverIntegrationTests(DiscoveryIntegrationFixture fixture)
{
  private static readonly IReadOnlyDictionary<string, string?> CrashSecond = new Dictionary<string, string?> { ["Aers:Instance:GracefulShutdownCleanup"] = "false" };

  [DockerFact]
  public async Task IT_W12_50_TargetsInstanceDies_TargetReconnectsAndStillAnswersWithinTheGrace()
  {
    using var harness = new TwoInstanceHarness(fixture, overridesForSecond: CrashSecond);
    var caller = await harness.RegisterAsync("caller", "probe");
    var target = await harness.RegisterAsync("target", "echo");
    await using var callerClient = await harness.First.ConnectAsync(caller);
    var targetClient = await harness.Second.ConnectAsync(target);
    targetClient.Silent("echo");

    var taskId = (await callerClient.CreateAsync(target.AgentId, "echo")).TaskId();
    await targetClient.WaitForInvocationAsync();
    harness.Second.Dispose();

    await using var reconnected = await harness.First.ConnectAsync(target);
    Assert.True((await reconnected.SendResultAsync(taskId, "completed", new { survived = true }, null)).Accepted());

    var result = await callerClient.WaitForResultAsync(taskId);
    Assert.Equal("completed", result.Status);
  }

  [DockerFact]
  public async Task IT_W12_51_TargetsInstanceDies_TargetNeverReturns_TaskEndsWithAnOutcomeAllowedByA93()
  {
    using var harness = new TwoInstanceHarness(fixture, overridesForSecond: CrashSecond);
    var caller = await harness.RegisterAsync("caller", "probe");
    var target = await harness.RegisterAsync("target", "echo");
    await using var callerClient = await harness.First.ConnectAsync(caller);
    var targetClient = await harness.Second.ConnectAsync(target);
    targetClient.Silent("echo");

    var taskId = (await callerClient.CreateAsync(target.AgentId, "echo")).TaskId();
    await targetClient.WaitForInvocationAsync();
    harness.Second.Dispose();

    var result = await callerClient.WaitForResultAsync(taskId, TimeSpan.FromSeconds(10));

    // A killed instance leaves no disconnect mark, so the usual end is the deadline; TARGET_UNAVAILABLE is allowed too.
    Assert.Equal("failed", result.Status);
    Assert.Contains(result.ErrorCode, new[] { "TARGET_UNAVAILABLE", "TASK_TIMEOUT" });
    Assert.Equal(AgentTaskStatus.Failed, (await harness.First.GetTaskAsync(taskId))!.Status);
  }

  [DockerFact]
  public async Task IT_W12_52_CallerInstanceDies_ResultIsPersistedAndRedeliveredAfterReconnectingToTheOther()
  {
    using var harness = new TwoInstanceHarness(fixture, overridesForSecond: CrashSecond);
    var caller = await harness.RegisterAsync("caller", "probe");
    var target = await harness.RegisterAsync("target", "echo");
    var callerOnSecond = await harness.Second.ConnectAsync(caller);
    await using var targetClient = await harness.First.ConnectAsync(target);
    targetClient.Handle("echo", async _ =>
    {
      await Task.Delay(700);
      return RecordingHubClient.Completed(new { done = true });
    });

    var taskId = (await callerOnSecond.CreateAsync(target.AgentId, "echo")).TaskId();
    await targetClient.WaitForInvocationAsync();
    harness.Second.Dispose();

    // Persisted truth is readable through the surviving instance without any hub connection.
    await TestWait.UntilAsync(async () => (await harness.First.GetTaskAsync(taskId))!.Status == AgentTaskStatus.Completed, "the task to complete");
    using var query = await harness.First.GetAsync($"tasks/{taskId:D}", caller.ApiKey);
    Assert.Equal(System.Net.HttpStatusCode.OK, query.StatusCode);

    await using var returned = await harness.First.ConnectAsync(caller);
    var redelivered = await returned.WaitForResultAsync(taskId, TimeSpan.FromSeconds(10));
    Assert.Equal("completed", redelivered.Status);
    Assert.True((await returned.AckAsync(taskId)).Accepted());
  }

  [DockerFact]
  public async Task IT_W12_53_ATaskCreatedAfterTheKillCompletesOnTheSurvivor()
  {
    using var harness = new TwoInstanceHarness(fixture, overridesForSecond: CrashSecond);
    var caller = await harness.RegisterAsync("caller", "probe");
    var target = await harness.RegisterAsync("target", "echo");
    await using var callerClient = await harness.First.ConnectAsync(caller);
    var targetClient = await harness.Second.ConnectAsync(target);
    targetClient.Echo("echo");
    harness.Second.Dispose();

    await using var reconnected = await harness.First.ConnectAsync(target);
    reconnected.Echo("echo", new { n = 2 });
    var taskId = (await callerClient.CreateAsync(target.AgentId, "echo")).TaskId();

    Assert.Equal("completed", (await callerClient.WaitForResultAsync(taskId)).Status);
  }

  [DockerFact]
  public async Task IT_W12_60_Distribution_ManyAgentsAndTasksAcrossBothInstances_NoneLostNoneHandledTwice()
  {
    using var harness = new TwoInstanceHarness(fixture, new Dictionary<string, string?>
    {
      ["Aers:Policy:RateLimit:WindowSeconds"] = "60",
      ["Aers:Policy:RateLimit:MaxTasksPerWindow"] = "1000",
      ["Aers:Tasks:DefaultTaskTimeoutSeconds"] = "20"
    });
    var targets = new List<RecordingHubClient>();
    var callers = new List<RecordingHubClient>();
    var instanceOf = new Dictionary<Guid, string>();
    for (var index = 0; index < 10; index++)
    {
      var factory = index % 2 == 0 ? harness.First : harness.Second;
      var target = await harness.RegisterAsync($"t{index}", "echo");
      var client = await factory.ConnectAsync(target);
      client.Echo("echo");
      targets.Add(client);
      instanceOf[target.AgentId] = factory.InstanceId;
    }

    for (var index = 0; index < 10; index++)
    {
      // Offset by one so that callers and targets of the same index sit on different instances half of the time.
      var factory = index % 3 == 0 ? harness.First : harness.Second;
      var caller = await harness.RegisterAsync($"c{index}", "probe");
      callers.Add(await factory.ConnectAsync(caller));
      instanceOf[caller.AgentId] = factory.InstanceId;
    }

    try
    {
      const int taskCount = 100;
      var created = new List<(RecordingHubClient Caller, Guid TaskId, Guid TargetId)>();
      for (var index = 0; index < taskCount; index++)
      {
        var caller = callers[index % callers.Count];
        var target = targets[(index / callers.Count + index) % targets.Count];
        var ack = await caller.CreateAsync(target.AgentId, "echo", new { index });
        Assert.True(ack.Accepted(), $"task {index} rejected: {ack.ErrorCode()}");
        created.Add((caller, ack.TaskId(), target.AgentId));
      }

      foreach (var item in created)
        Assert.Equal("completed", (await item.Caller.WaitForResultAsync(item.TaskId, TimeSpan.FromSeconds(20))).Status);

      var handled = targets.SelectMany(client => client.Invocations).Select(envelope => envelope.TaskId!.Value).ToList();
      Assert.Equal(taskCount, handled.Count);
      Assert.Equal(taskCount, handled.Distinct().Count());
      var crossing = created.Count(item => instanceOf[item.Caller.AgentId] != instanceOf[item.TargetId]);
      Assert.True(crossing >= taskCount * 0.2, $"only {crossing} of {taskCount} tasks crossed instances");
    }
    finally
    {
      foreach (var client in callers.Concat(targets))
        await client.DisposeAsync();
    }
  }
}
