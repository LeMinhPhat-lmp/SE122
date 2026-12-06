using Domain.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;
using Xunit;

namespace AERS.UnitTests.MultiInstance;

/// <summary>
/// IT_W12_10 to IT_W12_40 (task T-09): two AERS instances behave as one system. Every test starts two in-process hosts with their
/// own instance id over the same PostgreSQL and Redis; agents are connected to a chosen instance. Exactly-once evidence comes
/// from the database (history and audit counts), never from logs.
/// </summary>
[Collection("Discovery integration")]
public sealed class BackplaneIntegrationTests(DiscoveryIntegrationFixture fixture)
{
  [DockerFact]
  public async Task IT_W12_10_CallerOnOneInstanceCallsTargetOnTheOther_BothDirections()
  {
    using var harness = new TwoInstanceHarness(fixture);
    var alice = await harness.RegisterAsync("alice", "echo");
    var bob = await harness.RegisterAsync("bob", "echo");
    await using var aliceClient = await harness.First.ConnectAsync(alice);
    await using var bobClient = await harness.Second.ConnectAsync(bob);
    aliceClient.Echo("echo", new { from = "alice" });

    // alice (instance 1) -> bob (instance 2): the invocation crosses the backplane, so do the working event and the result.
    var forward = await aliceClient.CreateAsync(bob.AgentId, "echo", new { n = 1 });
    Assert.True(forward.Accepted());
    var forwardId = forward.TaskId();
    var invocation = await bobClient.WaitForInvocationAsync();
    Assert.Equal(forwardId, invocation.TaskId);

    var working = await bobClient.SendEnvelopeAsync("task.status_event", new { taskId = forwardId, status = "working", result = (object?)null });
    Assert.True(working.Accepted());
    await aliceClient.WaitForAsync(
      envelope => envelope.MessageType == "task.status_event" && envelope.TaskId == forwardId && envelope.Status == "working",
      "the working event from the other instance");
    Assert.True((await bobClient.SendResultAsync(forwardId, "completed", new { from = "bob" }, null)).Accepted());
    var forwardResult = await aliceClient.WaitForResultAsync(forwardId);
    Assert.Equal("completed", forwardResult.Status);

    // bob (instance 2) -> alice (instance 1).
    var backward = await bobClient.CreateAsync(alice.AgentId, "echo", new { n = 2 });
    Assert.True(backward.Accepted());
    var backwardResult = await bobClient.WaitForResultAsync(backward.TaskId());
    Assert.Equal("completed", backwardResult.Status);
    Assert.Equal("alice", backwardResult.Payload.GetProperty("output").GetProperty("from").GetString());
  }

  [DockerFact]
  public async Task IT_W12_11_WhoamiReturnsTheInstanceOfEachConnection()
  {
    using var harness = new TwoInstanceHarness(fixture);
    var alice = await harness.RegisterAsync("alice");
    var bob = await harness.RegisterAsync("bob");
    await using var aliceClient = await harness.First.ConnectAsync(alice);
    await using var bobClient = await harness.Second.ConnectAsync(bob);

    var aliceIdentity = await aliceClient.Connection.GetServerInstanceAsync();
    var bobIdentity = await bobClient.Connection.GetServerInstanceAsync();

    Assert.Equal(harness.First.InstanceId, aliceIdentity.InstanceId);
    Assert.Equal(harness.Second.InstanceId, bobIdentity.InstanceId);
    var aliceMapping = await harness.First.RedisDb.HashGetAllAsync(harness.MappingKey(harness.First, alice.AgentId));
    var bobMapping = await harness.First.RedisDb.HashGetAllAsync(harness.MappingKey(harness.First, bob.AgentId));
    Assert.Contains(aliceMapping, entry => entry.Name == "instanceId" && entry.Value == harness.First.InstanceId);
    Assert.Contains(bobMapping, entry => entry.Name == "instanceId" && entry.Value == harness.Second.InstanceId);
  }

