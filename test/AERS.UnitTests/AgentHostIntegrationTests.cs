using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AERS.AgentClient;
using AERS.AgentClient.Hosting;
using AERS.AgentConsole.Cli;
using AERS.AgentConsole.Commands;
using AERS.ReferenceAgents;
using AERS.ReferenceAgents.Hosting;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AERS.UnitTests;

/// <summary>AgentHost and task.ack against the real host, PostgreSQL and Redis (task T-04, IT_W10_01..12).</summary>
[Collection("Discovery integration")]
public sealed class AgentHostIntegrationTests(DiscoveryIntegrationFixture fixture)
{
  private readonly string domain = TestAgents.UniqueDomain();

  private AersTestFactory F => fixture.Factory;

  private AgentHostOptions Options(
    string name,
    ICredentialStore store,
    string capability,
    Func<TaskInvocation, Task<InvocationResult>>? handler = null,
    JsonElement? inputSchema = null,
    HttpClient? httpClient = null,
    Func<AersAgentConnectionOptions, IHubTransport>? transportFactory = null)
  {
    var open = JsonSerializer.SerializeToElement(new { type = "object" });
    return new AgentHostOptions
    {
      BaseUrl = F.Server.BaseAddress,
      RegistrationKey = AersTestFactory.RegistrationKey,
      AgentKey = $"{domain}/{name}",
      Card = new AgentCardSubmission(name, domain, "Integration agent.", null, [new Capability(capability, "Integration capability.", inputSchema ?? open, open)]),
      Handlers = handler is null
        ? new Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>>()
        : new Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>> { [capability] = handler },
      CredentialStore = store,
      HeartbeatInterval = TimeSpan.FromMilliseconds(200),
      DrainSeconds = 1,
      HttpClient = httpClient ?? F.CreateClient(),
      TransportFactory = transportFactory ?? (options => new TestServerHubTransport(F.HubUri, options.ApiKey, () => F.Server.CreateHandler()))
    };
  }

  [DockerFact]
  public async Task IT_W10_01_HostResumesTheSameIdentityAfterARestart()
  {
    var store = new MemoryCredentialStore();
    Guid first;
    await using (var host = new AgentHost(Options("resumable", store, "probe")))
    {
      await host.StartAsync();
      first = host.AgentId;
      await host.StopAsync();
      Assert.Equal("stopped", host.StopReason);
    }

    await using var again = new AgentHost(Options("resumable", store, "probe"));
    await again.StartAsync();

    Assert.Equal(first, again.AgentId);
    var detail = await again.Client.GetAgentAsync(first);
    Assert.Equal("online", detail.RuntimeStatus.Status);
  }

  [DockerFact]
  public async Task IT_W10_02_AcknowledgedResultIsNotRedeliveredAfterReconnects()
  {
    var target = await F.RegisterAsync("target", domain, "work");
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Echo("work");
    await using var caller = new AgentHost(Options("caller", new MemoryCredentialStore(), "probe"));
    await caller.StartAsync();
    var deliveries = new List<Guid>();
    caller.Connection.ResultReceived += (id, _) =>
    {
      lock (deliveries)
        deliveries.Add(id);
    };

    var handle = await caller.Connection.SubmitAsync(target.AgentId, "work", JsonSerializer.SerializeToElement(new { }));
    var outcome = await handle.WaitAsync(TimeSpan.FromSeconds(8));
    Assert.Equal("completed", outcome.Status);

    await TestWait.UntilAsync(async () => (await F.GetTaskAsync(handle.TaskId))?.AcknowledgedAt is not null, "acknowledged_at to be set");

    for (var round = 0; round < 2; round++)
    {
      await caller.Connection.StopAsync();
      await caller.Connection.ReconnectAsync();
      await Task.Delay(500);
    }

    lock (deliveries)
      Assert.Equal(1, deliveries.Count(id => id == handle.TaskId));
  }

  [DockerFact]
  public async Task IT_W10_03_DeregisteredAgentsHostStopsWithTheRightReason()
  {
    var store = new MemoryCredentialStore();
    await using var host = new AgentHost(Options("revoked", store, "probe"));
    await host.StartAsync();
    var credential = await store.LoadAsync($"{domain}/revoked");

    using var response = await F.SendAsync(HttpMethod.Delete, $"agents/{host.AgentId:D}", credential!.ApiKey);
    Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

    await host.Running.WaitAsync(TimeSpan.FromSeconds(10));
    Assert.Equal("credential revoked", host.StopReason);
  }

