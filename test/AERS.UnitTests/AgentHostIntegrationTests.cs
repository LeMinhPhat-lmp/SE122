using System.Text.Json;
using AERS.AgentClient;
using AERS.AgentClient.Hosting;
using Xunit;

namespace AERS.UnitTests;

/// <summary>AgentHost and task.ack against the real host, PostgreSQL and Redis (task T-04, IT_W10_01 onward).</summary>
[Collection("Discovery integration")]
public sealed class AgentHostIntegrationTests(DiscoveryIntegrationFixture fixture)
{
  private readonly string domain = TestAgents.UniqueDomain();

  private AersTestFactory F => fixture.Factory;

  private AgentHostOptions Options(string name, ICredentialStore store, string capability, Func<TaskInvocation, Task<InvocationResult>>? handler = null)
  {
    var schema = JsonSerializer.SerializeToElement(new { type = "object" });
    return new AgentHostOptions
    {
      BaseUrl = F.Server.BaseAddress,
      RegistrationKey = AersTestFactory.RegistrationKey,
      AgentKey = $"{domain}/{name}",
      Card = new AgentCardSubmission(name, domain, "Integration agent.", null, [new Capability(capability, "Integration capability.", schema, schema)]),
      Handlers = handler is null
        ? new Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>>()
        : new Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>> { [capability] = handler },
      CredentialStore = store,
      HeartbeatInterval = TimeSpan.FromMilliseconds(200),
      DrainSeconds = 1,
      HttpClient = F.CreateClient(),
      TransportFactory = options => new TestServerHubTransport(F.HubUri, options.ApiKey, () => F.Server.CreateHandler())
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
    Assert.Equal(System.Net.HttpStatusCode.NoContent, response.StatusCode);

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
}
