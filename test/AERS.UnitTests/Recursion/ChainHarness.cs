using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AERS.AgentClient;
using AERS.AgentClient.Hosting;
using AERS.AgentConsole.Demo;
using AERS.DummyAgent.Core.Behaviors;
using AERS.ReferenceAgents;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AERS.UnitTests.Recursion;

internal enum HopKind
{
  /// <summary>Completes at once.</summary>
  Leaf,
  /// <summary>Calls <see cref="HopSpec.Calls"/> (sequentially or in parallel) and propagates the first failure unchanged.</summary>
  Forward,
  /// <summary>Receives the invocation and never answers.</summary>
  Silent,
  /// <summary>Completes failed with <see cref="HopSpec.FailureCode"/>.</summary>
  Fail,
  /// <summary>Waits until every participant of <see cref="HopSpec.BarrierName"/> has arrived, then completes.</summary>
  Barrier,
  /// <summary>Completes after <see cref="HopSpec.Delay"/>.</summary>
  Slow,
  /// <summary>Drops its hub connection, reconnects at once, then behaves like <see cref="Forward"/>.</summary>
  ReconnectThenForward
}

internal sealed record HopCall(string Target, string Capability = ChainHarness.HopCapability, object? Input = null);

internal sealed record HopSpec(
  string Name,
  HopKind Kind = HopKind.Leaf,
  IReadOnlyList<HopCall>? Calls = null,
  bool Parallel = false,
  string FailureCode = "HOP_FAILURE",
  object? FailureDetails = null,
  TimeSpan? Delay = null,
  string? BarrierName = null,
  string Capability = ChainHarness.HopCapability);

internal sealed record RootCall(Guid TaskId, TaskOutcome Outcome);

/// <summary>Server settings of one harness. The timeout is long unless a test is about timeouts.</summary>
internal static class ChainProfile
{
  public static IReadOnlyDictionary<string, string?> Normal { get; } = new Dictionary<string, string?>
  {
    ["Aers:Policy:MaxRecursionDepth"] = "3",
    ["Aers:Policy:RateLimit:WindowSeconds"] = "60",
    ["Aers:Policy:RateLimit:MaxTasksPerWindow"] = "100",
    ["Aers:Tasks:DefaultTaskTimeoutSeconds"] = "10",
    ["Aers:Tasks:TimeoutScanIntervalSeconds"] = "1",
    ["Aers:Tasks:TargetDisconnectGraceSeconds"] = "2"
  };

  public static IReadOnlyDictionary<string, string?> With(params (string Key, string Value)[] changes)
  {
    var profile = new Dictionary<string, string?>(Normal);
    foreach (var (key, value) in changes)
      profile[key] = value;
    return profile;
  }
}

/// <summary>Lets N participants meet; used to prove that two calls really run at the same time.</summary>
internal sealed class ArrivalBarrier(int participants)
{
  private readonly TaskCompletionSource met = new(TaskCreationOptions.RunContinuationsAsynchronously);
  private int arrived;

  public Task ArriveAsync()
  {
    if (Interlocked.Increment(ref arrived) >= participants)
      met.TrySetResult();
    return met.Task.WaitAsync(TimeSpan.FromSeconds(3));
  }
}

/// <summary>
/// Builds the agents of one recursion test over a real in-process AERS host (own variant, shared PostgreSQL and Redis):
/// reference agents and Dummy <c>chain</c> agents through the demo's <see cref="AgentFactory"/>, plus generic "hop" nodes whose
/// topology is bound late, so cycles (A to B to A) can be built. Reused by the recursion matrix (T-07) and by T-10.
/// </summary>
internal sealed class ChainHarness : IAsyncDisposable
{
  public const string HopCapability = "hop";

  private static readonly TimeSpan ChildWait = TimeSpan.FromSeconds(30);
  private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

  private readonly AgentFactory factory;
  private readonly AgentSet factoryAgents = new();
  private readonly List<AgentHost> nodes = [];
  private readonly List<RecordingHubClient> rawClients = [];
  private readonly ConcurrentDictionary<string, Guid> ids = new(StringComparer.Ordinal);
  private readonly ConcurrentDictionary<string, AgentHost> hostsByName = new(StringComparer.Ordinal);
  private readonly ConcurrentDictionary<string, ArrivalBarrier> barriers = new(StringComparer.Ordinal);
  private readonly MemoryCredentialStore credentials = new();
  private readonly HttpClient httpClient;

