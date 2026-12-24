using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AERS.AgentClient;
using Application.Interfaces.Policies;
using Application.Interfaces.Runtime;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AERS.UnitTests;

/// <summary>
/// Week 8 matrix IT-W8-01 to IT-W8-30 against the real host, PostgreSQL and Redis (T-01). Shared host defaults: max depth 3,
/// rate limit 5 per 5 s, task timeout 2 s. The accepted ADR behavior is asserted (W8-01 early rate limit, W8-02 orphan hint,
/// W8-03 revocation, W8-04 safe logging, cross-domain allowlist).
/// </summary>
[Collection("Discovery integration")]
public sealed class SecurityIntegrationTests(DiscoveryIntegrationFixture fixture)
{
  private readonly string domain = TestAgents.UniqueDomain();

  private AersTestFactory F => fixture.Factory;

  private static readonly object StrictSchema = new
  {
    type = "object",
    additionalProperties = false,
    required = new[] { "message" },
    properties = new { message = new { type = "string" } }
  };

  /// <summary>A chain of agents a0..a(n-1). a0 is the root caller; every other agent forwards to <c>nextOf(i)</c> (if any) as a child task.</summary>
  private sealed class Chain : IAsyncDisposable
  {
    public List<RegisteredAgent> Agents { get; } = [];
    public List<RecordingHubClient> Clients { get; } = [];
    public ConcurrentQueue<JsonElement> Rejections { get; } = new();

    public async ValueTask DisposeAsync()
    {
      foreach (var client in Clients)
        await client.DisposeAsync();
    }
  }

  private async Task<Chain> BuildChainAsync(AersTestFactory factory, int count, Func<int, int?> nextOf)
  {
    var chain = new Chain();
    for (var index = 0; index < count; index++)
    {
      chain.Agents.Add(await factory.RegisterAsync($"a{index}", domain, "step"));
      chain.Clients.Add(await factory.ConnectAsync(chain.Agents[index]));
    }

    for (var index = 1; index < count; index++)
    {
      var self = index;
      var client = chain.Clients[self];
      client.Handle("step", async invocation =>
      {
        if (nextOf(self) is not { } next)
          return RecordingHubClient.Completed();

        var ack = await client.CreateAsync(chain.Agents[next].AgentId, "step", null, invocation.TaskId);
        if (!ack.Accepted())
        {
          chain.Rejections.Enqueue(ack);
          return RecordingHubClient.Failed("UPSTREAM_REJECTED");
        }

        var result = await client.WaitForResultAsync(ack.TaskId(), TimeSpan.FromSeconds(5));
        return result.Status == "completed" ? RecordingHubClient.Completed() : RecordingHubClient.Failed("UPSTREAM_FAILED");
      });
    }

    return chain;
  }

  private static async Task<JsonElement> WaitForRejectionAsync(Chain chain)
  {
    await TestWait.UntilAsync(() => !chain.Rejections.IsEmpty, "a rejected task.create inside the chain");
    return chain.Rejections.First();
  }

  private Task<List<Domain.Entities.AgentTask>> TasksOfRootAsync(Guid rootTaskId) =>
    F.QueryDbAsync(db => db.AgentTasks.AsNoTracking().Where(task => task.RootTaskId == rootTaskId).OrderBy(task => task.Depth).ToListAsync());

  private async Task<(RegisteredAgent Caller, RecordingHubClient CallerClient, RegisteredAgent Target, RecordingHubClient TargetClient)> EchoPairAsync(AersTestFactory? factory = null)
  {
    factory ??= F;
    var caller = await factory.RegisterAsync("caller", domain);
    var target = await factory.RegisterAsync("target", domain, "echo");
    var targetClient = await factory.ConnectAsync(target);
    targetClient.Echo("echo");
    return (caller, await factory.ConnectAsync(caller), target, targetClient);
  }

  private static async Task ExhaustQuotaAsync(RecordingHubClient caller, Guid targetId)
  {
    for (var index = 0; index < 5; index++)
      Assert.True((await caller.CreateAsync(targetId, "echo")).Accepted());
  }

  private static Task<JsonElement> CreateWithShapeErrorAsync(RecordingHubClient client) =>
    client.SendEnvelopeAsync("task.create", new { targetAgentId = "not-a-uuid", capability = "echo", input = new { }, parentTaskId = (string?)null });

  // ---- IT-W8-01 .. 10: recursion and cycle protection ----------------------------------------------------------------

  [DockerFact]
  public async Task IT_W8_01_ThreeLevelChain()
  {
    await using var chain = await BuildChainAsync(F, 4, index => index < 3 ? index + 1 : null);

    var ack = await chain.Clients[0].CreateAsync(chain.Agents[1].AgentId, "step");
    var result = await chain.Clients[0].WaitForResultAsync(ack.TaskId());

    Assert.Equal("completed", result.Status);
    var tasks = await TasksOfRootAsync(ack.TaskId());
    Assert.Equal([0, 1, 2], tasks.Select(task => task.Depth));
    Assert.All(tasks, task => Assert.Equal(AgentTaskStatus.Completed, task.Status));
    Assert.All(tasks, task => Assert.Equal(ack.TaskId(), task.RootTaskId));
    Assert.Equal(new[] { chain.Agents[0].AgentId }, tasks[0].AncestorChain.ToArray());
    Assert.Equal(new[] { chain.Agents[0].AgentId, chain.Agents[1].AgentId }, tasks[1].AncestorChain.ToArray());
    Assert.Empty(chain.Rejections);
  }