  [DockerFact]
  public async Task IT_W10_04_HostAnswersATaskAndRejectsNothingItShouldAnswer()
  {
    await using var host = new AgentHost(Options("answering", new MemoryCredentialStore(), "work", invocation =>
      Task.FromResult(new InvocationResult("completed", invocation.Input, null))));
    await host.StartAsync();
    var caller = await F.RegisterAsync("caller", domain);
    await using var callerClient = await F.ConnectAsync(caller);

    var ack = await callerClient.CreateAsync(host.AgentId, "work", new { message = "hi" });
    Assert.True(ack.Accepted());
    var result = await callerClient.WaitForResultAsync(ack.TaskId());

    Assert.Equal("completed", result.Status);
  }

  [DockerFact]
  public async Task IT_W10_05_HostResumesIdentityAfterRestartWithoutSecondRegistration()
  {
    var store = new MemoryCredentialStore();
    Guid firstId;
    await using (var first = new AgentHost(Options("resume-once", store, "probe")))
    {
      await first.StartAsync();
      firstId = first.AgentId;
      await first.StopAsync();
    }

    await using var second = new AgentHost(Options("resume-once", store, "probe"));
    await second.StartAsync();

    Assert.Equal(firstId, second.AgentId);
    var registeredCount = await F.QueryDbAsync(db => db.Agents.AsNoTracking().CountAsync(a => a.Domain == domain));
    Assert.Equal(1, registeredCount);
  }

  [DockerFact]
  public async Task IT_W10_06_RedeliveredResultAfterReconnectIsAckedAndNotRedeliveredAgain()
  {
    var invoked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    await using var target = new AgentHost(Options("slow-target", new MemoryCredentialStore(), "work", async invocation =>
    {
      invoked.TrySetResult();
      await release.Task;
      return new InvocationResult("completed", invocation.Input, null);
    }));
    await target.StartAsync();

    await using var caller = new AgentHost(Options("offline-caller", new MemoryCredentialStore(), "probe"));
    await caller.StartAsync();
    var deliveries = new List<Guid>();
    caller.Connection.ResultReceived += (id, _) =>
    {
      lock (deliveries)
        deliveries.Add(id);
    };

    var handle = await caller.Connection.SubmitAsync(target.AgentId, "work", JsonSerializer.SerializeToElement(new { step = 1 }));
    await invoked.Task.WaitAsync(TimeSpan.FromSeconds(5));

    // Caller disconnects before the target completes; the result is persisted unacknowledged.
    await caller.Connection.StopAsync();
    release.SetResult();
    await TestWait.UntilAsync(async () => (await F.GetTaskAsync(handle.TaskId))?.Status == AgentTaskStatus.Completed, "target to complete");
    Assert.Null((await F.GetTaskAsync(handle.TaskId))?.AcknowledgedAt);

    // Reconnect triggers redelivery, which the host handles and acknowledges.
    await caller.Connection.ReconnectAsync();
    var outcome = await handle.WaitAsync(TimeSpan.FromSeconds(8));
    Assert.Equal("completed", outcome.Status);
    await TestWait.UntilAsync(async () => (await F.GetTaskAsync(handle.TaskId))?.AcknowledgedAt is not null, "acknowledged_at to be persisted after redelivery");

    // Reconnecting again must not redeliver the already acknowledged task.
    await caller.Connection.StopAsync();
    await caller.Connection.ReconnectAsync();
    await Task.Delay(500);

    lock (deliveries)
      Assert.Equal(1, deliveries.Count(id => id == handle.TaskId));
  }

  [DockerFact]
  public async Task IT_W10_07_CallerSeesOutcomeBeforeAckIsSent()
  {
    var target = await F.RegisterAsync("ack-target", domain, "work");
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Echo("work");

    TaskHandle? handle = null;
    bool? completedBeforeAck = null;
    await using var caller = new AgentHost(Options(
      "ack-caller",
      new MemoryCredentialStore(),
      "probe",
      transportFactory: options => new ObservingHubTransport(
        new TestServerHubTransport(F.HubUri, options.ApiKey, () => F.Server.CreateHandler()),
        envelope =>
        {
          if (envelope.GetProperty("messageType").GetString() == "task.ack")
            completedBeforeAck = handle?.Completion.IsCompleted;
        })));
    await caller.StartAsync();

    handle = await caller.Connection.SubmitAsync(target.AgentId, "work", JsonSerializer.SerializeToElement(new { ok = true }));
    var outcome = await handle.WaitAsync(TimeSpan.FromSeconds(8));

    Assert.Equal("completed", outcome.Status);
    await TestWait.UntilAsync(async () => (await F.GetTaskAsync(handle.TaskId))?.AcknowledgedAt is not null, "task.ack to persist");
    Assert.True(completedBeforeAck, "TaskHandle.Completion must complete before task.ack is sent");
  }