  private ChainHarness(AersTestFactory server)
  {
    Server = server;
    Domain = TestAgents.UniqueDomain();
    Trace = new TraceCollector();
    httpClient = server.CreateClient();
    factory = new AgentFactory(
      new DemoEnvironment
      {
        BaseUrl = server.Server.BaseAddress,
        RegistrationKey = AersTestFactory.RegistrationKey,
        HttpClient = httpClient,
        TransportFactory = TransportFactory,
        HeartbeatInterval = TimeSpan.FromSeconds(5)
      },
      Trace);
  }

  public AersTestFactory Server { get; }

  public string Domain { get; }

  public TraceCollector Trace { get; }

  public static Task<ChainHarness> CreateAsync(DiscoveryIntegrationFixture fixture, IReadOnlyDictionary<string, string?>? overrides = null) =>
    Task.FromResult(new ChainHarness(fixture.CreateVariant(overrides ?? ChainProfile.Normal)));

  public Guid IdOf(string name) => ids[name];

  public AgentHost HostOf(string name) => hostsByName[name];

  public ArrivalBarrier Barrier(string name, int participants) => barriers.GetOrAdd(name, _ => new ArrivalBarrier(participants));

  // ---- building agents ------------------------------------------------------------------------------------------------

  private IHubTransport TransportFactory(AersAgentConnectionOptions options) =>
    new TestServerHubTransport(options.HubUrl, options.ApiKey, () => Server.Server.CreateHandler());

  /// <summary>Starts one of the four JobHunt reference agents (short key such as <c>job-search</c>) in the harness domain.</summary>
  public async Task<AgentHost> StartReferenceAsync(string key)
  {
    var hosted = factoryAgents.Add(await factory.StartReferenceAsync(ReferenceAgentCatalog.All[key](), Domain, CancellationToken.None));
    ids[key] = hosted.AgentId;
    hostsByName[key] = hosted.Host;
    return hosted.Host;
  }

  /// <summary>
  /// Starts <paramref name="agentCount"/> Dummy agents <c>chain-1 … chain-N</c>: all but the last use the <c>chain</c> behavior and
  /// call the next agent, the last one echoes. A root task to <c>chain-1</c> therefore creates agentCount - 1 child tasks and its
  /// deepest task has depth agentCount - 2 (the caller is not part of the chain).
  /// </summary>
  public async Task StartLinearChainAsync(int agentCount)
  {
    Guid? next = null;
    var nextCapability = string.Empty;
    for (var index = agentCount; index >= 1; index--)
    {
      var behavior = index == agentCount
        ? new DummyBehaviorOptions("echo")
        : new DummyBehaviorOptions("chain", NextAgentId: next, NextCapability: nextCapability);
      var name = $"chain-{index}";
      var hosted = factoryAgents.Add(await factory.StartDummyAsync(name, Domain, behavior, CancellationToken.None));
      ids[name] = hosted.AgentId;
      hostsByName[name] = hosted.Host;
      next = hosted.AgentId;
      nextCapability = behavior.Name;
    }
  }

  /// <summary>Starts a generic node. Targets named in <see cref="HopSpec.Calls"/> are resolved when the node makes the call.</summary>
  public async Task<AgentHost> StartHopAsync(HopSpec spec)
  {
    var box = new StrongBox<AgentHost?>();
    var handlers = new Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>>
    {
      [spec.Capability] = invocation => HandleAsync(spec, box, invocation)
    };
    var schema = JsonSerializer.SerializeToElement(new { type = "object" }, Json);
    var host = new AgentHost(new AgentHostOptions
    {
      BaseUrl = Server.Server.BaseAddress,
      RegistrationKey = AersTestFactory.RegistrationKey,
      Card = new AgentCardSubmission(
        spec.Name, Domain, "Recursion matrix node.", null, [new Capability(spec.Capability, "Hop capability.", schema, schema)]),
      CredentialStore = credentials,
      AgentKey = $"{Domain}/{spec.Name}",
      Handlers = handlers,
      HeartbeatInterval = TimeSpan.FromSeconds(5),
      DeregisterOnStop = true,
      DrainSeconds = 2,
      HttpClient = httpClient,
      TransportFactory = TransportFactory
    });
    box.Value = host;
    await host.StartAsync();
    ids[spec.Name] = host.AgentId;
    hostsByName[spec.Name] = host;
    nodes.Add(host);
    return host;
  }

  /// <summary>An agent driven through the raw hub client (it answers only when the test says so).</summary>
  public async Task<RecordingHubClient> StartRawAsync(string name, string capability = HopCapability)
  {
    var agent = await Server.RegisterAsync(name, Domain, capability);
    var client = await Server.ConnectAsync(agent);
    client.Silent(capability);
    ids[name] = agent.AgentId;
    rawClients.Add(client);
    return client;
  }

