using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AERS.AgentClient;
using AERS.DummyAgent.Core.Scenarios;

namespace AERS.UnitTests;

/// <summary>Fault-injection knobs for <see cref="FakeAersServer"/> so unit tests can exercise both PASS and FAIL paths of real scenarios.</summary>
internal sealed record FakeAersServerOptions
{
  public int MaxRecursionDepth { get; init; } = 3;
  public int RateLimitMaxTasks { get; init; } = 50;
  public TimeSpan RateLimitWindow { get; init; } = TimeSpan.FromMilliseconds(120);
  public TimeSpan TaskTimeout { get; init; } = TimeSpan.FromSeconds(5);
  public TimeSpan TargetDisconnectGrace { get; init; } = TimeSpan.FromSeconds(3);

  // Surgical faults for FAIL-path tests:
  public bool CorruptEchoOutput { get; init; }
  public bool RedeliverAfterAck { get; init; }
  public string TimeoutErrorCode { get; init; } = "TASK_TIMEOUT";
  public bool TargetUnavailableRetryable { get; init; } = true;
  public bool CorruptChildDepth { get; init; }
  public bool OmitCycleRootTaskId { get; init; }
  public bool OmitMaxDepthDetail { get; init; }
  public bool SecondWindowExtraAllowed { get; init; }
  public bool UnknownAgentReturns403 { get; init; }
  public bool AllowRestAfterDeregister { get; init; }
  public bool OmitOrphanSuspectFlag { get; init; }
  public bool DropLastAgentFromDiscovery { get; init; }
  public bool StripCompanySummaryInResult { get; init; }
  public bool MutateSecondRecommendScore { get; init; }
}

/// <summary>
/// In-memory protocol-faithful AERS server (HTTP + hub transport router) for unit-testing real <see cref="ScenarioCatalog"/>
/// scenarios without Docker. Supports register/discover/deregister, task routing, cycle/depth/rate-limit/domain policy checks,
/// offline redelivery + ack, silent timeout, target disconnect grace, and <c>audit_events</c> probing.
/// </summary>
internal sealed class FakeAersServer : IDisposable
{
  private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

  private readonly FakeAersServerOptions options;
  private readonly ConcurrentDictionary<Guid, AgentState> agents = new();
  private readonly ConcurrentDictionary<string, AgentState> agentsByKey = new(StringComparer.Ordinal);
  private readonly ConcurrentDictionary<Guid, TaskState> tasks = new();
  private readonly ConcurrentDictionary<Guid, JsonElement> auditCreated = new();
  private readonly ConcurrentDictionary<Guid, InMemoryTransport> connections = new();
  private readonly ConcurrentDictionary<Guid, RateBucket> rateBuckets = new();
  private readonly CancellationTokenSource lifetime = new();
  private int recommendCompletions;

  public FakeAersServer(FakeAersServerOptions? options = null) =>
    this.options = options ?? new FakeAersServerOptions();

  public HttpClient CreateHttpClient() => new(new Handler(this)) { BaseAddress = new Uri("http://fake-aers.test/") };

  public ScenarioContext CreateScenarioContext(HttpClient http, bool includeAuditProbe = true) => new()
  {
    BaseUrl = http.BaseAddress!,
    RegistrationKey = "fake-reg-key",
    Http = http,
    Log = _ => { },
    TransportFactory = connOptions => new InMemoryTransport(this, connOptions.ApiKey ?? string.Empty),
    AuditProbe = includeAuditProbe ? QueryAuditAsync : null,
    ScenarioTimeLimit = TimeSpan.FromSeconds(15),
    TimeoutProbe = TimeSpan.FromSeconds(5),
    RedeliveryQuietPeriod = TimeSpan.FromMilliseconds(150)
  };

  public Task<JsonElement?> QueryAuditAsync(Guid taskId, CancellationToken ct) =>
    Task.FromResult(auditCreated.TryGetValue(taskId, out var details) ? (JsonElement?)details : null);

