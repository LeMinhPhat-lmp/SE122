using Microsoft.AspNetCore.SignalR.Client;
using AERS.AgentClient;
using Xunit;

namespace AERS.UnitTests;

/// <summary>Client side of task T-10 (contract A92): the connection survives a long outage and loses nothing (fake transport).</summary>
public sealed class AgentClientLongOutageTests
{
  private static readonly Uri Base = new("http://aers.test/");

  [Fact]
  public void RetryPolicy_NeverGivesUp_AndNeverWaitsLongerThanTenSeconds()
  {
    var policy = new AgentReconnectPolicy();

    for (long retry = 0; retry < 5000; retry++)
    {
      var delay = policy.NextRetryDelay(new RetryContext
      {
        PreviousRetryCount = retry,
        ElapsedTime = TimeSpan.FromMinutes(retry),
        RetryReason = new InvalidOperationException("outage")
      });

      Assert.NotNull(delay);
      Assert.InRange(delay!.Value, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }
  }

  [Fact]
  public async Task ManyReconnects_PendingTaskStillCompletes_HandlerStillAnswers_ResultIsAckedAgain()
  {
    var transport = new FakeHubTransport();
    await using var connection = new AersAgentConnection(
      new HttpClient { BaseAddress = Base },
      new AersAgentConnectionOptions { HubUrl = new Uri(Base, "hubs/agent"), ApiKey = "key", ResultSendRetryCount = 0 },
      transport);
    await connection.StartAsync();
    var echoed = 0;
    connection.RegisterInvocationHandler("echo", invocation =>
    {
      Interlocked.Increment(ref echoed);
      return Task.FromResult(new InvocationResult("completed", invocation.Input, null));
    });

    var taskId = Guid.NewGuid();
    transport.Respond = _ => FakeHubTransport.Json($$"""{"accepted":true,"taskId":"{{taskId:D}}","status":"working","error":null}""");
    var handle = await connection.SubmitAsync(Guid.NewGuid(), "echo", FakeHubTransport.Json("{}"));
    var disconnects = 0;
    connection.Disconnected += _ => Interlocked.Increment(ref disconnects);

    // A long outage looks like many reconnect cycles; the connection object, its handlers and its pending handles survive all of them.
    for (var cycle = 0; cycle < 50; cycle++)
      transport.RaiseReconnected();
    Assert.False(handle.Completion.IsCompleted);
    Assert.Equal(50, disconnects);

    await transport.PushAsync("task.invoke", new
    {
      taskId = Guid.NewGuid(), rootTaskId = Guid.NewGuid(), parentTaskId = (Guid?)null, depth = 0,
      capability = "echo", input = new { n = 1 }, policyContext = (object?)null
    });
    await TestWait.UntilAsync(() => transport.Of("task.result").Count == 1, "the handler to answer after the reconnects");
    Assert.Equal(1, echoed);

    // The server redelivers the result after the outage: the handle completes and the result is acknowledged.
    transport.Respond = _ => FakeHubTransport.Json("""{"accepted":true,"taskId":null,"status":null,"error":null}""");
    await transport.PushAsync("task.result", new { taskId, status = "completed", output = new { ok = true }, error = (object?)null });

    Assert.Equal("completed", (await handle.WaitAsync(TimeSpan.FromSeconds(2))).Status);
    await TestWait.UntilAsync(() => transport.Of("task.ack").Count == 1, "the redelivered result to be acknowledged");
  }
}