  private async Task<InvocationResult> HandleAsync(HopSpec spec, StrongBox<AgentHost?> box, TaskInvocation invocation)
  {
    Trace.RecordInvocation(spec.Name, invocation);
    switch (spec.Kind)
    {
      case HopKind.Silent:
        return new InvocationResult("completed", null, null, SuppressReply: true);
      case HopKind.Fail:
        return new InvocationResult("failed", null, new AERS.AgentClient.TaskError(
          spec.FailureCode,
          "Configured failure.",
          spec.FailureDetails is null ? null : JsonSerializer.SerializeToElement(spec.FailureDetails, Json)));
      case HopKind.Slow:
        await Task.Delay(spec.Delay ?? TimeSpan.FromMilliseconds(500));
        return Completed(spec);
      case HopKind.Barrier:
        await barriers[spec.BarrierName!].ArriveAsync();
        return Completed(spec);
      case HopKind.ReconnectThenForward:
        await box.Value!.Connection.StopAsync(CancellationToken.None);
        await box.Value.Connection.ReconnectAsync(CancellationToken.None);
        return await ForwardAsync(spec, box, invocation);
      case HopKind.Forward:
        return await ForwardAsync(spec, box, invocation);
      default:
        return Completed(spec);
    }
  }

  private async Task<InvocationResult> ForwardAsync(HopSpec spec, StrongBox<AgentHost?> box, TaskInvocation invocation)
  {
    var calls = spec.Calls ?? [];
    var outcomes = new List<TaskOutcome>();
    if (spec.Parallel)
    {
      outcomes.AddRange(await Task.WhenAll(calls.Select(call => CallChildAsync(spec.Name, box.Value!, call, invocation))));
    }
    else
    {
      foreach (var call in calls)
      {
        var outcome = await CallChildAsync(spec.Name, box.Value!, call, invocation);
        outcomes.Add(outcome);
        if (outcome.Status != "completed")
          break;
      }
    }

    var failed = outcomes.FirstOrDefault(outcome => outcome.Status != "completed");
    if (failed is not null)
      return new InvocationResult("failed", null, failed.Error ?? new AERS.AgentClient.TaskError("CHILD_CALL_FAILED", "A child task failed."));

    return new InvocationResult(
      "completed",
      JsonSerializer.SerializeToElement(new { via = spec.Name, children = outcomes.Select(outcome => outcome.Output) }, Json),
      null);
  }

  private async Task<TaskOutcome> CallChildAsync(string caller, AgentHost host, HopCall call, TaskInvocation parent)
  {
    var target = ids[call.Target];
    var input = JsonSerializer.SerializeToElement(call.Input ?? new { }, Json);
    TaskHandle handle;
    try
    {
      handle = await host.Connection.SubmitAsync(target, call.Capability, input, parent.TaskId, CancellationToken.None);
    }
    catch (AersApiException ex)
    {
      Trace.RecordChildCall(caller, parent.TaskId, call.Capability, target, null, "failed", ex.Code);
      return new TaskOutcome("failed", null, new AERS.AgentClient.TaskError(ex.Code, ex.Message, ex.Details));
    }

    var outcome = await handle.WaitAsync(ChildWait, CancellationToken.None);
    Trace.RecordChildCall(caller, parent.TaskId, call.Capability, target, handle.TaskId, outcome.Status, outcome.Error?.Code);
    return outcome;
  }

  private static InvocationResult Completed(HopSpec spec) =>
    new("completed", JsonSerializer.SerializeToElement(new { via = spec.Name }, Json), null);

  // ---- calling --------------------------------------------------------------------------------------------------------

  /// <summary>Submits a root task from <paramref name="caller"/> and waits for its outcome. A rejection at creation throws <see cref="AersApiException"/>.</summary>
  public async Task<RootCall> CallAsync(string caller, string target, string capability, object input, TimeSpan? wait = null)
  {
    var handle = await Submit(caller, target, capability, input);
    return new RootCall(handle.TaskId, await handle.WaitAsync(wait ?? TimeSpan.FromSeconds(30), CancellationToken.None));
  }

  public Task<TaskHandle> Submit(string caller, string target, string capability, object input) =>
    HostOf(caller).Connection.SubmitAsync(
      ids[target], capability, JsonSerializer.SerializeToElement(input, Json), null, CancellationToken.None);

  // ---- reading PostgreSQL and Redis ------------------------------------------------------------------------------------

