using System.Globalization;
using AERS.AgentClient;

namespace AERS.DummyAgent.Core.Scenarios;

/// <summary>Protection scenarios: rate limit, domain scope and credential revocation.</summary>
internal static class PolicyScenarios
{
  private const int MaxBurst = 1000;

  public static IEnumerable<IScenario> All()
  {
    yield return new DelegateScenario("rate-limit", "The limit is discovered from the first RATE_LIMITED and then verified in a fresh window.",
      ["RateLimit.WindowSeconds <= 30 (demo profile: 5 s window, 20 tasks)"], RateLimit);
    yield return new DelegateScenario("cross-domain", "A call or a read across domains without a rule is rejected with DOMAIN_FORBIDDEN.", [], CrossDomain);
    yield return new DelegateScenario("revoked-key", "After deregistration the key is rejected, the connection is closed and the host stops.", [], RevokedKey);
  }

  private static async Task<string> RateLimit(ScenarioRun run, CancellationToken ct)
  {
    var b = await run.StartAgentAsync("B", ScenarioHandlers.Only("echo", ScenarioHandlers.Echo()));
    var a = await run.StartAgentAsync("A", ScenarioHandlers.Only("probe", ScenarioHandlers.Echo()));

    var (_, first) = await BurstAsync(run, a, b);
    run.Step($"first burst hit {first.Code}; details: limit, remaining, resetAt");
    var limit = run.Detail(first.Details, "limit", "the rejection").GetInt32();
    var remaining = run.Detail(first.Details, "remaining", "the rejection").GetInt32();
    var resetAt = ParseReset(run, first);
    run.Expect(limit > 0, $"details.limit is positive (was {limit})");
    run.Expect(remaining == 0, $"details.remaining is 0 (was {remaining})");
    run.Expect(first.Details is not null && first.Details.Value.TryGetProperty("resetAt", out _), "details.resetAt is present");

    await SleepUntilAsync(run, resetAt);
    run.Step($"waited for the next window (limit discovered: {limit})");
    var (accepted, second) = await BurstAsync(run, a, b);
    run.Step($"second burst in a fresh window: {accepted} accepted, then {second.Code}");
    run.Expect(accepted == limit, $"a fresh window accepts exactly the limit ({accepted} accepted, limit {limit})");
    var secondLimit = run.Detail(second.Details, "limit", "the second rejection").GetInt32();
    run.Expect(secondLimit == limit, "details.limit is stable");

    await SleepUntilAsync(run, ParseReset(run, second));
    var again = await run.SubmitAsync(a, b.Id, "echo");
    run.Step($"after resetAt a call is accepted again (task {ScenarioRun.Short(again.TaskId)})");
    return $"rate limit {limit} per window: exactly {limit} accepted, then RATE_LIMITED (remaining 0, resetAt set); calls work again after resetAt.";
  }

  private static async Task<(int Accepted, AersApiException Rejection)> BurstAsync(ScenarioRun run, ScenarioAgent caller, ScenarioAgent target)
  {
    var accepted = 0;
    for (var attempt = 0; attempt < MaxBurst; attempt++)
    {
      try
      {
        await run.SubmitAsync(caller, target.Id, "echo");
        accepted++;
      }
      catch (AersApiException ex)
      {
        run.Expect(ex.Code == "RATE_LIMITED", $"the only rejection in a burst is RATE_LIMITED (was {ex.Code})");
        return (accepted, ex);
      }
    }

    throw new ScenarioFailedException($"Expectation failed: no RATE_LIMITED after {MaxBurst} tasks; the rate limit is too high for this scenario (demo profile: 20 per 5 s).");
  }