  public void Dispose()
  {
    lifetime.Cancel();
    lifetime.Dispose();
  }

  // ---- HTTP endpoints ----------------------------------------------------------------------------------------------------

  private async Task<HttpResponseMessage> HandleHttpAsync(HttpRequestMessage request, CancellationToken ct)
  {
    var path = request.RequestUri!.AbsolutePath.TrimEnd('/');
    var method = request.Method;

    if (method == HttpMethod.Post && path == "/agents/register")
    {
      var body = await request.Content!.ReadAsStringAsync(ct);
      using var doc = JsonDocument.Parse(body);
      var card = doc.RootElement.GetProperty("agentCard").Deserialize<AgentCardSubmission>(JsonOptions)!;
      var id = Guid.NewGuid();
      var key = $"aers_fake_{id:N}";
      var state = new AgentState(id, key, card);
      agents[id] = state;
      agentsByKey[key] = state;
      return JsonResponse(HttpStatusCode.Created, new { agentId = id, apiKey = key });
    }

    var caller = Authenticate(request);
    if (caller is null)
      return ErrorResponse(HttpStatusCode.Unauthorized, "AUTHENTICATION_FAILED", "Invalid or revoked API key.");

    if (method == HttpMethod.Post && path.StartsWith("/agents/", StringComparison.Ordinal) && path.EndsWith("/heartbeat", StringComparison.Ordinal))
    {
      var idText = path["/agents/".Length..^"/heartbeat".Length];
      if (!Guid.TryParse(idText, out var id) || !agents.TryGetValue(id, out var agent) || agent.Deregistered)
        return ErrorResponse(HttpStatusCode.NotFound, "AGENT_NOT_FOUND", "Agent not found.");
      if (agent.Id != caller.Id)
        return ErrorResponse(HttpStatusCode.Unauthorized, "AUTHENTICATION_FAILED", "Key mismatch.");
      agent.LastHeartbeatAt = DateTimeOffset.UtcNow;
      return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    if (method == HttpMethod.Delete && path.StartsWith("/agents/", StringComparison.Ordinal))
    {
      var idText = path["/agents/".Length..];
      if (!Guid.TryParse(idText, out var id) || !agents.TryGetValue(id, out var agent) || agent.Deregistered)
        return ErrorResponse(HttpStatusCode.NotFound, "AGENT_NOT_FOUND", "Agent not found.");
      agent.Deregistered = true;
      if (connections.TryRemove(agent.Id, out var active))
        await active.AbortByServerAsync();
      return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    if (method == HttpMethod.Get && path == "/agents")
    {
      var query = ParseQuery(request.RequestUri.Query);
      var domain = query.GetValueOrDefault("domain");
      if (!string.IsNullOrEmpty(domain) && !string.Equals(domain, caller.Card.Domain, StringComparison.Ordinal))
        return ErrorResponse(HttpStatusCode.Forbidden, "DOMAIN_FORBIDDEN", "Cross-domain discovery is forbidden.");
      var scopeDomain = string.IsNullOrEmpty(domain) ? caller.Card.Domain : domain;
      var capability = query.GetValueOrDefault("capability");
      var onlineOnly = string.Equals(query.GetValueOrDefault("onlineOnly"), "true", StringComparison.OrdinalIgnoreCase);

      var matching = agents.Values
        .Where(a => !a.Deregistered && string.Equals(a.Card.Domain, scopeDomain, StringComparison.Ordinal))
        .Where(a => string.IsNullOrEmpty(capability) || a.Card.Capabilities.Any(c => c.Name == capability))
        .Where(a => !onlineOnly || connections.ContainsKey(a.Id))
        .Select(a => a.ToCard())
        .ToList();

      if (options.DropLastAgentFromDiscovery && matching.Count > 1)
        matching.RemoveAt(matching.Count - 1);

      return JsonResponse(HttpStatusCode.OK, new { agents = matching, nextCursor = (string?)null });
    }

    if (method == HttpMethod.Get && path.StartsWith("/agents/", StringComparison.Ordinal))
    {
      var idText = path["/agents/".Length..];
      if (!Guid.TryParse(idText, out var id) || !agents.TryGetValue(id, out var target) || target.Deregistered)
      {
        return options.UnknownAgentReturns403
          ? ErrorResponse(HttpStatusCode.Forbidden, "DOMAIN_FORBIDDEN", "Fault-injected 403 instead of 404.")
          : ErrorResponse(HttpStatusCode.NotFound, "AGENT_NOT_FOUND", "Agent not found.");
      }

      if (!string.Equals(target.Card.Domain, caller.Card.Domain, StringComparison.Ordinal))
        return ErrorResponse(HttpStatusCode.Forbidden, "DOMAIN_FORBIDDEN", "Cross-domain read is forbidden.");

      var online = connections.ContainsKey(target.Id) ? "online" : "offline";
      return JsonResponse(HttpStatusCode.OK, new
      {
        agentCard = target.ToCard(),
        runtimeStatus = new { agentId = target.Id, status = online, lastHeartbeatAt = target.LastHeartbeatAt }
      });
    }

    if (method == HttpMethod.Get && path.StartsWith("/tasks/", StringComparison.Ordinal))
    {
      var idText = path["/tasks/".Length..];
      if (!Guid.TryParse(idText, out var id) || !tasks.TryGetValue(id, out var task))
        return ErrorResponse(HttpStatusCode.NotFound, "TASK_NOT_FOUND", "Task not found.");
      if (task.CallerAgentId != caller.Id && task.TargetAgentId != caller.Id)
        return ErrorResponse(HttpStatusCode.Forbidden, "TASK_ACCESS_FORBIDDEN", "Not caller or target.");
      return JsonResponse(HttpStatusCode.OK, task.ToQueryResult());
    }

    return ErrorResponse(HttpStatusCode.NotFound, "NOT_FOUND", $"Unhandled path {method} {path}");
  }

  private AgentState? Authenticate(HttpRequestMessage request)
  {
    if (!request.Headers.TryGetValues("X-Api-Key", out var values))
      return null;
    var key = values.FirstOrDefault();
    if (key is null || !agentsByKey.TryGetValue(key, out var agent))
      return null;
    if (agent.Deregistered && !options.AllowRestAfterDeregister)
      return null;
    return agent;
  }

  // ---- Hub protocol ------------------------------------------------------------------------------------------------------

  private AgentState ConnectTransport(string apiKey, InMemoryTransport transport)
  {
    if (!agentsByKey.TryGetValue(apiKey, out var agent) || agent.Deregistered)
      throw new HttpRequestException("401 Unauthorized (revoked or unknown key).");
    agent.DisconnectedAt = null;
    connections[agent.Id] = transport;

    // Redeliver any terminal, unacknowledged tasks of this caller (or all terminal tasks when RedeliverAfterAck fault is active).
    var pending = tasks.Values
      .Where(t => t.CallerAgentId == agent.Id && t.Status is "completed" or "failed" && (options.RedeliverAfterAck || t.AcknowledgedAt is null))
      .ToList();
    if (pending.Count > 0)
    {
      _ = Task.Run(async () =>
      {
        foreach (var task in pending)
          await PushResultToCallerAsync(task);
      });
    }

    return agent;
  }

  private void DisconnectTransport(AgentState agent, InMemoryTransport transport)
  {
    if (connections.TryGetValue(agent.Id, out var current) && ReferenceEquals(current, transport))
    {
      connections.TryRemove(agent.Id, out _);
      agent.DisconnectedAt = DateTimeOffset.UtcNow;
      var activeForTarget = tasks.Values.Where(t => t.TargetAgentId == agent.Id && t.Status == "working").ToList();
      foreach (var task in activeForTarget)
        ScheduleTargetGraceCheck(agent, task);
    }
  }

  private Task<JsonElement> HandleHubSendAsync(AgentState caller, JsonElement envelope)
  {
    var messageType = envelope.GetProperty("messageType").GetString();
    var payload = envelope.GetProperty("payload");
    return messageType switch
    {
      "task.create" => Task.FromResult(HandleTaskCreate(caller, payload)),
      "task.result" => Task.FromResult(HandleTaskResult(caller, payload)),
      "task.ack" => Task.FromResult(HandleTaskAck(caller, payload)),
      _ => Task.FromResult(Reject("VALIDATION_ERROR", $"Unknown messageType '{messageType}'."))
    };
  }

  private JsonElement HandleTaskCreate(AgentState caller, JsonElement payload)
  {
    var targetId = payload.GetProperty("targetAgentId").GetGuid();
    var capability = payload.GetProperty("capability").GetString()!;
    var input = payload.GetProperty("input").Clone();
    Guid? parentTaskId = payload.TryGetProperty("parentTaskId", out var parentEl) && parentEl.ValueKind == JsonValueKind.String
      ? parentEl.GetGuid()
      : null;

    // Rate limit
    var rateRejection = CheckRateLimit(caller.Id);
    if (rateRejection is { } limited)
      return limited;

    if (!agents.TryGetValue(targetId, out var target) || target.Deregistered)
      return Reject("AGENT_NOT_FOUND", "Target agent not found.");

    if (!string.Equals(target.Card.Domain, caller.Card.Domain, StringComparison.Ordinal))
      return Reject("DOMAIN_FORBIDDEN", "Cross-domain calls are forbidden.");

    TaskState? parent = null;
    if (parentTaskId is { } pid && !tasks.TryGetValue(pid, out parent))
      return Reject("TASK_NOT_FOUND", "Parent task not found.");

    var newTaskId = Guid.NewGuid();
    var rootTaskId = parent?.RootTaskId ?? newTaskId;
    var depth = parent is null ? 0 : parent.Depth + 1;
    var ancestors = parent is null ? new List<Guid> { caller.Id } : [.. parent.Ancestors, caller.Id];

    // Cycle check
    if (ancestors.Contains(targetId))
    {
      var details = options.OmitCycleRootTaskId
        ? (object)new { targetAgentId = targetId }
        : new { rootTaskId = rootTaskId.ToString("D"), targetAgentId = targetId };
      return Reject("CYCLE_DETECTED", "Call creates a cycle.", details);
    }

    // Depth check
    if (depth > options.MaxRecursionDepth)
    {
      var details = options.OmitMaxDepthDetail
        ? (object)new { depth }
        : new { depth, maxDepth = options.MaxRecursionDepth };
      return Reject("DEPTH_EXCEEDED", "Maximum recursion depth exceeded.", details);
    }

    if (!connections.TryGetValue(targetId, out var targetTransport))
      return Reject("TARGET_UNAVAILABLE", "Target is offline.", retryable: true);

    var now = DateTimeOffset.UtcNow;
    var isCallerBusy = tasks.Values.Any(t => t.TargetAgentId == caller.Id && t.Status == "working");
    var orphanSuspect = parent is null && isCallerBusy && !options.OmitOrphanSuspectFlag;
    auditCreated[newTaskId] = JsonSerializer.SerializeToElement(
      orphanSuspect ? new { orphanSuspect = true } : (object)new { }, JsonOptions);

    var task = new TaskState
    {
      TaskId = newTaskId,
      CallerAgentId = caller.Id,
      TargetAgentId = targetId,
      Capability = capability,
      Status = "working",
      ParentTaskId = parentTaskId,
      RootTaskId = rootTaskId,
      Depth = depth,
      Ancestors = ancestors,
      CreatedAt = now,
      StartedAt = now,
      DeadlineAt = parent is null ? now + options.TaskTimeout : Min(parent.DeadlineAt, now + options.TaskTimeout)
    };
    tasks[newTaskId] = task;

    var invokeDepth = options.CorruptChildDepth && parent is not null ? 0 : depth;
    _ = targetTransport.DeliverAsync("task.invoke", new
    {
      taskId = newTaskId,
      rootTaskId,
      parentTaskId,
      depth = invokeDepth,
      capability,
      input,
      policyContext = (object?)null
    });

    ScheduleTaskTimeout(task);

    return JsonSerializer.SerializeToElement(new
    {
      accepted = true,
      taskId = newTaskId,
      status = "working",
      error = (object?)null
    }, JsonOptions);
  }

  private JsonElement HandleTaskResult(AgentState sender, JsonElement payload)
  {
    var taskId = payload.GetProperty("taskId").GetGuid();
    if (!tasks.TryGetValue(taskId, out var task) || task.TargetAgentId != sender.Id)
      return Reject("TASK_ACCESS_FORBIDDEN", "Only the target may submit a result.");
    if (task.Status is "completed" or "failed")
      return Reject("TASK_STATE_CONFLICT", "Task is already terminal.");

    var status = payload.GetProperty("status").GetString() ?? "failed";
    JsonElement? output = payload.TryGetProperty("output", out var outEl) && outEl.ValueKind != JsonValueKind.Null
      ? outEl.Clone()
      : null;
    TaskError? error = payload.TryGetProperty("error", out var errEl) && errEl.ValueKind != JsonValueKind.Null
      ? errEl.Deserialize<TaskError>(JsonOptions)
      : null;

    if (options.CorruptEchoOutput && task.Capability == "echo" && status == "completed")
      output = JsonSerializer.SerializeToElement(new { message = "corrupted" }, JsonOptions);

    if (options.StripCompanySummaryInResult && task.Capability == "search_jobs" && output is { } searchOut)
      output = StripCompanyNotes(searchOut);

    if (options.MutateSecondRecommendScore && task.Capability == "recommend_jobs" && status == "completed" && output is { } recOut)
    {
      if (Interlocked.Increment(ref recommendCompletions) >= 2)
        output = MutateRecommendOutput(recOut);
    }

    if (task.TryFinish(status, output, error))
      _ = PushResultToCallerAsync(task);

    return JsonSerializer.SerializeToElement(new { accepted = true, taskId, status = task.Status, error = (object?)null }, JsonOptions);
  }

  private JsonElement HandleTaskAck(AgentState caller, JsonElement payload)
  {
    var taskId = payload.GetProperty("taskId").GetGuid();
    if (!tasks.TryGetValue(taskId, out var task))
      return Reject("TASK_NOT_FOUND", "Task not found.");
    if (task.CallerAgentId != caller.Id)
      return Reject("TASK_ACCESS_FORBIDDEN", "Only the caller can acknowledge.");
    if (task.Status is not ("completed" or "failed"))
      return Reject("TASK_STATE_CONFLICT", "Task is not terminal.");
    if (!options.RedeliverAfterAck)
      task.AcknowledgedAt ??= DateTimeOffset.UtcNow;
    return JsonSerializer.SerializeToElement(new { accepted = true, taskId, status = task.Status, error = (object?)null }, JsonOptions);
  }

  private JsonElement? CheckRateLimit(Guid callerId)
  {
    var bucket = rateBuckets.GetOrAdd(callerId, _ => new RateBucket());
    lock (bucket)
    {
      var now = DateTimeOffset.UtcNow;
      if (bucket.WindowEndsAt <= now)
      {
        bucket.WindowIndex++;
        bucket.Count = 0;
        bucket.WindowEndsAt = now + options.RateLimitWindow;
      }

      var effectiveLimit = options.SecondWindowExtraAllowed && bucket.WindowIndex >= 2
        ? options.RateLimitMaxTasks + 1
        : options.RateLimitMaxTasks;

      if (bucket.Count >= effectiveLimit)
      {
        return Reject(
          "RATE_LIMITED",
          "Rate limit exceeded.",
          new { limit = options.RateLimitMaxTasks, remaining = 0, resetAt = bucket.WindowEndsAt.ToString("O") },
          retryable: true);
      }

      bucket.Count++;
      return null;
    }
  }

  private void ScheduleTaskTimeout(TaskState task)
  {
    var delay = task.DeadlineAt - DateTimeOffset.UtcNow;
    if (delay < TimeSpan.Zero)
      delay = TimeSpan.Zero;
    _ = Task.Run(async () =>
    {
      try
      {
        await Task.Delay(delay, lifetime.Token);
      }
      catch (OperationCanceledException)
      {
        return;
      }

      if (task.TryFinish("failed", null, new TaskError(options.TimeoutErrorCode, "The task timed out.")))
        await PushResultToCallerAsync(task);
    });
  }

  private void ScheduleTargetGraceCheck(AgentState target, TaskState task)
  {
    var grace = options.TargetDisconnectGrace;
    _ = Task.Run(async () =>
    {
      try
      {
        if (grace > TimeSpan.Zero)
          await Task.Delay(grace, lifetime.Token);
      }
      catch (OperationCanceledException)
      {
        return;
      }

      if (!connections.ContainsKey(target.Id) && task.Status == "working")
      {
        var err = new TaskError("TARGET_UNAVAILABLE", "Target disconnected past grace.", null, options.TargetUnavailableRetryable);
        if (task.TryFinish("failed", null, err))
          await PushResultToCallerAsync(task);
      }
    });
  }

  private Task PushResultToCallerAsync(TaskState task)
  {
    if (!connections.TryGetValue(task.CallerAgentId, out var callerTransport))
      return Task.CompletedTask;
    return callerTransport.DeliverAsync("task.result", new
    {
      taskId = task.TaskId,
      status = task.Status,
      output = task.Output,
      error = task.Error
    });
  }

  // ---- helpers -----------------------------------------------------------------------------------------------------------

  private static JsonElement StripCompanyNotes(JsonElement searchOutput)
  {
    var node = JsonNode.Parse(searchOutput.GetRawText())!.AsObject();
    if (node["jobs"] is JsonArray jobs)
    {
      foreach (var item in jobs)
        if (item is JsonObject obj && obj["summary"] is JsonValue)
          obj["summary"] = "Stripped summary without enrichment.";
    }

    using var doc = JsonDocument.Parse(node.ToJsonString());
    return doc.RootElement.Clone();
  }

  private static JsonElement MutateRecommendOutput(JsonElement recOutput)
  {
    var node = JsonNode.Parse(recOutput.GetRawText())!.AsObject();
    if (node["recommendations"] is JsonArray recs && recs.Count > 0 && recs[0] is JsonObject first)
      first["fitScore"] = 1.0;
    using var doc = JsonDocument.Parse(node.ToJsonString());
    return doc.RootElement.Clone();
  }

  private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a <= b ? a : b;

  private static JsonElement Reject(string code, string message, object? details = null, bool retryable = false) =>
    JsonSerializer.SerializeToElement(new
    {
      accepted = false,
      taskId = (Guid?)null,
      status = (string?)null,
      error = new { code, message, details, retryable }
    }, JsonOptions);

  private static HttpResponseMessage JsonResponse(HttpStatusCode status, object body) =>
    new(status) { Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json") };

  private static HttpResponseMessage ErrorResponse(HttpStatusCode status, string code, string message) =>
    JsonResponse(status, new { code, message });

  private static Dictionary<string, string> ParseQuery(string query)
  {
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    if (string.IsNullOrEmpty(query))
      return result;
    foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
    {
      var parts = pair.Split('=', 2);
      result[Uri.UnescapeDataString(parts[0])] = parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
    }

    return result;
  }

  private sealed class Handler(FakeAersServer owner) : HttpMessageHandler
  {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
      owner.HandleHttpAsync(request, cancellationToken);
  }

  private sealed class InMemoryTransport(FakeAersServer owner, string apiKey) : IHubTransport
  {
    private AgentState? agent;

    public bool IsConnected { get; private set; }
    public event Func<JsonElement, Task>? MessageReceived;
    public event Func<Exception?, Task>? Closed;
    public event Action? Reconnecting;
    public event Action<string?>? Reconnected;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
      agent = owner.ConnectTransport(apiKey, this);
      IsConnected = true;
      return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
      if (IsConnected && agent is not null)
      {
        IsConnected = false;
        owner.DisconnectTransport(agent, this);
      }

      return Task.CompletedTask;
    }

    public async Task AbortByServerAsync()
    {
      IsConnected = false;
      Reconnecting?.Invoke();
      if (Closed is not null)
        await Closed(new IOException("Connection aborted by server."));
    }

    public Task<JsonElement> SendAsync(JsonElement envelope, CancellationToken cancellationToken = default)
    {
      if (!IsConnected || agent is null)
        throw new NotConnectedException();
      return owner.HandleHubSendAsync(agent, envelope);
    }

    public Task<T> InvokeAsync<T>(string method, object?[] args, CancellationToken cancellationToken = default)
    {
      if (!IsConnected)
        throw new NotConnectedException();
      return Task.FromResult((T)(object)new ServerIdentity("fake-1", "conn-1"));
    }

    public Task DeliverAsync(string messageType, object payload)
    {
      if (!IsConnected)
        return Task.CompletedTask;
      var envelope = JsonSerializer.SerializeToElement(new { messageType, correlationId = (string?)null, payload }, JsonOptions);
      return MessageReceived?.Invoke(envelope) ?? Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
      _ = StopAsync();
      _ = Reconnected;
      return ValueTask.CompletedTask;
    }
  }

  private sealed class AgentState(Guid id, string apiKey, AgentCardSubmission card)
  {
    public Guid Id { get; } = id;
    public string ApiKey { get; } = apiKey;
    public AgentCardSubmission Card { get; } = card;
    public bool Deregistered { get; set; }
    public DateTimeOffset? LastHeartbeatAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DisconnectedAt { get; set; }

    public AgentCard ToCard() => new(Id, Card.Name, Card.Domain, Card.Description, Card.Capabilities, Card.OwnerRef);
  }

  private sealed class TaskState
  {
    private readonly object gate = new();
    public required Guid TaskId { get; init; }
    public required Guid CallerAgentId { get; init; }
    public required Guid TargetAgentId { get; init; }
    public required string Capability { get; init; }
    public required string Status { get; set; }
    public JsonElement? Output { get; private set; }
    public TaskError? Error { get; private set; }
    public Guid? ParentTaskId { get; init; }
    public required Guid RootTaskId { get; init; }
    public required int Depth { get; init; }
    public required List<Guid> Ancestors { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public DateTimeOffset? AcknowledgedAt { get; set; }
    public required DateTimeOffset DeadlineAt { get; init; }

    public bool TryFinish(string status, JsonElement? output, TaskError? error)
    {
      lock (gate)
      {
        if (Status is "completed" or "failed")
          return false;
        Status = status;
        Output = output;
        Error = error;
        CompletedAt = DateTimeOffset.UtcNow;
        return true;
      }
    }

    public TaskQueryResult ToQueryResult()
    {
      lock (gate)
      {
        return new TaskQueryResult(
          TaskId, CallerAgentId, TargetAgentId, Capability, Status, Output,
          ParentTaskId, RootTaskId, Depth, CreatedAt, StartedAt, CompletedAt, Error);
      }
    }
  }

  private sealed class RateBucket
  {
    public int WindowIndex { get; set; }
    public int Count { get; set; }
    public DateTimeOffset WindowEndsAt { get; set; }
  }
}