  [DockerFact]
  public async Task IT_W8_02_CycleIsRejected()
  {
    await using var chain = await BuildChainAsync(F, 3, index => index == 1 ? 2 : 0);

    await chain.Clients[0].CreateAsync(chain.Agents[1].AgentId, "step");
    var rejection = await WaitForRejectionAsync(chain);

    Assert.False(rejection.Accepted());
    Assert.Equal("CYCLE_DETECTED", rejection.ErrorCode());
  }

  [DockerFact]
  public async Task IT_W8_03_CycleDetailsContainOnlyRootTask()
  {
    await using var chain = await BuildChainAsync(F, 3, index => index == 1 ? 2 : 0);

    var root = await chain.Clients[0].CreateAsync(chain.Agents[1].AgentId, "step");
    var rejection = await WaitForRejectionAsync(chain);

    var details = rejection.ErrorDetails();
    Assert.Equal(["rootTaskId"], details.EnumerateObject().Select(property => property.Name));
    Assert.Equal(root.TaskId().ToString(), details.GetProperty("rootTaskId").GetString());
    Assert.False(rejection.GetProperty("error").GetProperty("retryable").GetBoolean());
    Assert.DoesNotContain("ancestor", rejection.GetRawText(), StringComparison.OrdinalIgnoreCase);
  }

  [DockerFact]
  public async Task IT_W8_04_RootSelfCycleIsRejected()
  {
    var agent = await F.RegisterAsync("self", domain, "step");
    await using var client = await F.ConnectAsync(agent);

    var ack = await client.CreateAsync(agent.AgentId, "step");

    Assert.False(ack.Accepted());
    Assert.Equal("CYCLE_DETECTED", ack.ErrorCode());
  }

  [DockerFact]
  public async Task IT_W8_05_AncestorCycleIsRejected()
  {
    // Chain a0 -> a1 -> a2, then a2 calls a1 (an ancestor in the middle, not the root).
    await using var chain = await BuildChainAsync(F, 3, index => index == 1 ? 2 : 1);

    await chain.Clients[0].CreateAsync(chain.Agents[1].AgentId, "step");
    var rejection = await WaitForRejectionAsync(chain);

    Assert.Equal("CYCLE_DETECTED", rejection.ErrorCode());
  }

  [DockerFact]
  public async Task IT_W8_06_SiblingBranchIsAccepted()
  {
    var a = await F.RegisterAsync("a", domain);
    var b = await F.RegisterAsync("b", domain, "fanout");
    var c = await F.RegisterAsync("c", domain, "echo");
    var d = await F.RegisterAsync("d", domain, "echo");
    await using var cClient = await F.ConnectAsync(c);
    cClient.Echo("echo");
    await using var dClient = await F.ConnectAsync(d);
    dClient.Echo("echo");
    await using var bClient = await F.ConnectAsync(b);
    var acks = new ConcurrentQueue<JsonElement>();
    bClient.Handle("fanout", async invocation =>
    {
      var first = await bClient.CreateAsync(c.AgentId, "echo", null, invocation.TaskId);
      var second = await bClient.CreateAsync(d.AgentId, "echo", null, invocation.TaskId);
      acks.Enqueue(first);
      acks.Enqueue(second);
      return RecordingHubClient.Completed();
    });
    await using var aClient = await F.ConnectAsync(a);

    var root = await aClient.CreateAsync(b.AgentId, "fanout");
    await aClient.WaitForResultAsync(root.TaskId());

    Assert.Equal(2, acks.Count);
    Assert.All(acks, ack => Assert.True(ack.Accepted(), ack.ToString()));
    var tasks = await TasksOfRootAsync(root.TaskId());
    Assert.Equal(3, tasks.Count);
    Assert.All(tasks.Where(task => task.Depth == 1), task => Assert.Equal(root.TaskId(), task.ParentTaskId));
  }

  [DockerFact]
  public async Task IT_W8_07_DepthLimitIsEnforced()
  {
    // MaxRecursionDepth = 3: task depths 0..3 are allowed, depth 4 is rejected.
    await using var chain = await BuildChainAsync(F, 6, index => index < 5 ? index + 1 : null);

    var root = await chain.Clients[0].CreateAsync(chain.Agents[1].AgentId, "step");
    var rejection = await WaitForRejectionAsync(chain);

    Assert.Equal("DEPTH_EXCEEDED", rejection.ErrorCode());
    Assert.Equal(3, rejection.ErrorDetails().GetProperty("maxDepth").GetInt32());
    Assert.Equal(4, rejection.ErrorDetails().GetProperty("depth").GetInt32());
    Assert.False(rejection.GetProperty("error").GetProperty("retryable").GetBoolean());
    Assert.Equal([0, 1, 2, 3], (await TasksOfRootAsync(root.TaskId())).Select(task => task.Depth));
  }