  private static DateTimeOffset ParseReset(ScenarioRun run, AersApiException rejection)
  {
    var text = run.Detail(rejection.Details, "resetAt", "the rejection").GetString();
    run.Expect(DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var resetAt), $"details.resetAt is a timestamp (was {text})");
    return resetAt;
  }

  private static async Task SleepUntilAsync(ScenarioRun run, DateTimeOffset resetAt)
  {
    var delay = resetAt - run.Context.Clock.GetUtcNow() + TimeSpan.FromMilliseconds(300);
    if (delay > TimeSpan.Zero)
      await Task.Delay(delay, run.Cancellation);
  }

  private static async Task<string> CrossDomain(ScenarioRun run, CancellationToken ct)
  {
    var otherDomain = run.Domain + "-other";
    var a = await run.StartAgentAsync("A", ScenarioHandlers.Only("echo", ScenarioHandlers.Echo()));
    var b = await run.StartAgentAsync("B", ScenarioHandlers.Only("echo", ScenarioHandlers.Echo()), otherDomain);

    var rejection = await run.ExpectRejectionAsync(a, b.Id, "echo", "DOMAIN_FORBIDDEN");
    run.Step($"A -> B across domains rejected: {rejection.Code}");
    run.Expect(b.Received.Count == 0, "B never received an invocation");

    var read = await Assert403Async(run, () => a.Client.GetAgentAsync(b.Id, ct), "GET /agents/{id} of another domain");
    run.Step($"GET /agents/{ScenarioRun.Short(b.Id)} from A: {read.StatusCode} {read.Code}");
    var list = await Assert403Async(run, () => a.Client.ListAgentsAsync(new AgentQuery(otherDomain, null, false, null), ct), "GET /agents?domain=<other>");
    run.Step($"GET /agents?domain={otherDomain} from A: {list.StatusCode} {list.Code}");

    try
    {
      await a.Client.GetAgentAsync(Guid.NewGuid(), ct);
      throw new ScenarioFailedException("Expectation failed: reading an unknown agent should fail with 404 AGENT_NOT_FOUND.");
    }
    catch (AersApiException ex)
    {
      run.Expect(ex.StatusCode == 404 && ex.Code == "AGENT_NOT_FOUND", $"unknown agent gives 404 AGENT_NOT_FOUND before any 403 (was {ex.StatusCode} {ex.Code})");
    }

    var own = await a.Client.ListAgentsAsync(new AgentQuery(null, null, false, null), ct);
    run.Expect(own.Agents.Any(agent => agent.AgentId == a.Id), "the default discovery scope contains the caller's own domain");
    run.Expect(own.Agents.All(agent => agent.Domain == run.Domain), "the default discovery scope shows no other domain");
    return "cross-domain call, read and discovery are rejected with DOMAIN_FORBIDDEN (403); an unknown agent is 404 first.";
  }

  private static async Task<AersApiException> Assert403Async<T>(ScenarioRun run, Func<Task<T>> request, string what)
  {
    try
    {
      await request();
    }
    catch (AersApiException ex)
    {
      run.Expect(ex.StatusCode == 403 && ex.Code == "DOMAIN_FORBIDDEN", $"{what} gives 403 DOMAIN_FORBIDDEN (was {ex.StatusCode} {ex.Code})");
      return ex;
    }

    throw new ScenarioFailedException($"Expectation failed: {what} should have been rejected with 403 DOMAIN_FORBIDDEN.");
  }

  private static async Task<string> RevokedKey(ScenarioRun run, CancellationToken ct)
  {
    var b = await run.StartAgentAsync("B", ScenarioHandlers.Only("echo", ScenarioHandlers.Echo()), heartbeat: TimeSpan.FromSeconds(1));
    var oldKey = await b.ApiKeyAsync();
    run.Expect(b.Connection.IsConnected, "B is connected");

    await b.Client.DeregisterAsync(b.Id, ct);
    run.Step("B deregistered itself: its credential is revoked");

    await WaitAsync(run, () => !b.Connection.IsConnected, TimeSpan.FromSeconds(10), "the server closing B's connection");
    run.Step("the server closed B's connection");

    var rejected = await Assert401Async(() => b.Client.ListAgentsAsync(new AgentQuery(b.Domain, null, false, null), ct));
    run.Expect(rejected is { StatusCode: 401, Code: "AUTHENTICATION_FAILED" }, $"the old key gives 401 AUTHENTICATION_FAILED (was {rejected?.StatusCode} {rejected?.Code})");
    run.Step("GET /agents with the old key: 401 AUTHENTICATION_FAILED");

    var options = new AersAgentConnectionOptions { HubUrl = new Uri(run.Context.BaseUrl, "hubs/agent"), ApiKey = oldKey, WebSocketsOnly = false };
    await using var retry = new AersAgentConnection(run.Context.Http, options, run.Context.TransportFactory?.Invoke(options));
    var reconnected = false;
    try
    {
      await retry.StartAsync(ct);
      reconnected = retry.IsConnected;
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // Expected: the hub refuses a revoked key.
    }

    run.Expect(!reconnected, "a new hub connection with the revoked key is refused");
    run.Step("a new hub connection with the old key was refused");

    await Task.WhenAny(b.Host.Running, Task.Delay(TimeSpan.FromSeconds(8), ct));
    run.Expect(b.Host.Running.IsCompleted, "the host of B stopped after its heartbeat was rejected");
    run.Expect(b.Host.StopReason == "credential revoked", $"stop reason 'credential revoked' (was '{b.Host.StopReason}')");
    return "revoked key: 401 on REST, hub connection closed and refused, host stopped with reason 'credential revoked'.";
  }

  private static async Task<AersApiException?> Assert401Async<T>(Func<Task<T>> request)
  {
    try
    {
      await request();
      return null;
    }
    catch (AersApiException ex)
    {
      return ex;
    }
  }

  private static async Task WaitAsync(ScenarioRun run, Func<bool> condition, TimeSpan timeout, string what)
  {
    var deadline = run.Context.Clock.GetUtcNow() + timeout;
    while (!condition())
    {
      if (run.Context.Clock.GetUtcNow() >= deadline)
        throw new ScenarioFailedException($"Expectation failed: {what} did not happen within {timeout.TotalSeconds:0} s.");
      await Task.Delay(100, run.Cancellation);
    }
  }
}
