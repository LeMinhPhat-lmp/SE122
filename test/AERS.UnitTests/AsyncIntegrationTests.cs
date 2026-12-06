using System.Globalization;
using System.Net;
using System.Text.Json;
using AERS.AgentClient;
using Application.Interfaces.Repositories;
using Application.Interfaces.Runtime;
using Domain.Enums;
using Infrastructure.Persistences.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace AERS.UnitTests;

/// <summary>
/// Week 7 matrix IT-W7-01 to IT-W7-30 against the real host, PostgreSQL and Redis (T-01). Defaults of the shared host:
/// task timeout 2 s, worker tick 1 s, disconnect grace 2 s, rate limit 5 per 5 s, max depth 3. Tests that need other values use
/// <see cref="DiscoveryIntegrationFixture.CreateVariant"/>. No test waits for a production default.
/// </summary>
[Collection("Discovery integration")]
public sealed class AsyncIntegrationTests(DiscoveryIntegrationFixture fixture)
{
  // One xUnit class instance per test: a fresh domain per test, shared by all agents the test registers.
  private readonly string domain = TestAgents.UniqueDomain();

  private AersTestFactory F => fixture.Factory;

  private string RuntimeKey(AersTestFactory factory, Guid taskId) => $"{factory.KeyPrefix}task:{taskId:D}";

  private static Task WaitForTaskStatusAsync(AersTestFactory factory, Guid taskId, AgentTaskStatus status, TimeSpan? timeout = null) =>
    TestWait.UntilAsync(async () => (await factory.GetTaskAsync(taskId))?.Status == status, $"task {taskId} to reach {status}", timeout);

  /// <summary>Waits until the agent has no connection mapping, so a following task.create sees it as unavailable.</summary>
  private static Task WaitForNoMappingAsync(AersTestFactory factory, Guid agentId) =>
    TestWait.UntilAsync(async () => !await factory.RedisDb.KeyExistsAsync($"{factory.KeyPrefix}conn:{agentId:D}"), $"mapping of {agentId} to disappear");

  // ---- IT-W7-01 .. 05: asynchronous flow -----------------------------------------------------------------------------

