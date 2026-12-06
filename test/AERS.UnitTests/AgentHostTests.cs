using System.Net;
using System.Text;
using System.Text.Json;
using AERS.AgentClient;
using AERS.AgentClient.Hosting;
using AERS.ReferenceAgents;
using AERS.ReferenceAgents.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Http.Connections.Client;
using Xunit;

namespace AERS.UnitTests;

/// <summary>Unit tests of the acknowledgement, AgentHost and child-call behavior (task T-04) with a fake transport and a stub server.</summary>
public sealed class AgentHostTests
{
  private static readonly Uri Base = new("http://aers.test/");

  // ---- acknowledgements ------------------------------------------------------------------------------------------------

  [Fact]
  public async Task Ack_IsSentOnceAfterTheHandleCompleted_AndDuplicatesAreReAckedOnlyAfterAReconnect()
  {
    var transport = new FakeHubTransport();
    await using var connection = CreateConnection(transport);
    await connection.StartAsync();
    var taskId = Guid.NewGuid();
    transport.Respond = envelope => FakeHubTransport.Json(
      $$"""{"accepted":true,"taskId":"{{taskId:D}}","status":"working","error":null}""");
    var handle = await connection.SubmitAsync(Guid.NewGuid(), "echo", FakeHubTransport.Json("{}"));

    var completedWhenAcked = false;
    transport.Respond = envelope =>
    {
      if (envelope.GetProperty("messageType").GetString() == "task.ack")
        completedWhenAcked = handle.Completion.IsCompleted;
      return FakeHubTransport.Json("""{"accepted":true,"taskId":null,"status":null,"error":null}""");
    };
    var duplicates = new List<bool>();
    connection.ResultReceived += (_, duplicate) => duplicates.Add(duplicate);

    await transport.PushAsync("task.result", new { taskId, status = "completed", output = new { ok = true }, error = (object?)null });
    await TestWait.UntilAsync(() => transport.Of("task.ack").Count == 1, "the first task.ack");
    Assert.True(completedWhenAcked, "the ack must follow the completion of the handle");
    Assert.Equal(taskId.ToString("D"), transport.Of("task.ack")[0].GetProperty("payload").GetProperty("taskId").GetString());

    await transport.PushAsync("task.result", new { taskId, status = "completed", output = new { ok = true }, error = (object?)null });
    await Task.Delay(200);
    Assert.Single(transport.Of("task.ack"));
    Assert.Equal([false, true], duplicates);

    transport.RaiseReconnected();
    await transport.PushAsync("task.result", new { taskId, status = "completed", output = new { ok = true }, error = (object?)null });
    await TestWait.UntilAsync(() => transport.Of("task.ack").Count == 2, "the re-ack after a reconnect");
    Assert.Equal("completed", (await handle.Completion).Status);
  }