  [DockerFact]
  public async Task IT_W8_08_DepthPrecedesCycle()
  {
    // The call at depth 4 also targets the root agent: both rules apply and the depth check wins (decisions A54, A55).
    await using var chain = await BuildChainAsync(F, 5, index => index < 4 ? index + 1 : 0);

    await chain.Clients[0].CreateAsync(chain.Agents[1].AgentId, "step");
    var rejection = await WaitForRejectionAsync(chain);

    Assert.Equal("DEPTH_EXCEEDED", rejection.ErrorCode());
  }

  [DockerFact]
  public async Task IT_W8_09_RejectionsAreAuditedWithoutTaskRows()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var sameDomain = await F.RegisterAsync("same", domain, "echo");
    var otherDomain = await F.RegisterAsync("other", TestAgents.UniqueDomain(), "echo");
    await using var client = await F.ConnectAsync(caller);

    var crossDomain = await client.CreateAsync(otherDomain.AgentId, "echo");
    var missingCapability = await client.CreateAsync(sameDomain.AgentId, "missing");

    Assert.Equal("DOMAIN_FORBIDDEN", crossDomain.ErrorCode());
    Assert.Equal("CAPABILITY_NOT_FOUND", missingCapability.ErrorCode());
    var audits = await F.GetAuditAsync("policy.rejected", caller.AgentId);
    Assert.Equal(
      ["CAPABILITY_NOT_FOUND", "DOMAIN_FORBIDDEN"],
      audits.Select(audit => audit.Details!.Value.GetProperty("errorCode").GetString()!).Order(StringComparer.Ordinal));
    Assert.Equal(0, await F.QueryDbAsync(db => db.AgentTasks.CountAsync(task => task.CallerAgentId == caller.AgentId)));
  }

  [DockerFact]
  public async Task IT_W8_10_PolicyRejectionConsumesConfiguredQuota()
  {
    var (caller, callerClient, target, targetClient) = await EchoPairAsync();
    await using var _ = callerClient;
    await using var __ = targetClient;
    await TestWait.UntilFreshWindowAsync(5, TimeSpan.FromSeconds(3));

    // Shape errors are rejected before the limiter and use no quota.
    for (var index = 0; index < 3; index++)
      Assert.Equal("VALIDATION_ERROR", (await CreateWithShapeErrorAsync(callerClient)).ErrorCode());

    // Rejections after the limiter (ADR-W8-01 a2) consume quota.
    for (var index = 0; index < 5; index++)
      Assert.Equal("CAPABILITY_NOT_FOUND", (await callerClient.CreateAsync(target.AgentId, "missing")).ErrorCode());

    Assert.Equal("RATE_LIMITED", (await callerClient.CreateAsync(target.AgentId, "echo")).ErrorCode());
    Assert.Equal(0, await F.QueryDbAsync(db => db.AgentTasks.CountAsync(task => task.CallerAgentId == caller.AgentId)));
  }

  // ---- IT-W8-11 .. 19: rate limiting ---------------------------------------------------------------------------------

  [DockerFact]
  public async Task IT_W8_11_FiveCreatesAreAcceptedThenLimited()
  {
    var (_, callerClient, target, targetClient) = await EchoPairAsync();
    await using var _1 = callerClient;
    await using var _2 = targetClient;
    await TestWait.UntilFreshWindowAsync(5, TimeSpan.FromSeconds(3));

    await ExhaustQuotaAsync(callerClient, target.AgentId);
    var sixth = await callerClient.CreateAsync(target.AgentId, "echo");

    Assert.False(sixth.Accepted());
    Assert.Equal("RATE_LIMITED", sixth.ErrorCode());
  }

  [DockerFact]
  public async Task IT_W8_12_RateLimitDetailsAreStructured()
  {
    var (_, callerClient, target, targetClient) = await EchoPairAsync();
    await using var _1 = callerClient;
    await using var _2 = targetClient;
    await TestWait.UntilFreshWindowAsync(5, TimeSpan.FromSeconds(3));
    await ExhaustQuotaAsync(callerClient, target.AgentId);

    var limited = await callerClient.CreateAsync(target.AgentId, "echo");

    var details = limited.ErrorDetails();
    Assert.Equal(["limit", "remaining", "resetAt"], details.EnumerateObject().Select(property => property.Name));
    Assert.Equal(5, details.GetProperty("limit").GetInt32());
    Assert.Equal(0, details.GetProperty("remaining").GetInt32());
    Assert.True(DateTimeOffset.TryParse(details.GetProperty("resetAt").GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var resetAt));
    Assert.InRange(resetAt, DateTimeOffset.UtcNow.AddSeconds(-1), DateTimeOffset.UtcNow.AddSeconds(6));
    Assert.True(limited.GetProperty("error").GetProperty("retryable").GetBoolean());
  }

  [DockerFact]
  public async Task IT_W8_13_RateWindowReopens()
  {
    var (_, callerClient, target, targetClient) = await EchoPairAsync();
    await using var _1 = callerClient;
    await using var _2 = targetClient;
    await TestWait.UntilFreshWindowAsync(5, TimeSpan.FromSeconds(3));
    await ExhaustQuotaAsync(callerClient, target.AgentId);
    Assert.Equal("RATE_LIMITED", (await callerClient.CreateAsync(target.AgentId, "echo")).ErrorCode());

    // The fixed window is 5 s: after it the same caller is accepted again.
    await TestWait.UntilAsync(async () =>
    {
      await Task.Delay(250);
      return (await callerClient.CreateAsync(target.AgentId, "echo")).Accepted();
    }, "the rate limit window to reopen", TimeSpan.FromSeconds(9));
  }

  [DockerFact]
  public async Task IT_W8_14_CountersArePerAgent()
  {
    var (_, firstClient, target, targetClient) = await EchoPairAsync();
    await using var _1 = firstClient;
    await using var _2 = targetClient;
    var second = await F.RegisterAsync("second", domain);
    await using var secondClient = await F.ConnectAsync(second);
    await TestWait.UntilFreshWindowAsync(5, TimeSpan.FromSeconds(3));
    await ExhaustQuotaAsync(firstClient, target.AgentId);

    Assert.Equal("RATE_LIMITED", (await firstClient.CreateAsync(target.AgentId, "echo")).ErrorCode());
    Assert.True((await secondClient.CreateAsync(target.AgentId, "echo")).Accepted());
  }

  [DockerFact]
  public async Task IT_W8_15_NonCreateMessagesDoNotConsumeQuota()
  {
    var (_, callerClient, target, targetClient) = await EchoPairAsync();
    await using var _1 = callerClient;
    await using var _2 = targetClient;
    await TestWait.UntilFreshWindowAsync(5, TimeSpan.FromSeconds(3));

    for (var index = 0; index < 8; index++)
      Assert.Equal("TASK_NOT_FOUND", (await callerClient.AckAsync(Guid.NewGuid())).ErrorCode());
    for (var index = 0; index < 4; index++)
      Assert.Equal("TASK_NOT_FOUND", (await callerClient.SendEnvelopeAsync("task.status_event", new { taskId = Guid.NewGuid(), status = "working", result = (object?)null })).ErrorCode());

    await ExhaustQuotaAsync(callerClient, target.AgentId);
    Assert.Equal("RATE_LIMITED", (await callerClient.CreateAsync(target.AgentId, "echo")).ErrorCode());
  }

  [DockerFact]
  public async Task IT_W8_16_ConcurrentCreatesAreAtomic()
  {
    await TestWait.UntilFreshWindowAsync(5, TimeSpan.FromSeconds(3));
    var callerId = Guid.NewGuid();

    using var scope = F.Services.CreateScope();
    var limiter = scope.ServiceProvider.GetRequiredService<IRateLimiter>();
    var decisions = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => limiter.TryAcquireAsync(callerId)));

    Assert.Equal(5, decisions.Count(decision => decision.Allowed));
    Assert.Equal(15, decisions.Count(decision => !decision.Allowed));
  }

  [DockerFact]
  public async Task IT_W8_17_RateLimitKeyHasTtl()
  {
    var (caller, callerClient, target, targetClient) = await EchoPairAsync();
    await using var _1 = callerClient;
    await using var _2 = targetClient;
    await TestWait.UntilFreshWindowAsync(5, TimeSpan.FromSeconds(3));

    await callerClient.CreateAsync(target.AgentId, "echo");

    var key = Assert.Single(await RateLimiterIntegrationTests.RateLimitKeysAsync(F, caller.AgentId));
    var ttl = await F.RedisDb.KeyTimeToLiveAsync(key);
    Assert.True(ttl.HasValue && ttl.Value > TimeSpan.Zero && ttl.Value <= TimeSpan.FromSeconds(6), $"unexpected TTL {ttl}");
  }

  [DockerFact]
  public async Task IT_W8_18_ValidationOrderMatchesAdr()
  {
    var strictTarget = await F.RegisterWithAsync("strict", domain, TestAgents.Capability("strict", StrictSchema));
    var otherDomain = await F.RegisterAsync("other", TestAgents.UniqueDomain(), "echo");
    await TestWait.UntilFreshWindowAsync(5, TimeSpan.FromSeconds(4));

    // The caller is also a strict target so a self call reaches the input check (input is validated before the cycle check).
    var caller = strictTarget;
    await using var client = await F.ConnectAsync(caller);

    // 1. scope before capability: a cross-domain target without the capability is DOMAIN_FORBIDDEN
    Assert.Equal("DOMAIN_FORBIDDEN", (await client.CreateAsync(otherDomain.AgentId, "missing")).ErrorCode());
    // 2. unknown target before everything after the limiter
    Assert.Equal("AGENT_NOT_FOUND", (await client.CreateAsync(Guid.NewGuid(), "strict")).ErrorCode());
    // 3. input before cycle: a self call with invalid input is a VALIDATION_ERROR, not CYCLE_DETECTED
    Assert.Equal("VALIDATION_ERROR", (await client.CreateAsync(caller.AgentId, "strict", new { })).ErrorCode());
    // 4. a valid self call reaches the cycle check
    Assert.Equal("CYCLE_DETECTED", (await client.CreateAsync(caller.AgentId, "strict", new { message = "x" })).ErrorCode());
    // 5. the fifth quota unit is the last; the sixth call is limited before the target lookup, but shape errors still come first
    Assert.True((await client.CreateAsync(Guid.NewGuid(), "strict")).ErrorCode() == "AGENT_NOT_FOUND");
    Assert.Equal("VALIDATION_ERROR", (await CreateWithShapeErrorAsync(client)).ErrorCode());
    Assert.Equal("RATE_LIMITED", (await client.CreateAsync(Guid.NewGuid(), "strict")).ErrorCode());
  }

  [DockerFact]
  public async Task IT_W8_19_RedisOutageUsesConfiguredFailure()
  {
    using var variant = fixture.CreateVariant(configureServices: services =>
    {
      services.RemoveAll<IRateLimiter>();
      services.AddScoped<IRateLimiter, ThrowingRateLimiter>();
    });
    var (caller, callerClient, target, targetClient) = await EchoPairAsync(variant);
    await using var _1 = callerClient;
    await using var _2 = targetClient;

    var ack = await callerClient.CreateAsync(target.AgentId, "echo");

    Assert.False(ack.Accepted());
    Assert.Equal("INTERNAL_ERROR", ack.ErrorCode());
    Assert.True(ack.GetProperty("error").GetProperty("retryable").GetBoolean());
    var audit = Assert.Single(await variant.GetAuditAsync("policy.rejected", caller.AgentId));
    Assert.Equal("INTERNAL_ERROR", audit.Details!.Value.GetProperty("errorCode").GetString());
    Assert.Equal(0, await variant.QueryDbAsync(db => db.AgentTasks.CountAsync(task => task.CallerAgentId == caller.AgentId)));
  }

  // ---- IT-W8-20 .. 27: identity and credential lifecycle -------------------------------------------------------------

  [DockerFact]
  public async Task IT_W8_20_HubAuthenticationRejectsInvalidKeys()
  {
    var agent = await F.RegisterAsync("agent", domain);
    var invalidKeys = new[] { "wrong-key", "aers_" + new string('A', 43), AersTestFactory.RegistrationKey };

    foreach (var key in invalidKeys)
    {
      await Assert.ThrowsAnyAsync<Exception>(() => F.ConnectAsync(agent, key));
      using var response = await F.GetAsync("agents", key);
      using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
      Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
      Assert.Equal("AUTHENTICATION_FAILED", body.RootElement.GetProperty("code").GetString());
    }

    using var missing = await F.GetAsync("agents", null);
    Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
  }

  [DockerFact]
  public async Task IT_W8_21_UnknownCallerPropertyIsRejected()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "echo");
    await using var client = await F.ConnectAsync(caller);

    // The caller is derived from the credential; a callerAgentId in the payload is an unknown property.
    var ack = await client.SendEnvelopeAsync("task.create", new
    {
      callerAgentId = Guid.NewGuid(),
      targetAgentId = target.AgentId,
      capability = "echo",
      input = new { },
      parentTaskId = (Guid?)null
    });

    Assert.False(ack.Accepted());
    Assert.Equal("VALIDATION_ERROR", ack.ErrorCode());
    Assert.Contains(ack.ErrorDetails().GetProperty("errors").EnumerateArray(),
      error => error.GetProperty("path").GetString() == "/payload/callerAgentId");
    Assert.Equal(0, await F.QueryDbAsync(db => db.AgentTasks.CountAsync(task => task.CallerAgentId == caller.AgentId)));
  }

  [DockerFact]
  public async Task IT_W8_22_NonTargetResultIsForbidden()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", domain, "work");
    var third = await F.RegisterAsync("third", domain);
    await using var targetClient = await F.ConnectAsync(target);
    targetClient.Silent("work");
    await using var callerClient = await F.ConnectAsync(caller);
    await using var thirdClient = await F.ConnectAsync(third);
    var ack = await callerClient.CreateAsync(target.AgentId, "work");

    var forged = await thirdClient.SendResultAsync(ack.TaskId(), "completed", new { message = "forged" }, null);

    Assert.False(forged.Accepted());
    Assert.Equal("TASK_ACCESS_FORBIDDEN", forged.ErrorCode());
    var task = (await F.GetTaskAsync(ack.TaskId()))!;
    Assert.Equal(AgentTaskStatus.Working, task.Status);
    Assert.Null(task.Output);
  }

  [DockerFact]
  public async Task IT_W8_23_DeregistrationClosesOpenConnection()
  {
    var agent = await F.RegisterAsync("agent", domain);
    await using var client = await F.ConnectAsync(agent);
    Assert.True(client.IsConnected);

    using var response = await F.DeregisterAsync(agent);

    Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    await client.Closed.WaitAsync(TimeSpan.FromSeconds(8));
    Assert.False(client.IsConnected);
  }

  [DockerFact]
  public async Task IT_W8_24_DeregisteredKeyCannotReconnectOrRead()
  {
    var agent = await F.RegisterAsync("agent", domain);
    (await F.DeregisterAsync(agent)).Dispose();

    await Assert.ThrowsAnyAsync<Exception>(() => F.ConnectAsync(agent));
    using var card = await F.GetAsync($"agents/{agent.AgentId:D}", agent.ApiKey);
    using var task = await F.GetAsync($"tasks/{Guid.NewGuid():D}", agent.ApiKey);
    Assert.Equal(HttpStatusCode.Unauthorized, card.StatusCode);
    Assert.Equal(HttpStatusCode.Unauthorized, task.StatusCode);
  }

  [DockerFact]
  public async Task IT_W8_25_DisabledTerminatorRejectsSurvivingMessages()
  {
    // Without the revocation broadcast a WebSocket connection survives; the per-message active-agent check is the second line of defense.
    using var variant = fixture.CreateVariant(configureServices: services =>
    {
      services.RemoveAll<IConnectionTerminator>();
      services.AddSingleton<IConnectionTerminator, NoOpConnectionTerminator>();
    });
    var agent = await variant.RegisterAsync("agent", domain, "echo");
    await using var connection = new Microsoft.AspNetCore.SignalR.Client.HubConnectionBuilder()
      .WithUrl(variant.HubUri, options =>
      {
        options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets;
        options.SkipNegotiation = true;
        options.WebSocketFactory = async (context, ct) =>
        {
          var ws = variant.Server.CreateWebSocketClient();
          ws.ConfigureRequest = req => req.Headers["X-Api-Key"] = agent.ApiKey;
          return await ws.ConnectAsync(context.Uri, ct);
        };
      })
      .Build();
    await connection.StartAsync();

    (await variant.DeregisterAsync(agent)).Dispose();
    await TestWait.StaysFalseAsync(() => connection.State != Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Connected, TimeSpan.FromMilliseconds(700), "the connection closing although the terminator is disabled");

    var createAck = await connection.InvokeAsync<JsonElement>("Send", JsonSerializer.SerializeToElement(new
    {
      messageType = "task.create",
      correlationId = (string?)null,
      payload = new { targetAgentId = agent.AgentId, capability = "echo", input = new { }, parentTaskId = (Guid?)null }
    }));
    var ackAck = await connection.InvokeAsync<JsonElement>("Send", JsonSerializer.SerializeToElement(new
    {
      messageType = "task.ack",
      correlationId = (string?)null,
      payload = new { taskId = Guid.NewGuid() }
    }));
    var resultAck = await connection.InvokeAsync<JsonElement>("Send", JsonSerializer.SerializeToElement(new
    {
      messageType = "task.result",
      correlationId = (string?)null,
      payload = new { taskId = Guid.NewGuid(), status = "completed", output = new { }, error = (object?)null }
    }));
    Assert.Equal("AUTHENTICATION_FAILED", createAck.ErrorCode());
    Assert.Equal("AUTHENTICATION_FAILED", ackAck.ErrorCode());
    Assert.Equal("AUTHENTICATION_FAILED", resultAck.ErrorCode());
  }

  [DockerFact]
  public async Task IT_W8_26_RevokedKeyFailsRestEndpoints()
  {
    var agent = await F.RegisterAsync("agent", domain);
    (await F.DeregisterAsync(agent)).Dispose();

    var requests = new (HttpMethod Method, string Path)[]
    {
      (HttpMethod.Get, "agents"),
      (HttpMethod.Get, $"agents/{agent.AgentId:D}"),
      (HttpMethod.Get, $"agents/{agent.AgentId:D}/capabilities"),
      (HttpMethod.Post, $"agents/{agent.AgentId:D}/heartbeat"),
      (HttpMethod.Delete, $"agents/{agent.AgentId:D}"),
      (HttpMethod.Get, $"tasks/{Guid.NewGuid():D}")
    };

    foreach (var (method, path) in requests)
    {
      using var response = await F.SendAsync(method, path, agent.ApiKey);
      Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{method} {path} returned {(int)response.StatusCode}");
    }
  }

  [DockerFact]
  public async Task IT_W8_27_AuthenticationFailuresAreSafelyLogged()
  {
    var logs = new CapturingLoggerProvider();
    using var variant = fixture.CreateVariant(
      new Dictionary<string, string?> { ["Aers:Security:AuthThrottle:Enabled"] = "false" },
      configureLogging: logging => logging.AddProvider(logs));
    var secret = "aers_" + "SECRETKEYVALUESECRETKEYVALUESECRETKEYVAL";
    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
    var auditBefore = await AuditCountAsync(variant);

    for (var index = 0; index < 1000; index++)
      (await variant.GetAsync("agents", secret)).Dispose();
    (await variant.GetAsync("agents", null)).Dispose();

    // ADR-W8-04: one warning per (remote address, reason) within 10 seconds: one for the unknown key, one for the missing key.
    var failures = logs.Entries.Where(entry => entry.Message.StartsWith("Authentication failed:", StringComparison.Ordinal)).ToList();
    Assert.Equal(2, failures.Count);
    Assert.All(failures, entry => Assert.Equal(1100, entry.EventId.Id));
    Assert.All(failures, entry => Assert.Equal(LogLevel.Warning, entry.Level));
    Assert.DoesNotContain(logs.Entries, entry => entry.Level == LogLevel.Error);
    Assert.Contains(failures, entry => entry.Message.Contains("unknown_or_revoked", StringComparison.Ordinal));
    Assert.Contains(failures, entry => entry.Message.Contains("missing", StringComparison.Ordinal));
    Assert.DoesNotContain(logs.Entries, entry =>
      entry.Message.Contains(secret, StringComparison.OrdinalIgnoreCase)
      || entry.Message.Contains(hash, StringComparison.OrdinalIgnoreCase)
      || entry.Message.Contains("SECRETKEYVALUE", StringComparison.OrdinalIgnoreCase));
    Assert.Equal(auditBefore, await AuditCountAsync(variant));
  }

  [DockerFact]
  public async Task IT_W13_03_Policy_rejection_is_logged_at_information()
  {
    var logs = new CapturingLoggerProvider();
    using var variant = fixture.CreateVariant(configureLogging: logging => logging.AddProvider(logs));
    var caller = await variant.RegisterAsync("caller", TestAgents.UniqueDomain());
    var target = await variant.RegisterAsync("target", TestAgents.UniqueDomain(), "echo");
    await using var client = await variant.ConnectAsync(caller);

    var ack = await client.CreateAsync(target.AgentId, "echo");

    Assert.False(ack.Accepted());
    var rejection = Assert.Single(logs.Entries, entry => entry.EventId.Id == 1200);
    Assert.Equal("policy.rejected", rejection.EventId.Name);
    Assert.Equal(LogLevel.Information, rejection.Level);
  }

  [DockerFact]
  public async Task IT_W13_04_Task_logs_keep_correlation_and_exclude_payloads_and_credentials()
  {
    const string inputSentinel = "input-secret-sentinel";
    const string outputSentinel = "output-secret-sentinel";
    const string nameSentinel = "agent-name-secret-sentinel";
    const string correlationId = "trace-sentinel-42";
    var logs = new CapturingLoggerProvider();
    using var variant = fixture.CreateVariant(configureLogging: logging => logging.AddProvider(logs));
    var caller = await variant.RegisterAsync(nameSentinel, domain);
    var target = await variant.RegisterAsync("echo-target", domain, "echo");
    var offlineTarget = await variant.RegisterAsync("offline-target", domain, "echo");
    await using var callerClient = await variant.ConnectAsync(caller);
    await using var targetClient = await variant.ConnectAsync(target);
    targetClient.Echo("echo", new { message = outputSentinel });

    var completed = await callerClient.CreateAsync(
      target.AgentId,
      "echo",
      new { message = inputSentinel },
      correlationId: correlationId);
    Assert.True(completed.Accepted());
    await callerClient.WaitForResultAsync(completed.TaskId(), TimeSpan.FromSeconds(5));

    var failed = await callerClient.CreateAsync(
      offlineTarget.AgentId,
      "echo",
      new { message = inputSentinel },
      correlationId: "trace-failure-42");
    Assert.True(failed.Accepted());
    Assert.Equal("failed", failed.GetProperty("status").GetString());
    await callerClient.WaitForResultAsync(failed.TaskId(), TimeSpan.FromSeconds(5));

    var created = Assert.Single(logs.Entries, entry =>
      entry.EventId.Id == 1300
      && entry.Properties.TryGetValue("CorrelationId", out var value)
      && Equals(value, correlationId));
    Assert.Contains("TaskId", created.Properties.Keys);
    Assert.Contains("RootTaskId", created.Properties.Keys);

    var logOutput = string.Join(
      Environment.NewLine,
      logs.Entries.Select(entry => $"{entry.Category} {entry.EventId.Id} {entry.Message} {string.Join(' ', entry.Properties.Values)}"));
    Assert.DoesNotContain(inputSentinel, logOutput, StringComparison.Ordinal);
    Assert.DoesNotContain(outputSentinel, logOutput, StringComparison.Ordinal);
    Assert.DoesNotContain(nameSentinel, logOutput, StringComparison.Ordinal);
    Assert.DoesNotContain(caller.ApiKey, logOutput, StringComparison.Ordinal);
    Assert.DoesNotContain("aers_", logOutput, StringComparison.OrdinalIgnoreCase);
    Assert.DoesNotContain("X-Api-Key", logOutput, StringComparison.OrdinalIgnoreCase);
  }

  private static Task<int> AuditCountAsync(AersTestFactory factory) =>
    factory.QueryDbAsync(db => db.AuditEvents.CountAsync(audit =>
      audit.EventType == "policy.rejected" || audit.EventType == "agent.registered" || audit.EventType == "agent.deregistered"));

  // ---- IT-W8-28 .. 30: cross-domain policy and orphan hint --------------------------------------------------------------

  [DockerFact]
  public async Task IT_W8_28_CrossDomainDefaultDenies()
  {
    var caller = await F.RegisterAsync("caller", domain);
    var target = await F.RegisterAsync("target", TestAgents.UniqueDomain(), "echo");
    await using var client = await F.ConnectAsync(caller);

    var ack = await client.CreateAsync(target.AgentId, "echo");

    Assert.False(ack.Accepted());
    Assert.Equal("DOMAIN_FORBIDDEN", ack.ErrorCode());
    var audit = Assert.Single(await F.GetAuditAsync("policy.rejected", caller.AgentId));
    Assert.Equal("DOMAIN_FORBIDDEN", audit.Details!.Value.GetProperty("errorCode").GetString());
    Assert.Equal(0, await F.QueryDbAsync(db => db.AgentTasks.CountAsync(task => task.CallerAgentId == caller.AgentId)));
  }

  [DockerFact]
  public async Task IT_W8_29_CrossDomainAllowlistIsDirectional()
  {
    var source = TestAgents.UniqueDomain();
    var destination = TestAgents.UniqueDomain();
    using var variant = fixture.CreateVariant(new Dictionary<string, string?>
    {
      ["Aers:Policy:DomainPolicy:CrossDomainRules:0:CallerDomain"] = source,
      ["Aers:Policy:DomainPolicy:CrossDomainRules:0:TargetDomain"] = destination
    });
    var sourceAgent = await variant.RegisterAsync("source", source, "echo");
    var destinationAgent = await variant.RegisterAsync("destination", destination, "echo");
    await using var sourceClient = await variant.ConnectAsync(sourceAgent);
    sourceClient.Echo("echo");
    await using var destinationClient = await variant.ConnectAsync(destinationAgent);
    destinationClient.Echo("echo");

    var allowed = await sourceClient.CreateAsync(destinationAgent.AgentId, "echo");
    var reverse = await destinationClient.CreateAsync(sourceAgent.AgentId, "echo");

    Assert.True(allowed.Accepted(), allowed.ToString());
    Assert.False(reverse.Accepted());
    Assert.Equal("DOMAIN_FORBIDDEN", reverse.ErrorCode());
  }

  [DockerFact]
  public async Task IT_W8_30_OrphanSuspectAuditFlagIsCorrect()
  {
    var a = await F.RegisterAsync("a", domain);
    var b = await F.RegisterAsync("b", domain, "work");
    var c = await F.RegisterAsync("c", domain, "echo");
    var idle = await F.RegisterAsync("idle", domain);
    await using var cClient = await F.ConnectAsync(c);
    cClient.Echo("echo");
    await using var bClient = await F.ConnectAsync(b);
    bClient.Silent("work");
    await using var aClient = await F.ConnectAsync(a);
    await using var idleClient = await F.ConnectAsync(idle);
    var parent = await aClient.CreateAsync(b.AgentId, "work"); // b now holds a working task
    await bClient.WaitForInvocationAsync();

    var rootFromBusy = await bClient.CreateAsync(c.AgentId, "echo");                       // root task while working: suspicious
    var childFromBusy = await bClient.CreateAsync(c.AgentId, "echo", null, parent.TaskId()); // child task: not suspicious
    var rootFromIdle = await idleClient.CreateAsync(c.AgentId, "echo");                     // root task, nothing working: not suspicious

    Assert.True(await OrphanSuspectAsync(b.AgentId, rootFromBusy.TaskId()));
    Assert.False(await OrphanSuspectAsync(b.AgentId, childFromBusy.TaskId()));
    Assert.False(await OrphanSuspectAsync(idle.AgentId, rootFromIdle.TaskId()));
  }

  private async Task<bool> OrphanSuspectAsync(Guid agentId, Guid taskId)
  {
    var audit = Assert.Single(await F.GetAuditAsync("task.created", agentId, taskId));
    return audit.Details!.Value.TryGetProperty("orphanSuspect", out var flag) && flag.GetBoolean();
  }

  /// <summary>Captures every log entry of a host (message and exception text) to prove what is, and is not, written to the logs.</summary>
  private sealed class CapturingLoggerProvider : ILoggerProvider, ISupportExternalScope
  {
    private readonly ConcurrentQueue<(string Category, LogLevel Level, EventId EventId, string Message, IReadOnlyDictionary<string, object?> Properties)> entries = new();
    private IExternalScopeProvider scopeProvider = new LoggerExternalScopeProvider();

    public IReadOnlyList<(string Category, LogLevel Level, EventId EventId, string Message, IReadOnlyDictionary<string, object?> Properties)> Entries => entries.ToArray();

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, entries, () => scopeProvider);

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => this.scopeProvider = scopeProvider;

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(
      string category,
      ConcurrentQueue<(string, LogLevel, EventId, string, IReadOnlyDictionary<string, object?>)> sink,
      Func<IExternalScopeProvider> getScopeProvider) : ILogger
    {
      public IDisposable? BeginScope<TState>(TState state) where TState : notnull => getScopeProvider().Push(state);

      public bool IsEnabled(LogLevel logLevel) => true;

      public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
      {
        var properties = new Dictionary<string, object?>(StringComparer.Ordinal);
        getScopeProvider().ForEachScope(
          static (scope, destination) => AddProperties(scope, destination),
          properties);
        AddProperties(state, properties);
        sink.Enqueue((category, logLevel, eventId, formatter(state, exception) + (exception is null ? string.Empty : " " + exception), properties));
      }

      private static void AddProperties(object? state, IDictionary<string, object?> destination)
      {
        if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
          foreach (var (key, value) in pairs)
            destination[key] = value;
      }
    }
  }
}