  [DockerFact]
  public async Task IT_W7_01_WorkingStatusEvent()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "work");
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Silent("work");
    await using var callerClient = await F.ConnectAsync(caller);

    var ack = await callerClient.CreateAsync(target.AgentId, "work");

    Assert.True(ack.Accepted());
    Assert.Equal("working", ack.Status());
    var working = await callerClient.WaitForAsync(
      envelope => envelope.MessageType == "task.status_event" && envelope.TaskId == ack.TaskId(), "the working status event");
    Assert.Equal("working", working.Status);
    Assert.Equal(["taskId", "status", "result"], working.Payload.EnumerateObject().Select(property => property.Name));
    Assert.Equal(JsonValueKind.Null, working.Payload.GetProperty("result").ValueKind);
  }

  [DockerFact]
  public async Task IT_W7_02_AsyncCompletionAfterWorking()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "slow");
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Handle("slow", async _ =>
    {
      await Task.Delay(300);
      return RecordingHubClient.Completed(new { message = "done" });
    });
    await using var callerClient = await F.ConnectAsync(caller);

    var ack = await callerClient.CreateAsync(target.AgentId, "slow");
    var result = await callerClient.WaitForResultAsync(ack.TaskId());

    Assert.Equal("completed", result.Status);
    var working = Assert.Single(callerClient.Of("task.status_event"));
    Assert.True(working.Sequence < result.Sequence, "the working event must arrive before the terminal result");
    Assert.Equal(
      [(AgentTaskStatus.Submitted, AgentTaskStatus.Working), (AgentTaskStatus.Working, AgentTaskStatus.Completed)],
      (await F.GetHistoryAsync(ack.TaskId())).Select(entry => (entry.FromStatus!.Value, entry.ToStatus)));
  }

  [DockerFact]
  public async Task IT_W7_03_NoStatusEventForTerminalState()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "echo");
    await using var callerClient = await F.ConnectAsync(caller);

    var ack = await callerClient.CreateAsync(target.AgentId, "echo");

    Assert.True(ack.Accepted());
    Assert.Equal("failed", ack.Status());
    Assert.Equal("TARGET_UNAVAILABLE", ack.ErrorCode());
    var result = await callerClient.WaitForResultAsync(ack.TaskId());
    Assert.Equal("failed", result.Status);
    Assert.Equal("TARGET_UNAVAILABLE", result.ErrorCode);
    await TestWait.StaysFalseAsync(
      () => callerClient.Of("task.status_event").Count > 0, TimeSpan.FromMilliseconds(500), "a working status event for a task that failed at dispatch");
  }

  [DockerFact]
  public async Task IT_W7_04_UnavailableTargetFailsWithoutWorkingEvent()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "echo");
    await using var callerClient = await F.ConnectAsync(caller);
    await using (var targetClient = await F.ConnectAsync(target))
      await targetClient.DisconnectAsync();
    await WaitForNoMappingAsync(F, target.AgentId);

    var ack = await callerClient.CreateAsync(target.AgentId, "echo");

    var task = (await F.GetTaskAsync(ack.TaskId()))!;
    Assert.Equal(AgentTaskStatus.Failed, task.Status);
    Assert.Null(task.StartedAt);
    Assert.Equal("TARGET_UNAVAILABLE", task.Error!.Code);
    var history = Assert.Single(await F.GetHistoryAsync(task.Id));
    Assert.Equal(AgentTaskStatus.Submitted, history.FromStatus);
    Assert.Equal(AgentTaskStatus.Failed, history.ToStatus);
  }

  [DockerFact]
  public async Task IT_W7_05_CallerDisconnectDoesNotCancelTask()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "slow");
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Handle("slow", async _ =>
    {
      await Task.Delay(500);
      return RecordingHubClient.Completed();
    });
    await using var callerClient = await F.ConnectAsync(caller);

    var ack = await callerClient.CreateAsync(target.AgentId, "slow");
    await callerClient.DisconnectAsync();
    await WaitForTaskStatusAsync(F, ack.TaskId(), AgentTaskStatus.Completed);

    Assert.Null((await F.GetTaskAsync(ack.TaskId()))!.AcknowledgedAt);
    Assert.Empty(callerClient.ResultsFor(ack.TaskId()));
    await callerClient.ReconnectAsync();
    var redelivered = await callerClient.WaitForResultAsync(ack.TaskId());
    Assert.Equal("completed", redelivered.Status);
  }

  // ---- IT-W7-06 .. 10: Redis runtime state ---------------------------------------------------------------------------

  [DockerFact]
  public async Task IT_W7_06_RuntimeStateHashAfterCreation()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "work");
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Silent("work");
    await using var callerClient = await F.ConnectAsync(caller);

    var ack = await callerClient.CreateAsync(target.AgentId, "work");

    var fields = (await F.RedisDb.HashGetAllAsync(RuntimeKey(F, ack.TaskId()))).ToDictionary(entry => entry.Name.ToString(), entry => entry.Value.ToString());
    Assert.Equal(["connectionId", "deadlineAt", "instanceId", "status", "taskId", "updatedAt"], fields.Keys.Order(StringComparer.Ordinal));
    Assert.Equal("working", fields["status"]);
    Assert.Equal(ack.TaskId().ToString(), fields["taskId"]);
    Assert.Equal(F.InstanceId, fields["instanceId"]);
    Assert.NotEmpty(fields["connectionId"]);
    Assert.True(DateTimeOffset.TryParse(fields["deadlineAt"], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _));
    Assert.True(DateTimeOffset.TryParse(fields["updatedAt"], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _));
  }

  [DockerFact]
  public async Task IT_W7_07_RuntimeStateTtlTracksDeadline()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "work");
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Silent("work");
    await using var callerClient = await F.ConnectAsync(caller);

    var ack = await callerClient.CreateAsync(target.AgentId, "work");

    // TTL = (deadline - now) + RuntimeStateGraceSeconds, so it is above the grace and at most timeout + grace.
    var grace = F.TaskOptionValues.RuntimeStateGraceSeconds;
    var timeout = F.TaskOptionValues.DefaultTaskTimeoutSeconds;
    var ttl = await F.RedisDb.KeyTimeToLiveAsync(RuntimeKey(F, ack.TaskId()));
    Assert.True(ttl.HasValue);
    Assert.InRange(ttl.Value, TimeSpan.FromSeconds(grace), TimeSpan.FromSeconds(grace + timeout));
  }

  [DockerFact]
  public async Task IT_W7_08_RuntimeStateAfterCompletion()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "echo");
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Echo("echo");
    await using var callerClient = await F.ConnectAsync(caller);

    var ack = await callerClient.CreateAsync(target.AgentId, "echo");
    await callerClient.WaitForResultAsync(ack.TaskId());
    var key = RuntimeKey(F, ack.TaskId());
    await TestWait.UntilAsync(async () => (string?)await F.RedisDb.HashGetAsync(key, "status") == "completed", "the completed runtime state");

    var terminalTtl = F.TaskOptionValues.RuntimeStateTerminalTtlSeconds;
    var ttl = await F.RedisDb.KeyTimeToLiveAsync(key);
    Assert.True(ttl.HasValue);
    Assert.InRange(ttl.Value, TimeSpan.FromSeconds(terminalTtl - 10), TimeSpan.FromSeconds(terminalTtl));
  }

  [DockerFact]
  public async Task IT_W7_09_RedisOutagePreservesOutcome()
  {
    // Every runtime state write fails (a Redis outage for this store). The committed outcome must not change (decision A44).
    using var variant = fixture.CreateVariant(configureServices: services =>
    {
      services.RemoveAll<ITaskRuntimeStateStore>();
      services.AddScoped<ITaskRuntimeStateStore, ThrowingRuntimeStateStore>();
    });
    var caller = await variant.RegisterAsync("caller", domain);
    var target = await variant.RegisterAsync("target", domain, "echo");
    await using var targetClient = await variant.ConnectAsync(target);
    targetClient.Echo("echo");
    await using var callerClient = await variant.ConnectAsync(caller);

    var ack = await callerClient.CreateAsync(target.AgentId, "echo");
    var result = await callerClient.WaitForResultAsync(ack.TaskId());

    Assert.True(ack.Accepted());
    Assert.Equal("completed", result.Status);
    Assert.Equal(AgentTaskStatus.Completed, (await variant.GetTaskAsync(ack.TaskId()))!.Status);
    Assert.False(await variant.RedisDb.KeyExistsAsync(RuntimeKey(variant, ack.TaskId())));
  }

  [DockerFact]
  public async Task IT_W7_10_RuntimeStateAlwaysHasTtl()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var workingTarget = await F.RegisterAsync("working-target", domain, "work");
    var echoTarget = await F.RegisterAsync("echo-target", domain, "echo");
    var offlineTarget = await F.RegisterAsync("offline-target", domain, "echo");
    await using var workingClient = await F.ConnectAsync(workingTarget);
    workingClient.Silent("work");
    await using var echoClient = await F.ConnectAsync(echoTarget);
    echoClient.Echo("echo");
    await using var callerClient = await F.ConnectAsync(caller);

    var working = (await callerClient.CreateAsync(workingTarget.AgentId, "work")).TaskId();
    var completed = (await callerClient.CreateAsync(echoTarget.AgentId, "echo")).TaskId();
    var failed = (await callerClient.CreateAsync(offlineTarget.AgentId, "echo")).TaskId();
    await TestWait.UntilAsync(async () => (string?)await F.RedisDb.HashGetAsync(RuntimeKey(F, completed), "status") == "completed", "the completed runtime state");

    foreach (var taskId in new[] { working, completed, failed })
    {
      var ttl = await F.RedisDb.KeyTimeToLiveAsync(RuntimeKey(F, taskId));
      Assert.True(ttl.HasValue && ttl.Value > TimeSpan.Zero, $"the runtime state of task {taskId} has no TTL");
    }
  }

  // ---- IT-W7-11 .. 20: timeout worker --------------------------------------------------------------------------------

  [DockerFact]
  public async Task IT_W7_11_SilentTargetTimesOut()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "work");
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Silent("work");
    await using var callerClient = await F.ConnectAsync(caller);

    var ack = await callerClient.CreateAsync(target.AgentId, "work");
    await WaitForTaskStatusAsync(F, ack.TaskId(), AgentTaskStatus.Failed);

    var task = (await F.GetTaskAsync(ack.TaskId()))!;
    Assert.Equal("TASK_TIMEOUT", task.Error!.Code);
    Assert.False(task.Error.Retryable);
    Assert.True(task.CompletedAt >= task.DeadlineAt, "the task must not fail before its deadline");
    Assert.Equal(
      [(AgentTaskStatus.Submitted, AgentTaskStatus.Working), (AgentTaskStatus.Working, AgentTaskStatus.Failed)],
      (await F.GetHistoryAsync(task.Id)).Select(entry => (entry.FromStatus!.Value, entry.ToStatus)));
  }

  [DockerFact]
  public async Task IT_W7_12_TimeoutResultIsPushed()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "work");
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Silent("work");
    await using var callerClient = await F.ConnectAsync(caller);

    var ack = await callerClient.CreateAsync(target.AgentId, "work");
    var result = await callerClient.WaitForResultAsync(ack.TaskId());

    Assert.Equal("failed", result.Status);
    Assert.Equal("TASK_TIMEOUT", result.ErrorCode);
    Assert.False(result.Payload.GetProperty("error").GetProperty("retryable").GetBoolean());
    Assert.Equal(JsonValueKind.Null, result.Payload.GetProperty("output").ValueKind);
  }

  [DockerFact]
  public async Task IT_W7_13_GetTaskAfterTimeout()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "work");
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Silent("work");
    await using var callerClient = await F.ConnectAsync(caller);

    var ack = await callerClient.CreateAsync(target.AgentId, "work");
    await WaitForTaskStatusAsync(F, ack.TaskId(), AgentTaskStatus.Failed);

    using var response = await F.GetAsync($"tasks/{ack.TaskId():D}", caller.ApiKey);
    using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("failed", body.RootElement.GetProperty("status").GetString());
    Assert.Equal("TASK_TIMEOUT", body.RootElement.GetProperty("error").GetProperty("code").GetString());
  }

  [DockerFact]
  public async Task IT_W7_14_LateResultAfterTimeoutIsRejected()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "work");
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Silent("work");
    await using var callerClient = await F.ConnectAsync(caller);

    var ack = await callerClient.CreateAsync(target.AgentId, "work");
    await WaitForTaskStatusAsync(F, ack.TaskId(), AgentTaskStatus.Failed);

    var late = await targetClient.SendResultAsync(ack.TaskId(), "completed", new { message = "too late" }, null);

    Assert.False(late.Accepted());
    Assert.Equal("TASK_STATE_CONFLICT", late.ErrorCode());
    var task = (await F.GetTaskAsync(ack.TaskId()))!;
    Assert.Equal(AgentTaskStatus.Failed, task.Status);
    Assert.Equal("TASK_TIMEOUT", task.Error!.Code);
    Assert.Null(task.Output);
  }

  [DockerFact]
  public async Task IT_W7_15_CompletedTaskIsNotExpired()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "echo");
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Echo("echo");
    await using var callerClient = await F.ConnectAsync(caller);

    var ack = await callerClient.CreateAsync(target.AgentId, "echo");
    await WaitForTaskStatusAsync(F, ack.TaskId(), AgentTaskStatus.Completed);
    var deadline = (await F.GetTaskAsync(ack.TaskId()))!.DeadlineAt;

    // Let the deadline pass and the worker tick at least once more.
    await TestWait.UntilAsync(() => DateTimeOffset.UtcNow > deadline.AddMilliseconds(1500), "the deadline and one more worker tick to pass", TimeSpan.FromSeconds(8));

    var task = (await F.GetTaskAsync(ack.TaskId()))!;
    Assert.Equal(AgentTaskStatus.Completed, task.Status);
    Assert.Null(task.Error);
    Assert.Equal(2, (await F.GetHistoryAsync(task.Id)).Count);
  }

  [DockerFact]
  public async Task IT_W7_16_SubmittedTaskCanExpire()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "echo");
    var taskId = await F.InsertTaskAsync(caller.AgentId, target.AgentId, "echo", DateTimeOffset.UtcNow.AddSeconds(-1));

    await WaitForTaskStatusAsync(F, taskId, AgentTaskStatus.Failed);

    var task = (await F.GetTaskAsync(taskId))!;
    Assert.Equal("TASK_TIMEOUT", task.Error!.Code);
    var history = Assert.Single(await F.GetHistoryAsync(taskId));
    Assert.Equal(AgentTaskStatus.Submitted, history.FromStatus);
    Assert.Equal(AgentTaskStatus.Failed, history.ToStatus);
  }

  [DockerFact]
  public async Task IT_W7_17_ChildDeadlineIsBoundByParent()
  {
    var a = await F.RegisterAsync("a", domain);
    var b = await F.RegisterAsync("b", domain, "parent");
    var c = await F.RegisterAsync("c", domain, "child");
    await using var cClient = await F.ConnectAsync(c);
    cClient.Silent("child");
    await using var bClient = await F.ConnectAsync(b);
    var childAck = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
    bClient.Handle("parent", async invocation =>
    {
      // The parent has already used part of its 2 s; the child must not get a later deadline than the parent.
      await Task.Delay(800);
      childAck.TrySetResult(await bClient.CreateAsync(c.AgentId, "child", null, invocation.TaskId));
      return new InvocationResult("completed", null, null, SuppressReply: true);
    });
    await using var aClient = await F.ConnectAsync(a);

    var rootAck = await aClient.CreateAsync(b.AgentId, "parent");
    var child = await childAck.Task.WaitAsync(TimeSpan.FromSeconds(6));

    Assert.True(child.Accepted(), child.ToString());
    var rootTask = (await F.GetTaskAsync(rootAck.TaskId()))!;
    var childTask = (await F.GetTaskAsync(child.TaskId()))!;
    Assert.Equal(rootTask.Id, childTask.ParentTaskId);
    Assert.Equal(1, childTask.Depth);
    Assert.Equal(rootTask.DeadlineAt, childTask.DeadlineAt);
    Assert.True(childTask.CreatedAt - rootTask.CreatedAt >= TimeSpan.FromMilliseconds(500), "the child was created well after its parent");
  }

  [DockerFact]
  public async Task IT_W7_18_RootDeadlineUsesDefaultTimeout()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "work");
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Silent("work");
    await using var callerClient = await F.ConnectAsync(caller);

    var ack = await callerClient.CreateAsync(target.AgentId, "work");

    var task = (await F.GetTaskAsync(ack.TaskId()))!;
    var expected = TimeSpan.FromSeconds(F.TaskOptionValues.DefaultTaskTimeoutSeconds);
    Assert.InRange((task.DeadlineAt - task.CreatedAt).TotalMilliseconds, expected.TotalMilliseconds - 1, expected.TotalMilliseconds + 1);
  }

  [DockerFact]
  public async Task IT_W7_19_TwoHostsExpireTasksExactlyOnce()
  {
    using var second = fixture.CreateVariant();
    _ = second.Services; // the second host and its timeout worker are running next to the main host
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "echo");
    var taskIds = new List<Guid>();
    for (var index = 0; index < 10; index++)
      taskIds.Add(await F.InsertTaskAsync(caller.AgentId, target.AgentId, "echo", DateTimeOffset.UtcNow.AddSeconds(-1)));

    foreach (var taskId in taskIds)
      await WaitForTaskStatusAsync(F, taskId, AgentTaskStatus.Failed, TimeSpan.FromSeconds(12));

    foreach (var taskId in taskIds)
    {
      var history = await F.GetHistoryAsync(taskId);
      Assert.Equal(1, history.Count(entry => entry.ToStatus == AgentTaskStatus.Failed));
      Assert.Single(await F.GetAuditAsync("task.status_changed", taskId: taskId));
    }
  }

  [DockerFact]
  public async Task IT_W7_20_WorkerSurvivesRepositoryFailure()
  {
    var failure = new FailureSwitch { Enabled = true };
    using var flaky = fixture.CreateVariant(configureServices: services =>
    {
      services.RemoveAll<ITaskRepository>();
      services.AddScoped<TaskRepository>();
      services.AddScoped<ITaskRepository>(provider => new FlakyTaskRepository(provider.GetRequiredService<TaskRepository>(), failure));
    });
    _ = flaky.Services; // starts the host and its worker

    // The worker's first ticks fail; it must log and keep ticking instead of stopping.
    await TestWait.UntilAsync(() => failure.Failures >= 2, "two failed worker ticks", TimeSpan.FromSeconds(10));
    failure.Enabled = false;
    var successesBefore = failure.Successes;

    await TestWait.UntilAsync(() => failure.Successes > successesBefore, "a successful worker tick after the failures", TimeSpan.FromSeconds(10));
  }

  // ---- IT-W7-21 .. 27: acknowledgement based redelivery --------------------------------------------------------------

  /// <summary>Caller creates a task for a target that answers after a short delay, then disconnects before the result exists.</summary>
  private async Task<(RegisteredAgent Caller, RecordingHubClient CallerClient, RecordingHubClient TargetClient, Guid TaskId)> OfflineCallerTaskAsync(AersTestFactory factory)
  {
    var caller = await factory.RegisterAsync("caller", domain);
    var target = await factory.RegisterAsync("target", domain, "slow");
    var targetClient = await factory.ConnectAsync(target);
    targetClient.Handle("slow", async _ =>
    {
      await Task.Delay(500);
      return RecordingHubClient.Completed(new { message = "late" });
    });
    var callerClient = await factory.ConnectAsync(caller);
    var ack = await callerClient.CreateAsync(target.AgentId, "slow");
    await callerClient.DisconnectAsync();
    await WaitForTaskStatusAsync(factory, ack.TaskId(), AgentTaskStatus.Completed);
    return (caller, callerClient, targetClient, ack.TaskId());
  }

  [DockerFact]
  public async Task IT_W7_21_OfflineCallerResultIsRecoverable()
  {
    var (caller, callerClient, targetClient, taskId) = await OfflineCallerTaskAsync(F);
    await using var _ = callerClient;
    await using var __ = targetClient;

    Assert.Null((await F.GetTaskAsync(taskId))!.AcknowledgedAt);
    Assert.Empty(callerClient.ResultsFor(taskId));
    using var response = await F.GetAsync($"tasks/{taskId:D}", caller.ApiKey);
    using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("completed", body.RootElement.GetProperty("status").GetString());
    Assert.Equal("late", body.RootElement.GetProperty("output").GetProperty("message").GetString());
  }

  [DockerFact]
  public async Task IT_W7_22_ReconnectRedeliversAndAcknowledges()
  {
    var (_, callerClient, targetClient, taskId) = await OfflineCallerTaskAsync(F);
    await using var _1 = callerClient;
    await using var _2 = targetClient;

    await callerClient.ReconnectAsync();
    var redelivered = await callerClient.WaitForResultAsync(taskId);
    Assert.Equal("completed", redelivered.Status);

    var ack = await callerClient.AckAsync(taskId);
    Assert.True(ack.Accepted());
    Assert.Equal("completed", ack.Status());
    Assert.NotNull((await F.GetTaskAsync(taskId))!.AcknowledgedAt);

    // An acknowledged result is not delivered again.
    var delivered = callerClient.ResultsFor(taskId).Count;
    await callerClient.DisconnectAsync();
    await callerClient.ReconnectAsync();
    await TestWait.StaysFalseAsync(() => callerClient.ResultsFor(taskId).Count > delivered, TimeSpan.FromMilliseconds(800), "a second redelivery after the acknowledgement");
    Assert.True((await callerClient.AckAsync(taskId)).Accepted(), "task.ack is idempotent");
  }

  [DockerFact]
  public async Task IT_W7_23_OnlineCallerReceivesOnce()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "echo");
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Echo("echo");
    await using var callerClient = await F.ConnectAsync(caller);

    var ack = await callerClient.CreateAsync(target.AgentId, "echo");
    await callerClient.WaitForResultAsync(ack.TaskId());

    await TestWait.StaysFalseAsync(() => callerClient.ResultsFor(ack.TaskId()).Count > 1, TimeSpan.FromMilliseconds(800), "a duplicate push to an online caller");
    Assert.Null((await F.GetTaskAsync(ack.TaskId()))!.AcknowledgedAt);
  }

  [DockerFact]
  public async Task IT_W7_24_OfflineTimeoutIsRedelivered()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "work");
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Silent("work");
    await using var callerClient = await F.ConnectAsync(caller);

    var ack = await callerClient.CreateAsync(target.AgentId, "work");
    await callerClient.DisconnectAsync();
    await WaitForTaskStatusAsync(F, ack.TaskId(), AgentTaskStatus.Failed);
    Assert.Empty(callerClient.ResultsFor(ack.TaskId()));

    await callerClient.ReconnectAsync();
    var redelivered = await callerClient.WaitForResultAsync(ack.TaskId());

    Assert.Equal("failed", redelivered.Status);
    Assert.Equal("TASK_TIMEOUT", redelivered.ErrorCode);
  }

  [DockerFact]
  public async Task IT_W7_25_WorkingTaskAckIsRejected()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "work");
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Silent("work");
    await using var callerClient = await F.ConnectAsync(caller);
    var ack = await callerClient.CreateAsync(target.AgentId, "work");

    var rejected = await callerClient.AckAsync(ack.TaskId());

    Assert.False(rejected.Accepted());
    Assert.Equal("TASK_STATE_CONFLICT", rejected.ErrorCode());
    Assert.Null((await F.GetTaskAsync(ack.TaskId()))!.AcknowledgedAt);
  }

  [DockerFact]
  public async Task IT_W7_26_CrossCallerAckIsRejected()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "echo");
    var third = await F.RegisterAsync("third", domain);
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Echo("echo");
    await using var callerClient = await F.ConnectAsync(caller);
    await using var thirdClient = await F.ConnectAsync(third);
    var ack = await callerClient.CreateAsync(target.AgentId, "echo");
    await WaitForTaskStatusAsync(F, ack.TaskId(), AgentTaskStatus.Completed);

    var byThird = await thirdClient.AckAsync(ack.TaskId());
    var byTarget = await targetClient.AckAsync(ack.TaskId());

    Assert.False(byThird.Accepted());
    Assert.Equal("TASK_ACCESS_FORBIDDEN", byThird.ErrorCode());
    Assert.False(byTarget.Accepted());
    Assert.Equal("TASK_ACCESS_FORBIDDEN", byTarget.ErrorCode());
    Assert.Null((await F.GetTaskAsync(ack.TaskId()))!.AcknowledgedAt);
  }

  [DockerFact]
  public async Task IT_W7_27_RedeliveryBatchIsBounded()
  {
    using var variant = fixture.CreateVariant(new Dictionary<string, string?> { ["Aers:Tasks:RedeliveryBatchSize"] = "3" });
    var caller = await variant.RegisterAsync("caller", domain);
    var target = await variant.RegisterAsync("target", domain, "echo");
    var now = DateTimeOffset.UtcNow;
    var seeded = new List<Guid>();
    for (var index = 0; index < 5; index++)
      seeded.Add(await variant.InsertTaskAsync(caller.AgentId, target.AgentId, "echo", now.AddMinutes(5), AgentTaskStatus.Completed, now.AddSeconds(index - 10)));

    await using var callerClient = await variant.ConnectAsync(caller);
    await TestWait.UntilAsync(() => callerClient.Of("task.result").Count >= 3, "three redelivered results");
    await TestWait.StaysFalseAsync(() => callerClient.Of("task.result").Count > 3, TimeSpan.FromMilliseconds(700), "more than one batch of redelivered results");

    // Ordered by completion time: the three oldest unacknowledged results come first.
    Assert.Equal(seeded.Take(3), callerClient.Of("task.result").Select(envelope => envelope.TaskId!.Value));
  }

  // ---- IT-W7-28 .. 29: target disconnect ------------------------------------------------------------------------------

  private AersTestFactory SlowDeadlineVariant() =>
    fixture.CreateVariant(new Dictionary<string, string?> { ["Aers:Tasks:DefaultTaskTimeoutSeconds"] = "30" });

  [DockerFact]
  public async Task IT_W7_28_TargetReconnectKeepsTaskAccepted()
  {
    // A long task deadline keeps TASK_TIMEOUT out of the picture: only the disconnect grace (2 s) is under test.
    using var variant = SlowDeadlineVariant();
    var caller = await variant.RegisterAsync("caller", domain);
    var target = await variant.RegisterAsync("target", domain, "work");
    await using var targetClient = await variant.ConnectAsync(target);
    targetClient.Silent("work");
    await using var callerClient = await variant.ConnectAsync(caller);
    var ack = await callerClient.CreateAsync(target.AgentId, "work");
    var invocation = await targetClient.WaitForInvocationAsync();

    await targetClient.DisconnectAsync();
    await targetClient.ReconnectAsync();
    var result = await targetClient.SendResultAsync(invocation.TaskId!.Value, "completed", new { message = "back" }, null);

    Assert.True(result.Accepted());
    Assert.Equal("completed", result.Status());
    Assert.Equal(AgentTaskStatus.Completed, (await variant.GetTaskAsync(ack.TaskId()))!.Status);
    var forwarded = await callerClient.WaitForResultAsync(ack.TaskId());
    Assert.Equal("completed", forwarded.Status);
  }

  [DockerFact]
  public async Task IT_W7_29_TargetDisconnectUsesGracePeriod()
  {
    using var variant = SlowDeadlineVariant();
    var caller = await variant.RegisterAsync("caller", domain);
    var target = await variant.RegisterAsync("target", domain, "work");
    await using var targetClient = await variant.ConnectAsync(target);
    targetClient.Silent("work");
    await using var callerClient = await variant.ConnectAsync(caller);
    var ack = await callerClient.CreateAsync(target.AgentId, "work");
    await targetClient.WaitForInvocationAsync();

    await targetClient.DisconnectAsync();
    var disconnectedAt = DateTimeOffset.UtcNow;

    // Nothing is failed at the moment of the disconnect.
    Assert.Equal(AgentTaskStatus.Working, (await variant.GetTaskAsync(ack.TaskId()))!.Status);

    await WaitForTaskStatusAsync(variant, ack.TaskId(), AgentTaskStatus.Failed, TimeSpan.FromSeconds(12));
    var task = (await variant.GetTaskAsync(ack.TaskId()))!;
    Assert.Equal("TARGET_UNAVAILABLE", task.Error!.Code);
    Assert.True(task.Error.Retryable);
    Assert.True(task.CompletedAt >= disconnectedAt.AddMilliseconds(1500), "the task must wait for the grace period before it fails");
    var pushed = await callerClient.WaitForResultAsync(ack.TaskId());
    Assert.Equal("TARGET_UNAVAILABLE", pushed.ErrorCode);
  }

  // ---- IT-W7-30 -------------------------------------------------------------------------------------------------------

  [DockerFact]
  public async Task IT_W7_30_Week6GetTaskNotFoundPrecedesForbidden()
  {
    var caller = await F.RegisterAsync("caller", domain);

    using var response = await F.GetAsync($"tasks/{Guid.NewGuid():D}", caller.ApiKey);
    using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    Assert.Equal("TASK_NOT_FOUND", json.RootElement.GetProperty("code").GetString());
  }
}