  [Fact]
  public async Task Ack_FollowsResultReceivedAndHandleCompletionPublication()
  {
    var transport = new FakeHubTransport();
    await using var connection = CreateConnection(transport);
    await connection.StartAsync();
    var taskId = Guid.NewGuid();
    transport.Respond = _ => FakeHubTransport.Json(
      $$"""{"accepted":true,"taskId":"{{taskId:D}}","status":"working","error":null}""");
    var handle = await connection.SubmitAsync(Guid.NewGuid(), "echo", FakeHubTransport.Json("{}"));

    var events = new List<string>();
    var continuationSeen = new TaskCompletionSource<TaskOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
    _ = handle.Completion.ContinueWith(task =>
    {
      continuationSeen.TrySetResult(task.Result);
    }, TaskScheduler.Default);

    connection.ResultReceived += (id, duplicate) =>
    {
      if (id == taskId && !duplicate)
      {
        lock (events)
          events.Add("result-received");
      }
    };
    var handleCompletedWhenAckSent = false;
    transport.Respond = envelope =>
    {
      if (envelope.GetProperty("messageType").GetString() == "task.ack")
      {
        handleCompletedWhenAckSent = handle.Completion.IsCompleted;
        lock (events)
          events.Add("task.ack");
      }

      return FakeHubTransport.Json("""{"accepted":true,"taskId":null,"status":null,"error":null}""");
    };

    await transport.PushAsync("task.result", new { taskId, status = "completed", output = new { ok = true }, error = (object?)null });
    await TestWait.UntilAsync(() => transport.Of("task.ack").Count == 1, "task.ack to be sent");
    var observedByContinuation = await continuationSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));

    Assert.True(handleCompletedWhenAckSent, "TaskHandle must already be completed when task.ack is sent");
    Assert.Equal("completed", observedByContinuation.Status);
    lock (events)
      Assert.Equal(["result-received", "task.ack"], events);
  }

  [Fact]
  public async Task Ack_IsNotSentWhenAutoAcknowledgeIsOff()
  {
    var transport = new FakeHubTransport();
    await using var connection = CreateConnection(transport, autoAcknowledge: false);
    await connection.StartAsync();

    await transport.PushAsync("task.result", new { taskId = Guid.NewGuid(), status = "completed", output = new { }, error = (object?)null });
    await Task.Delay(200);

    Assert.Empty(transport.Of("task.ack"));
  }

  [Fact]
  public async Task Ack_RejectedByTheServerIsRetriedOnTheNextRedelivery()
  {
    var transport = new FakeHubTransport
    {
      Respond = _ => FakeHubTransport.Json("""{"accepted":false,"taskId":null,"status":null,"error":{"code":"INTERNAL_ERROR","message":"x"}}""")
    };
    await using var connection = CreateConnection(transport);
    await connection.StartAsync();
    var taskId = Guid.NewGuid();

    await transport.PushAsync("task.result", new { taskId, status = "completed", output = new { }, error = (object?)null });
    await TestWait.UntilAsync(() => transport.Of("task.ack").Count == 1, "the first attempt");
    await transport.PushAsync("task.result", new { taskId, status = "completed", output = new { }, error = (object?)null });
    await TestWait.UntilAsync(() => transport.Of("task.ack").Count == 2, "the retry on redelivery");
  }

  [Fact]
  public async Task GetServerInstance_InvokesWhoami()
  {
    var transport = new FakeHubTransport();
    await using var connection = CreateConnection(transport);
    await connection.StartAsync();

    var identity = await connection.GetServerInstanceAsync();

    Assert.Equal(new ServerIdentity("aers-1", "connection-1"), identity);
    Assert.Equal(["Whoami"], transport.InvokedMethods);
  }

  // ---- transport options -----------------------------------------------------------------------------------------------

  [Theory]
  [InlineData(0, 0)]
  [InlineData(1, 1)]
  [InlineData(2, 2)]
  [InlineData(3, 5)]
  [InlineData(4, 10)]
  [InlineData(5, 10)]
  [InlineData(500, 10)]
  public void ReconnectSchedule_IsBoundedAndNeverGivesUp(int previousRetries, int expectedSeconds)
  {
    Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), AgentReconnectPolicy.DelayFor(previousRetries));
  }

  [Fact]
  public void WebSocketsOnly_SetsTransportAndSkipsNegotiation()
  {
    var options = new HttpConnectionOptions();
    SignalRHubTransport.Configure(options, new AersAgentConnectionOptions { HubUrl = new Uri(Base, "hubs/agent"), ApiKey = "key" });

    Assert.Equal(HttpTransportType.WebSockets, options.Transports);
    Assert.True(options.SkipNegotiation);
    Assert.Equal("key", options.Headers["X-Api-Key"]);

    var negotiated = new HttpConnectionOptions();
    SignalRHubTransport.Configure(negotiated, new AersAgentConnectionOptions { HubUrl = new Uri(Base, "hubs/agent"), WebSocketsOnly = false });
    Assert.False(negotiated.SkipNegotiation);
  }

  // ---- AgentHost ---------------------------------------------------------------------------------------------------------

  [Fact]
  public async Task InvalidInput_AnswersValidationErrorWithoutCallingTheHandler()
  {
    var calls = 0;
    var transport = new FakeHubTransport();
    await using var host = CreateHost(new StubAers(), transport, EchoHandler(() => calls++));
    await host.StartAsync();

    await PushInvocation(transport, new { message = 42 });
    await TestWait.UntilAsync(() => transport.Of("task.result").Count == 1, "the validation failure");

    var payload = transport.Of("task.result")[0].GetProperty("payload");
    Assert.Equal("failed", payload.GetProperty("status").GetString());
    Assert.Equal("VALIDATION_ERROR", payload.GetProperty("error").GetProperty("code").GetString());
    Assert.NotEmpty(payload.GetProperty("error").GetProperty("details").GetProperty("errors").EnumerateArray());
    Assert.Equal(0, calls);
  }

  [Fact]
  public async Task ValidInput_RunsTheHandlerAndRepliesCompleted()
  {
    var calls = 0;
    var transport = new FakeHubTransport();
    await using var host = CreateHost(new StubAers(), transport, EchoHandler(() => calls++));
    await host.StartAsync();

    await PushInvocation(transport, new { message = "hi" });
    await TestWait.UntilAsync(() => transport.Of("task.result").Count == 1, "the result");

    Assert.Equal("completed", transport.Of("task.result")[0].GetProperty("payload").GetProperty("status").GetString());
    Assert.Equal(1, calls);
  }

  [Fact]
  public async Task ThrowingHandler_RepliesFailedWithoutLeakingStackTrace_AndCallsObserver()
  {
    var transport = new FakeHubTransport();
    var observed = new List<(TaskInvocation Invocation, InvocationResult Result)>();
    var handlers = new Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>>
    {
      ["echo"] = _ => throw new InvalidOperationException("sensitive-internal-secret-detail")
    };
    var options = Options(new StubAers(), transport, handlers, false, new MemoryCredentialStore()) with
    {
      InvocationObserver = (inv, res) => observed.Add((inv, res))
    };
    await using var host = new AgentHost(options);
    await host.StartAsync();

    await PushInvocation(transport, new { message = "boom" });
    await TestWait.UntilAsync(() => transport.Of("task.result").Count == 1, "the failed task.result");

    var payload = transport.Of("task.result")[0].GetProperty("payload");
    Assert.Equal("failed", payload.GetProperty("status").GetString());
    var error = payload.GetProperty("error");
    Assert.Equal("INTERNAL_ERROR", error.GetProperty("code").GetString());
    var message = error.GetProperty("message").GetString() ?? string.Empty;
    Assert.DoesNotContain("sensitive-internal-secret-detail", message, StringComparison.Ordinal);
    Assert.DoesNotContain("InvalidOperationException", message, StringComparison.Ordinal);
    Assert.DoesNotContain("at AERS.", message, StringComparison.Ordinal);
    var entry = Assert.Single(observed);
    Assert.Equal("failed", entry.Result.Status);
    Assert.Equal("INTERNAL_ERROR", entry.Result.Error?.Code);
  }

  [Fact]
  public async Task MissingHandlerForCapability_RepliesCapabilityNotFound()
  {
    var transport = new FakeHubTransport();
    await using var connection = CreateConnection(transport);
    await connection.StartAsync();

    await transport.PushAsync("task.invoke", new
    {
      taskId = Guid.NewGuid(),
      rootTaskId = Guid.NewGuid(),
      parentTaskId = (Guid?)null,
      depth = 0,
      capability = "unregistered_capability",
      input = new { },
      policyContext = (object?)null
    });
    await TestWait.UntilAsync(() => transport.Of("task.result").Count == 1, "the CAPABILITY_NOT_FOUND task.result");

    var payload = transport.Of("task.result")[0].GetProperty("payload");
    Assert.Equal("failed", payload.GetProperty("status").GetString());
    Assert.Equal("CAPABILITY_NOT_FOUND", payload.GetProperty("error").GetProperty("code").GetString());
  }

  [Theory]
  [InlineData(HttpStatusCode.Unauthorized, "credential revoked")]
  [InlineData(HttpStatusCode.NotFound, "agent deregistered")]
  public async Task Heartbeat_RejectionStopsTheHostWithAClearReason(HttpStatusCode status, string reason)
  {
    var stub = new StubAers { HeartbeatStatus = status };
    var transport = new FakeHubTransport();
    await using var host = CreateHost(stub, transport, EchoHandler(() => { }), deregisterOnStop: true);
    await host.StartAsync();

    await host.Running.WaitAsync(TimeSpan.FromSeconds(5));

    Assert.Equal(reason, host.StopReason);
    Assert.False(transport.IsConnected, "End() must close the hub connection immediately without waiting for StopAsync");
    Assert.DoesNotContain(stub.Requests, request => request.StartsWith("DELETE", StringComparison.Ordinal));
  }

  [Fact]
  public async Task Heartbeat_TransientErrorsBackOffQuicklyAndResetOnSuccess()
  {
    var clock = new TestTimeProvider();
    var stub = new StubAers { TransientTimeoutCount = 4 };
    var transport = new FakeHubTransport();
    var options = Options(stub, transport, EchoHandler(() => { }), false, new MemoryCredentialStore()) with
    {
      HeartbeatInterval = TimeSpan.FromSeconds(15),
      TimeProvider = clock
    };
    await using var host = new AgentHost(options);
    await host.StartAsync();

    // Wait until the initial 15 s delay timer is registered, then drive the backoff sequence deterministically:
    // 15 s (fail #1) -> 1 s (fail #2) -> 2 s (fail #3) -> 5 s (fail #4) -> 5 s (ok) -> 15 s (next normal interval).
    await TestWait.UntilAsync(() => clock.RecordedDelays.Count >= 1, "initial 15 s heartbeat timer");
    clock.Advance(TimeSpan.FromSeconds(15));
    await TestWait.UntilAsync(() => clock.RecordedDelays.Count >= 2, "1 s backoff timer");
    clock.Advance(TimeSpan.FromSeconds(1));
    await TestWait.UntilAsync(() => clock.RecordedDelays.Count >= 3, "2 s backoff timer");
    clock.Advance(TimeSpan.FromSeconds(2));
    await TestWait.UntilAsync(() => clock.RecordedDelays.Count >= 4, "5 s backoff timer");
    clock.Advance(TimeSpan.FromSeconds(5));
    await TestWait.UntilAsync(() => clock.RecordedDelays.Count >= 5, "capped 5 s backoff timer");
    clock.Advance(TimeSpan.FromSeconds(5));
    await TestWait.UntilAsync(() => stub.SuccessfulHeartbeats >= 1 && clock.RecordedDelays.Count >= 6, "reset to 15 s after success");

    Assert.Equal(
      [
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15)
      ],
      clock.RecordedDelays.Take(6).ToArray());
    Assert.False(host.Running.IsCompleted);
  }

  [Fact]
  public async Task Heartbeat_TransientTimeoutDoesNotKillLoop_AndStopStillEndsPromptly()
  {
    var stub = new StubAers { TransientTimeoutCount = 1 };
    var transport = new FakeHubTransport();
    await using var host = CreateHost(stub, transport, EchoHandler(() => { }));
    await host.StartAsync();

    await TestWait.UntilAsync(() => stub.SuccessfulHeartbeats >= 2, "heartbeats to continue after a transient TaskCanceledException");
    Assert.False(host.Running.IsCompleted);
    Assert.Equal(1, stub.TimeoutsThrown);

    await host.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));
    Assert.True(host.Running.IsCompleted);
    Assert.Equal("stopped", host.StopReason);
  }

  [Fact]
  public async Task Stop_DoesNotDeregisterUnlessConfigured()
  {
    var stub = new StubAers();
    await using (var host = CreateHost(stub, new FakeHubTransport(), EchoHandler(() => { })))
    {
      await host.StartAsync();
      await host.StopAsync();
      Assert.Equal("stopped", host.StopReason);
    }

    Assert.DoesNotContain(stub.Requests, request => request.StartsWith("DELETE", StringComparison.Ordinal));

    var stub2 = new StubAers();
    await using (var host = CreateHost(stub2, new FakeHubTransport(), EchoHandler(() => { }), deregisterOnStop: true))
    {
      await host.StartAsync();
      await host.StopAsync();
    }

    Assert.Contains(stub2.Requests, request => request.StartsWith("DELETE", StringComparison.Ordinal));
  }

  [Fact]
  public async Task StoredCredential_IsResumedWithoutRegistering()
  {
    var stub = new StubAers();
    var store = new MemoryCredentialStore();
    var stored = new StoredCredential(Guid.NewGuid(), "aers_stored");
    await store.SaveAsync("agent", stored);
    await using var host = CreateHost(stub, new FakeHubTransport(), EchoHandler(() => { }), store: store);

    await host.StartAsync();

    Assert.Equal(stored.AgentId, host.AgentId);
    Assert.DoesNotContain(stub.Requests, request => request == "POST /agents/register");
  }

  [Fact]
  public async Task Stop_WaitsForRunningHandlers()
  {
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var transport = new FakeHubTransport();
    var handlers = new Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>>
    {
      ["echo"] = async invocation =>
      {
        started.TrySetResult();
        await release.Task;
        return new InvocationResult("completed", invocation.Input, null);
      }
    };
    await using var host = CreateHost(new StubAers(), transport, handlers);
    await host.StartAsync();
    await PushInvocation(transport, new { message = "slow" });
    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

    var stopping = host.StopAsync();
    await Task.Delay(200);
    Assert.False(stopping.IsCompleted, "the stop must wait for the running handler");

    release.SetResult();
    await stopping.WaitAsync(TimeSpan.FromSeconds(5));
  }

  [Fact]
  public void HandlerWithoutCapability_IsRejectedAtConstruction()
  {
    var handlers = new Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>> { ["other"] = EchoHandler(() => { })["echo"] };
    Assert.Throws<ArgumentException>(() => new AgentHost(Options(new StubAers(), new FakeHubTransport(), handlers, false, new MemoryCredentialStore())));
  }

  // ---- child calls (A83) -------------------------------------------------------------------------------------------------

  [Fact]
  public async Task CallChild_RejectionBecomesAFailedOutcomeAndPublishesANullChildId()
  {
    var transport = new FakeHubTransport
    {
      Respond = _ => FakeHubTransport.Json("""{"accepted":false,"taskId":null,"status":null,"error":{"code":"CYCLE_DETECTED","message":"cycle","details":{"rootTaskId":"x"}}}""")
    };
    await using var connection = CreateConnection(transport);
    await connection.StartAsync();
    var trace = new TraceCollector();
    var parent = Guid.NewGuid();

    var outcome = await ReferenceAgentHost.CallChildAsync(
      connection, trace, Guid.NewGuid(), "recommend_jobs", FakeHubTransport.Json("{}"), parent, TimeSpan.FromSeconds(1), CancellationToken.None);

    Assert.Equal("failed", outcome.Status);
    Assert.Equal("CYCLE_DETECTED", outcome.Error!.Code);
    Assert.Equal("x", outcome.Error.Details!.Value.GetProperty("rootTaskId").GetString());
    Assert.Null(trace.FindChildTaskId(parent, "recommend_jobs"));
  }

  [Fact]
  public async Task CallChild_PublishesTheCreatedChildTaskId()
  {
    var childId = Guid.NewGuid();
    var transport = new FakeHubTransport
    {
      Respond = _ => FakeHubTransport.Json($$"""{"accepted":true,"taskId":"{{childId:D}}","status":"working","error":null}""")
    };
    await using var connection = CreateConnection(transport);
    await connection.StartAsync();
    var trace = new TraceCollector();
    var parent = Guid.NewGuid();

    var call = ReferenceAgentHost.CallChildAsync(
      connection, trace, Guid.NewGuid(), "search_jobs", FakeHubTransport.Json("{}"), parent, TimeSpan.FromSeconds(5), CancellationToken.None);
    await TestWait.UntilAsync(() => trace.FindChildTaskId(parent, "search_jobs") is not null, "the child id to be published");
    await transport.PushAsync("task.result", new { taskId = childId, status = "completed", output = new { jobs = Array.Empty<object>() }, error = (object?)null });

    var outcome = await call;
    Assert.Equal("completed", outcome.Status);
    Assert.Equal(childId, trace.FindChildTaskId(parent, "search_jobs"));
  }

  // ---- helpers -----------------------------------------------------------------------------------------------------------

  private static AersAgentConnection CreateConnection(FakeHubTransport transport, bool autoAcknowledge = true) => new(
    new HttpClient { BaseAddress = Base },
    new AersAgentConnectionOptions { HubUrl = new Uri(Base, "hubs/agent"), ApiKey = "key", AutoAcknowledge = autoAcknowledge },
    transport);

  private static Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>> EchoHandler(Action onCall) => new()
  {
    ["echo"] = invocation =>
    {
      onCall();
      return Task.FromResult(new InvocationResult("completed", invocation.Input, null));
    }
  };

  private static AgentHost CreateHost(
    StubAers stub,
    FakeHubTransport transport,
    Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>> handlers,
    bool deregisterOnStop = false,
    MemoryCredentialStore? store = null) =>
    new(Options(stub, transport, handlers, deregisterOnStop, store ?? new MemoryCredentialStore()));

  private static AgentHostOptions Options(
    StubAers stub,
    FakeHubTransport transport,
    Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>> handlers,
    bool deregisterOnStop,
    MemoryCredentialStore store)
  {
    var schema = FakeHubTransport.Json("""{"type":"object","properties":{"message":{"type":"string"}},"required":["message"]}""");
    var open = FakeHubTransport.Json("""{"type":"object"}""");
    return new AgentHostOptions
    {
      BaseUrl = Base,
      RegistrationKey = "registration",
      AgentKey = "agent",
      Card = new AgentCardSubmission("Test Agent", "test", "A test agent.", null, [new Capability("echo", "Echo.", schema, open)]),
      Handlers = handlers,
      CredentialStore = store,
      HeartbeatInterval = TimeSpan.FromMilliseconds(50),
      DeregisterOnStop = deregisterOnStop,
      DrainSeconds = 2,
      HttpClient = new HttpClient(stub) { BaseAddress = Base },
      TransportFactory = _ => transport
    };
  }

  private static Task PushInvocation(FakeHubTransport transport, object input) =>
    transport.PushAsync("task.invoke", new
    {
      taskId = Guid.NewGuid(),
      rootTaskId = Guid.NewGuid(),
      parentTaskId = (Guid?)null,
      depth = 0,
      capability = "echo",
      input,
      policyContext = (object?)null
    });

  private sealed class StubAers : HttpMessageHandler
  {
    private readonly object gate = new();
    private readonly List<string> requests = [];
    private int timeoutsThrown;
    private int successfulHeartbeats;

    public HttpStatusCode HeartbeatStatus { get; init; } = HttpStatusCode.NoContent;

    public int TransientTimeoutCount { get; init; }

    public int TimeoutsThrown => Volatile.Read(ref timeoutsThrown);

    public int SuccessfulHeartbeats => Volatile.Read(ref successfulHeartbeats);

    public IReadOnlyList<string> Requests
    {
      get
      {
        lock (gate)
          return requests.ToArray();
      }
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
      var path = request.RequestUri!.AbsolutePath;
      lock (gate)
        requests.Add($"{request.Method} {path}");

      if (request.Method == HttpMethod.Post && path == "/agents/register")
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created)
        {
          Content = new StringContent($$"""{"agentId":"{{Guid.NewGuid():D}}","apiKey":"aers_test"}""", Encoding.UTF8, "application/json")
        });
      if (path.EndsWith("/heartbeat", StringComparison.Ordinal))
      {
        if (Interlocked.Increment(ref timeoutsThrown) <= TransientTimeoutCount)
          throw new TaskCanceledException("Simulated HttpClient timeout.");
        Interlocked.Decrement(ref timeoutsThrown);
        if (HeartbeatStatus == HttpStatusCode.NoContent)
          Interlocked.Increment(ref successfulHeartbeats);
        return Task.FromResult(new HttpResponseMessage(HeartbeatStatus));
      }
      return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
    }
  }
}