  [DockerFact]
  public async Task IT_W12_12_EachInstanceKeepsItsLivenessKeyFresh()
  {
    using var harness = new TwoInstanceHarness(fixture);
    await harness.WaitUntilAliveAsync(harness.First);
    await harness.WaitUntilAliveAsync(harness.Second);

    // The key outlives its own TTL only because the worker refreshes it: it must still exist after more than one TTL.
    await Task.Delay(TwoInstanceHarness.LivenessTtl + TimeSpan.FromSeconds(1));

    Assert.True(await harness.First.RedisDb.KeyExistsAsync(harness.LivenessKey(harness.First)));
    Assert.True(await harness.First.RedisDb.KeyExistsAsync(harness.LivenessKey(harness.Second)));
    var ttl = await harness.First.RedisDb.KeyTimeToLiveAsync(harness.LivenessKey(harness.First));
    Assert.NotNull(ttl);
    Assert.InRange(ttl!.Value, TimeSpan.Zero, TwoInstanceHarness.LivenessTtl);
  }

  [DockerFact]
  public async Task IT_W12_20_DeadInstance_TaskToItsTargetFailsAtOnceAsTargetUnavailable()
  {
    // GracefulShutdownCleanup=false on the second host makes its disposal behave like a crash: no clean-up, the liveness key just expires.
    using var harness = new TwoInstanceHarness(fixture, overridesForSecond: new Dictionary<string, string?> { ["Aers:Instance:GracefulShutdownCleanup"] = "false" });
    var caller = await harness.RegisterAsync("caller", "probe");
    var target = await harness.RegisterAsync("target", "echo");
    await using var callerClient = await harness.First.ConnectAsync(caller);
    var targetClient = await harness.Second.ConnectAsync(target);
    targetClient.Silent("echo");
    Assert.True((await callerClient.CreateAsync(target.AgentId, "echo")).Accepted());

    harness.Second.Dispose();
    await TestWait.UntilAsync(
      async () => !await harness.First.RedisDb.KeyExistsAsync(harness.LivenessKey(harness.Second)),
      "the liveness key of the dead instance to expire",
      TwoInstanceHarness.LivenessTtl + TimeSpan.FromSeconds(5));

    var started = DateTimeOffset.UtcNow;
    var ack = await callerClient.CreateAsync(target.AgentId, "echo");

    // Fails immediately, not after the 2 s task timeout of the test profile.
    Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(1.5));
    Assert.True(ack.Accepted());
    var result = await callerClient.WaitForResultAsync(ack.TaskId(), TimeSpan.FromSeconds(1.5));
    Assert.Equal("failed", result.Status);
    Assert.Equal("TARGET_UNAVAILABLE", result.ErrorCode);
    var row = await harness.First.GetTaskAsync(ack.TaskId());
    Assert.Equal(AgentTaskStatus.Failed, row!.Status);
  }

  [DockerFact]
  public async Task IT_W12_21_StaleMappingIsRemovedLazily_ButNeverWhileItsInstanceIsAlive()
  {
    using var harness = new TwoInstanceHarness(fixture);
    var caller = await harness.RegisterAsync("caller", "probe");
    var staleTarget = await harness.RegisterAsync("stale-target", "echo");
    var liveTarget = await harness.RegisterAsync("live-target", "echo");
    await using var callerClient = await harness.First.ConnectAsync(caller);
    await using var liveClient = await harness.Second.ConnectAsync(liveTarget);
    liveClient.Echo("echo");

    // A mapping left behind by an instance that is not alive (as after a crash) ...
    var staleKey = harness.MappingKey(harness.First, staleTarget.AgentId);
    await harness.First.RedisDb.HashSetAsync(staleKey, new HashEntry[]
    {
      new("connectionId", "ghost-connection"),
      new("instanceId", $"aers-dead-{harness.Suffix}"),
      new("connectedAt", DateTimeOffset.UtcNow.ToString("O"))
    });
    // ... and a mapping whose instance is alive, which must survive being resolved.
    var liveKey = harness.MappingKey(harness.First, liveTarget.AgentId);
    Assert.True(await harness.First.RedisDb.KeyExistsAsync(liveKey));

    var staleAck = await callerClient.CreateAsync(staleTarget.AgentId, "echo");
    var liveAck = await callerClient.CreateAsync(liveTarget.AgentId, "echo");

    var staleResult = await callerClient.WaitForResultAsync(staleAck.TaskId(), TimeSpan.FromSeconds(2));
    Assert.Equal("TARGET_UNAVAILABLE", staleResult.ErrorCode);
    Assert.False(await harness.First.RedisDb.KeyExistsAsync(staleKey), "the stale mapping must have been removed lazily");

    Assert.Equal("completed", (await callerClient.WaitForResultAsync(liveAck.TaskId())).Status);
    Assert.True(await harness.First.RedisDb.KeyExistsAsync(liveKey), "a mapping of a live instance must never be removed");
  }

  [DockerFact]
  public async Task IT_W12_22_GracefulStop_ReleasesMappings_AndTheWorkingTaskCompletesAfterTheTargetReconnects()
  {
    using var harness = new TwoInstanceHarness(fixture);
    var caller = await harness.RegisterAsync("caller", "probe");
    var target = await harness.RegisterAsync("target", "echo");
    await using var callerClient = await harness.First.ConnectAsync(caller);
    var targetClient = await harness.Second.ConnectAsync(target);
    targetClient.Silent("echo");

    var ack = await callerClient.CreateAsync(target.AgentId, "echo");
    var taskId = ack.TaskId();
    await targetClient.WaitForInvocationAsync();
    var mappingKey = harness.MappingKey(harness.First, target.AgentId);
    Assert.True(await harness.First.RedisDb.KeyExistsAsync(mappingKey));

    // Graceful stop of instance 2: not alive first, mappings released, connections drained.
    harness.Second.Dispose();
    Assert.False(await harness.First.RedisDb.KeyExistsAsync(harness.LivenessKey(harness.Second)));
    Assert.False(await harness.First.RedisDb.KeyExistsAsync(mappingKey));
    // The shutdown did not fail the working task: the target is within the grace period.
    Assert.Equal(AgentTaskStatus.Working, (await harness.First.GetTaskAsync(taskId))!.Status);

    // The target reconnects to the surviving instance and answers within the grace period (2 s in the test profile).
    await using var reconnected = await harness.First.ConnectAsync(target);
    var sent = await reconnected.SendResultAsync(taskId, "completed", new { survived = true }, null);
    Assert.True(sent.Accepted());

    var result = await callerClient.WaitForResultAsync(taskId);
    Assert.Equal("completed", result.Status);
    Assert.Equal(AgentTaskStatus.Completed, (await harness.First.GetTaskAsync(taskId))!.Status);
  }

  [DockerFact]
  public async Task IT_W12_30_ResultCompletedOnOneInstanceReachesACallerOnTheOtherLive_AndRedeliveryWorksAcrossInstances()
  {
    using var harness = new TwoInstanceHarness(fixture);
    var caller = await harness.RegisterAsync("caller", "probe");
    var target = await harness.RegisterAsync("target", "echo");
    await using var callerClient = await harness.Second.ConnectAsync(caller);
    await using var targetClient = await harness.First.ConnectAsync(target);
    targetClient.Echo("echo", new { n = 1 });

    // Live push over the backplane: completed on instance 1, caller connected to instance 2.
    var first = (await callerClient.CreateAsync(target.AgentId, "echo")).TaskId();
    Assert.Equal("completed", (await callerClient.WaitForResultAsync(first)).Status);

    // A second result is produced while the caller is away; the caller never acknowledges anything (the harness client does not ack).
    var second = (await callerClient.CreateAsync(target.AgentId, "echo")).TaskId();
    await callerClient.WaitForResultAsync(second);
    await callerClient.DisconnectAsync();
    // A result that completed while the caller was away: seeded directly, the same arrange step the Week 7 tests use.
    var third = await harness.First.InsertTaskAsync(
      caller.AgentId, target.AgentId, "echo", DateTimeOffset.UtcNow.AddMinutes(5), AgentTaskStatus.Completed);

    // The caller returns on the OTHER instance than before and still receives the unacknowledged results.
    await using var returned = await harness.First.ConnectAsync(caller);
    await returned.WaitForResultAsync(third, TimeSpan.FromSeconds(10));
    Assert.Equal("completed", (await returned.WaitForResultAsync(first)).Status);
    Assert.Equal("completed", (await returned.WaitForResultAsync(second)).Status);
  }

  [DockerFact]
  public async Task IT_W12_31_AcknowledgedResultIsNotRedeliveredAfterReconnectingToAnotherInstance()
  {
    using var harness = new TwoInstanceHarness(fixture);
    var caller = await harness.RegisterAsync("caller", "probe");
    var target = await harness.RegisterAsync("target", "echo");
    await using var callerClient = await harness.First.ConnectAsync(caller);
    await using var targetClient = await harness.Second.ConnectAsync(target);
    targetClient.Echo("echo");

    var taskId = (await callerClient.CreateAsync(target.AgentId, "echo")).TaskId();
    await callerClient.WaitForResultAsync(taskId);
    Assert.True((await callerClient.AckAsync(taskId)).Accepted());
    await callerClient.DisconnectAsync();

    await using var returned = await harness.Second.ConnectAsync(caller);
    await TestWait.StaysFalseAsync(() => returned.ResultsFor(taskId).Count > 0, TimeSpan.FromSeconds(1.5), "redelivery of an acknowledged result");
  }

  [DockerFact]
  public async Task IT_W12_32_RevocationOnOneInstanceAbortsTheConnectionHeldByTheOther()
  {
    using var harness = new TwoInstanceHarness(fixture);
    var agent = await harness.RegisterAsync("revoked", "echo");
    await using var client = await harness.Second.ConnectAsync(agent);
    Assert.True(client.IsConnected);

    // The deregistration is served by instance 1, the connection is held by instance 2: the Redis channel crosses the two.
    using var response = await harness.First.DeregisterAsync(agent);
    Assert.Equal(System.Net.HttpStatusCode.NoContent, response.StatusCode);

    await client.Closed.WaitAsync(TimeSpan.FromSeconds(8));
    Assert.False(client.IsConnected);
  }

  [DockerFact]
  public async Task IT_W12_33_TwoWorkersOnOneDatabase_EachExpiredTaskTransitionsExactlyOnce()
  {
    using var harness = new TwoInstanceHarness(fixture);
    var caller = await harness.RegisterAsync("caller", "probe");
    var target = await harness.RegisterAsync("target", "echo");
    await using var callerClient = await harness.Second.ConnectAsync(caller);
    await using var targetClient = await harness.First.ConnectAsync(target);
    targetClient.Silent("echo");

    var past = DateTimeOffset.UtcNow.AddSeconds(-30);
    var taskIds = new List<Guid>();
    for (var index = 0; index < 12; index++)
      taskIds.Add(await harness.First.InsertTaskAsync(caller.AgentId, target.AgentId, "echo", past, AgentTaskStatus.Working));

    // The background workers of both hosts are already scanning; two explicit ticks make the race certain.
    var workerOne = harness.First.Services.GetServices<IHostedService>().OfType<API.Workers.TaskTimeoutWorker>().Single();
    var workerTwo = harness.Second.Services.GetServices<IHostedService>().OfType<API.Workers.TaskTimeoutWorker>().Single();
    await Task.WhenAll(workerOne.RunOnceAsync(CancellationToken.None), workerTwo.RunOnceAsync(CancellationToken.None));

    foreach (var taskId in taskIds)
    {
      await TestWait.UntilAsync(async () => (await harness.First.GetTaskAsync(taskId))!.Status == AgentTaskStatus.Failed, $"task {taskId} to expire");
      await callerClient.WaitForResultAsync(taskId);
    }

    // Settle: a duplicate push or a second transition would show up in this window.
    await Task.Delay(TimeSpan.FromSeconds(2.5));
    foreach (var taskId in taskIds)
    {
      var history = await harness.First.GetHistoryAsync(taskId);
      Assert.Single(history, entry => entry.ToStatus == AgentTaskStatus.Failed);
      var audit = await harness.First.GetAuditAsync("task.status_changed", taskId: taskId);
      Assert.Single(audit);
      Assert.Single(callerClient.ResultsFor(taskId));
      Assert.Equal("TASK_TIMEOUT", callerClient.ResultsFor(taskId)[0].ErrorCode);
    }
  }

  [DockerFact]
  public async Task IT_W12_34_RateLimitIsSharedBetweenInstances()
  {
    using var harness = new TwoInstanceHarness(fixture, new Dictionary<string, string?>
    {
      ["Aers:Policy:RateLimit:WindowSeconds"] = "30",
      ["Aers:Policy:RateLimit:MaxTasksPerWindow"] = "5"
    });
    var caller = await harness.RegisterAsync("caller", "probe");
    var target = await harness.RegisterAsync("target", "echo");
    await using var callerOnFirst = await harness.First.ConnectAsync(caller);
    await using var targetClient = await harness.Second.ConnectAsync(target);
    targetClient.Echo("echo");
    await TestWait.UntilFreshWindowAsync(30, TimeSpan.FromSeconds(10));

    // The same agent over two connections (one per instance) is not possible (last connection wins), so the burst alternates
    // between the two instances through two HTTP-free hub connections of the SAME agent one after the other.
    var accepted = 0;
    for (var index = 0; index < 3; index++)
      accepted += (await callerOnFirst.CreateAsync(target.AgentId, "echo")).Accepted() ? 1 : 0;
    await using var callerOnSecond = await harness.Second.ConnectAsync(caller);
    for (var index = 0; index < 2; index++)
      accepted += (await callerOnSecond.CreateAsync(target.AgentId, "echo")).Accepted() ? 1 : 0;
    Assert.Equal(5, accepted);

    var sixth = await callerOnSecond.CreateAsync(target.AgentId, "echo");

    Assert.False(sixth.Accepted());
    Assert.Equal("RATE_LIMITED", sixth.ErrorCode());
  }

  [DockerFact]
  public async Task IT_W12_35_LostMappingOfALiveConnectionIsRepaired()
  {
    using var harness = new TwoInstanceHarness(fixture);
    var caller = await harness.RegisterAsync("caller", "probe");
    var target = await harness.RegisterAsync("target", "echo");
    await using var callerClient = await harness.First.ConnectAsync(caller);
    await using var targetClient = await harness.Second.ConnectAsync(target);
    targetClient.Echo("echo");
    var mappingKey = harness.MappingKey(harness.First, target.AgentId);

    // What a Redis restart does: the connection stays open, the mapping is gone.
    Assert.True(await harness.First.RedisDb.KeyDeleteAsync(mappingKey));

    await TestWait.UntilAsync(async () => await harness.First.RedisDb.KeyExistsAsync(mappingKey), "the mapping to be repaired", TimeSpan.FromSeconds(6));
    var ack = await callerClient.CreateAsync(target.AgentId, "echo");
    Assert.Equal("completed", (await callerClient.WaitForResultAsync(ack.TaskId())).Status);
  }

  [DockerFact]
  public async Task IT_W12_40_WithoutTheBackplaneARelayAcrossInstancesDoesNotWork()
  {
    var withoutBackplane = new Dictionary<string, string?> { ["Aers:Redis:UseBackplane"] = "false" };
    using var harness = new TwoInstanceHarness(fixture, withoutBackplane);
    var caller = await harness.RegisterAsync("caller", "probe");
    var target = await harness.RegisterAsync("target", "echo");
    await using var callerClient = await harness.First.ConnectAsync(caller);
    await using var targetClient = await harness.Second.ConnectAsync(target);
    targetClient.Echo("echo");

    // The mapping says "connection on instance 2" and instance 2 is alive, so the relay sends. Without the backplane, SignalR of
    // instance 1 has no such connection and drops the message without an error: the target never receives the invocation.
    var ack = await callerClient.CreateAsync(target.AgentId, "echo");
    Assert.True(ack.Accepted());
    await TestWait.StaysFalseAsync(() => targetClient.Invocations.Count > 0, TimeSpan.FromSeconds(1.5), "an invocation without a backplane");

    // The task ends by timeout (whichever instance's timeout worker wins CAS; without backplane instance 2 cannot push to caller on instance 1).
    await TestWait.UntilAsync(async () => (await harness.First.GetTaskAsync(ack.TaskId()))?.Status == AgentTaskStatus.Failed, "task to expire by timeout", TimeSpan.FromSeconds(8));
    var expired = await harness.First.GetTaskAsync(ack.TaskId());
    Assert.Equal("TASK_TIMEOUT", expired!.Error?.Code);
  }
}