  public Task<List<AgentTask>> RowsAsync(Guid rootTaskId) =>
    Server.QueryDbAsync(db => db.AgentTasks.AsNoTracking()
      .Where(task => task.RootTaskId == rootTaskId)
      .OrderBy(task => task.CreatedAt)
      .ThenBy(task => task.Depth)
      .ToListAsync());

  /// <summary>Polls until the tree has <paramref name="expectedCount"/> rows and all of them are terminal, then returns it.</summary>
  public async Task<List<AgentTask>> TerminalTreeAsync(Guid rootTaskId, int expectedCount)
  {
    List<AgentTask> rows = [];
    await TestWait.UntilAsync(async () =>
    {
      rows = await RowsAsync(rootTaskId);
      return rows.Count == expectedCount && rows.All(row => row.Status is AgentTaskStatus.Completed or AgentTaskStatus.Failed);
    }, $"{expectedCount} terminal task rows under root {rootTaskId}", TimeSpan.FromSeconds(15));
    return rows;
  }

  public Task<int> CountAuditAsync(string eventType, Guid agentId, string? errorCode = null) =>
    Server.QueryDbAsync(async db =>
    {
      var events = await db.AuditEvents.AsNoTracking()
        .Where(audit => audit.EventType == eventType && audit.AgentId == agentId)
        .ToListAsync();
      return errorCode is null
        ? events.Count
        : events.Count(audit => audit.Details is { } details && details.TryGetProperty("errorCode", out var code) && code.GetString() == errorCode);
    });

  /// <summary>Invariants that hold for every task of every tree (see <see cref="AssertInvariantsAsync"/>).</summary>
  public async Task AssertInvariantsAsync(IReadOnlyList<AgentTask> rows)
  {
    var byId = rows.ToDictionary(row => row.Id);
    foreach (var row in rows)
    {
      Assert.True(row.Status is AgentTaskStatus.Completed or AgentTaskStatus.Failed, $"task {row.Id} is not terminal");
      Assert.NotNull(row.StartedAt);
      Assert.NotNull(row.CompletedAt);

      // Ancestry (A26 and the base case of spec section 4): derived by the server from the parent row.
      if (row.ParentTaskId is null)
      {
        Assert.Equal(row.Id, row.RootTaskId);
        Assert.Equal(0, row.Depth);
        Assert.Equal([row.CallerAgentId], row.AncestorChain);
      }
      else
      {
        var parent = byId[row.ParentTaskId.Value];
        Assert.Equal(parent.RootTaskId, row.RootTaskId);
        Assert.Equal(parent.Depth + 1, row.Depth);
        Assert.Equal(parent.TargetAgentId, row.CallerAgentId);
        Assert.Equal(parent.AncestorChain.Append(parent.TargetAgentId), row.AncestorChain);
        Assert.True(row.DeadlineAt <= parent.DeadlineAt, "a child never outlives its parent (A47)");
      }

      // Exactly one submitted->working and one working->terminal transition.
      var history = await Server.GetHistoryAsync(row.Id);
      Assert.Equal(2, history.Count);
      Assert.Equal((AgentTaskStatus.Submitted, AgentTaskStatus.Working), (history[0].FromStatus!.Value, history[0].ToStatus));
      Assert.Equal((AgentTaskStatus.Working, row.Status), (history[1].FromStatus!.Value, history[1].ToStatus));

      // One task.created (by the caller) and two task.status_changed events per task; accepted tasks have no rejection.
      var created = await Server.GetAuditAsync("task.created", taskId: row.Id);
      Assert.Equal(row.CallerAgentId, Assert.Single(created).AgentId);
      Assert.Equal(2, (await Server.GetAuditAsync("task.status_changed", taskId: row.Id)).Count);
    }

    foreach (var row in rows)
      await AssertRuntimeKeyAsync(row);
  }

  private async Task AssertRuntimeKeyAsync(AgentTask row)
  {
    var key = $"{Server.KeyPrefix}task:{row.Id:D}";
    var terminalTtl = TimeSpan.FromSeconds(Server.TaskOptionValues.RuntimeStateTerminalTtlSeconds);
    await TestWait.UntilAsync(async () =>
      await Server.RedisDb.KeyTimeToLiveAsync(key) is { } ttl && ttl > TimeSpan.Zero && ttl <= terminalTtl,
      $"the runtime state of task {row.Id} to carry the terminal TTL");
  }

  public async ValueTask DisposeAsync()
  {
    foreach (var node in Enumerable.Reverse(nodes))
      await node.DisposeAsync();
    await factoryAgents.DisposeAsync();
    foreach (var client in rawClients)
      await client.DisposeAsync();
    httpClient.Dispose();
    Server.Dispose();
  }
}