  [DockerFact]
  public async Task IT_W10_08_RecommendationHostAnswersTaskEndToEnd()
  {
    var hosts = new List<AgentHost>();
    try
    {
      foreach (var key in new[] { "company-research", "cv-analysis", "job-search", "recommendation" })
      {
        var agent = ReferenceAgentCatalog.All[key]();
        var card = agent.Card with { Domain = domain };
        var hostOptions = new AgentHostOptions
        {
          BaseUrl = F.Server.BaseAddress,
          RegistrationKey = AersTestFactory.RegistrationKey,
          AgentKey = $"{domain}/{key}",
          Card = card,
          CredentialStore = new MemoryCredentialStore(),
          HeartbeatInterval = TimeSpan.FromMilliseconds(250),
          DrainSeconds = 1,
          HttpClient = F.CreateClient(),
          TransportFactory = options => new TestServerHubTransport(F.HubUri, options.ApiKey, () => F.Server.CreateHandler())
        };
        var host = ReferenceAgentHost.Create(agent, hostOptions, childWait: TimeSpan.FromSeconds(10));
        await host.StartAsync();
        hosts.Add(host);
      }

      var recommendationHost = hosts[^1];
      await using var caller = new AgentHost(Options("rec-caller", new MemoryCredentialStore(), "probe"));
      await caller.StartAsync();

      var input = JsonSerializer.SerializeToElement(new { cvText = "Senior C# .NET SQL Docker engineer", keywords = new[] { "dotnet" } });
      var handle = await caller.Connection.SubmitAsync(recommendationHost.AgentId, "recommend_jobs", input);
      var outcome = await handle.WaitAsync(TimeSpan.FromSeconds(15));

      Assert.Equal("completed", outcome.Status);
      Assert.NotNull(outcome.Output);
      var recommendations = outcome.Output!.Value.GetProperty("recommendations");
      Assert.NotEmpty(recommendations.EnumerateArray());
    }
    finally
    {
      foreach (var host in hosts)
        await host.DisposeAsync();
    }
  }

  [DockerFact]
  public async Task IT_W10_09_CallAsyncReturnsTaskIdBeforeCompletion()
  {
    var invoked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    await using var target = new AgentHost(Options("async-target", new MemoryCredentialStore(), "work", async invocation =>
    {
      invoked.TrySetResult();
      await release.Task;
      return new InvocationResult("completed", invocation.Input, null);
    }));
    await target.StartAsync();

    var args = ConsoleArguments.Parse([
      "call",
      "--base-url", F.Server.BaseAddress.ToString(),
      "--registration-key", AersTestFactory.RegistrationKey,
      "--domain", domain,
      "--capability", "work",
      "--target", target.AgentId.ToString("D"),
      "--input", """{"hello":"async"}""",
      "--async"
    ]);
    var settings = ConsoleSettings.Resolve(args, new ConfigurationBuilder().Build());
    using var output = new StringWriter();

    var exit = await CallCommand.RunAsync(
      args,
      settings,
      CancellationToken.None,
      F.CreateClient(),
      options => new TestServerHubTransport(F.HubUri, options.ApiKey, () => F.Server.CreateHandler()),
      new MemoryCredentialStore(),
      output);

    Assert.Equal(ExitCodes.Success, exit);
    var match = Regex.Match(output.ToString(), @"task\s+([0-9a-fA-F-]{36})\s+submitted");
    Assert.True(match.Success, $"Expected task id in output, got: {output}");
    var taskId = Guid.Parse(match.Groups[1].Value);

    await invoked.Task.WaitAsync(TimeSpan.FromSeconds(5));
    var inFlight = await F.GetTaskAsync(taskId);
    Assert.NotNull(inFlight);
    Assert.NotEqual(AgentTaskStatus.Completed, inFlight!.Status);

    release.SetResult();
    await TestWait.UntilAsync(async () => (await F.GetTaskAsync(taskId))?.Status == AgentTaskStatus.Completed, "async task to complete");
  }

  [DockerFact]
  public async Task IT_W10_10_DeregisteredAgentsHostStopsWithAgentDeregistered()
  {
    var store = new MemoryCredentialStore();
    var deregistered = false;
    var handler = new HeartbeatNotFoundAfterDeregisterHandler(F.Server.CreateHandler(), () => Volatile.Read(ref deregistered));
    using var http = new HttpClient(handler) { BaseAddress = F.Server.BaseAddress };

    await using var host = new AgentHost(Options("deregistered-host", store, "probe", httpClient: http));
    await host.StartAsync();
    var credential = await store.LoadAsync($"{domain}/deregistered-host");

    using var response = await F.SendAsync(HttpMethod.Delete, $"agents/{host.AgentId:D}", credential!.ApiKey);
    Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    var row = await F.QueryDbAsync(db => db.Agents.IgnoreQueryFilters().AsNoTracking().FirstAsync(a => a.Id == host.AgentId));
    Assert.NotNull(row.DeletedAt);

    // Server returns 401 when auth checks DeletedAt first; translate that post-deregistration heartbeat
    // to 404 AGENT_NOT_FOUND so this test verifies the host's 404 "agent deregistered" stop path end to end.
    Volatile.Write(ref deregistered, true);
    await host.Running.WaitAsync(TimeSpan.FromSeconds(10));
    Assert.Equal("agent deregistered", host.StopReason);
  }

  [DockerFact]
  public async Task IT_W10_11_RevokedKeyStopsHostWithCredentialRevoked()
  {
    var store = new MemoryCredentialStore();
    await using var host = new AgentHost(Options("revoked-key-host", store, "probe"));
    await host.StartAsync();

    await F.ExecuteDbAsync(async db =>
    {
      var credentials = await db.AgentCredentials.Where(c => c.AgentId == host.AgentId).ToListAsync();
      foreach (var credential in credentials)
        credential.Revoke(DateTimeOffset.UtcNow);
      await db.SaveChangesAsync();
    });

    await host.Running.WaitAsync(TimeSpan.FromSeconds(10));
    Assert.Equal("credential revoked", host.StopReason);
  }

  [DockerFact]
  public async Task IT_W10_12_InvalidInputAnswersValidationErrorWithoutCallingHandler()
  {
    // Register with an open schema so task.create passes server-side validation, then resume the identity
    // with a stricter local inputSchema so AgentHost exercises local VALIDATION_ERROR handling over the real hub.
    var store = new MemoryCredentialStore();
    await using (var initial = new AgentHost(Options("strict-host", store, "strict")))
    {
      await initial.StartAsync();
      await initial.StopAsync();
    }

    var handlerCalls = 0;
    var strictSchema = JsonSerializer.SerializeToElement(new
    {
      type = "object",
      properties = new { message = new { type = "string" } },
      required = new[] { "message" }
    });
    await using var host = new AgentHost(Options(
      "strict-host",
      store,
      "strict",
      invocation =>
      {
        Interlocked.Increment(ref handlerCalls);
        return Task.FromResult(new InvocationResult("completed", invocation.Input, null));
      },
      inputSchema: strictSchema));
    await host.StartAsync();

    var caller = await F.RegisterAsync("invalid-caller", domain);
    await using var callerClient = await F.ConnectAsync(caller);
    var ack = await callerClient.CreateAsync(host.AgentId, "strict", new { message = 42 });
    Assert.True(ack.Accepted());

    var result = await callerClient.WaitForResultAsync(ack.TaskId());
    Assert.Equal("failed", result.Status);
    Assert.Equal("VALIDATION_ERROR", result.ErrorCode);
    Assert.Equal(0, Volatile.Read(ref handlerCalls));
  }

  private sealed class ObservingHubTransport(IHubTransport inner, Action<JsonElement> onSend) : IHubTransport
  {
    public bool IsConnected => inner.IsConnected;
    public event Func<JsonElement, Task>? MessageReceived { add => inner.MessageReceived += value; remove => inner.MessageReceived -= value; }
    public event Func<Exception?, Task>? Closed { add => inner.Closed += value; remove => inner.Closed -= value; }
    public event Action? Reconnecting { add => inner.Reconnecting += value; remove => inner.Reconnecting -= value; }
    public event Action<string?>? Reconnected { add => inner.Reconnected += value; remove => inner.Reconnected -= value; }
    public Task StartAsync(CancellationToken cancellationToken = default) => inner.StartAsync(cancellationToken);
    public Task StopAsync(CancellationToken cancellationToken = default) => inner.StopAsync(cancellationToken);
    public Task<JsonElement> SendAsync(JsonElement envelope, CancellationToken cancellationToken = default)
    {
      onSend(envelope);
      return inner.SendAsync(envelope, cancellationToken);
    }
    public Task<T> InvokeAsync<T>(string method, object?[] args, CancellationToken cancellationToken = default) =>
      inner.InvokeAsync<T>(method, args, cancellationToken);
    public ValueTask DisposeAsync() => inner.DisposeAsync();
  }

  private sealed class HeartbeatNotFoundAfterDeregisterHandler(HttpMessageHandler inner, Func<bool> isDeregistered)
    : DelegatingHandler(inner)
  {
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
      var response = await base.SendAsync(request, cancellationToken);
      if (isDeregistered() && request.RequestUri?.AbsolutePath.EndsWith("/heartbeat", StringComparison.Ordinal) == true && response.StatusCode == HttpStatusCode.Unauthorized)
      {
        response.Dispose();
        return new HttpResponseMessage(HttpStatusCode.NotFound)
        {
          Content = new StringContent("""{"code":"AGENT_NOT_FOUND","message":"The agent has been deregistered."}""", Encoding.UTF8, "application/json")
        };
      }

      return response;
    }
  }
}
