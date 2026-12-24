using System.Collections.Concurrent;
using System.Text.Json;
using AERS.AgentClient;

namespace AERS.UnitTests;

/// <summary>One envelope received from the server, in arrival order.</summary>
public sealed record ReceivedEnvelope(int Sequence, string MessageType, JsonElement Payload, DateTimeOffset ReceivedAt)
{
  public Guid? TaskId =>
    Payload.ValueKind == JsonValueKind.Object
    && Payload.TryGetProperty("taskId", out var value)
    && value.ValueKind == JsonValueKind.String
    && Guid.TryParse(value.GetString(), out var id)
      ? id
      : null;

  public string? Status =>
    Payload.ValueKind == JsonValueKind.Object && Payload.TryGetProperty("status", out var value) ? value.GetString() : null;

  public string? ErrorCode =>
    Payload.ValueKind == JsonValueKind.Object
    && Payload.TryGetProperty("error", out var error)
    && error.ValueKind == JsonValueKind.Object
      ? error.GetProperty("code").GetString()
      : null;
}

/// <summary>
/// A hub client built on AERS.AgentClient (AersAgentConnection) over the TestServer transport. It records every received
/// envelope with its arrival order and exposes the raw acknowledgements of the hub method Send, so tests can assert the wire
/// shape. It never sends task.ack by itself: acknowledgement is always an explicit test step.
/// </summary>
public sealed class RecordingHubClient : IAsyncDisposable
{
  private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never };

  private readonly ConcurrentQueue<ReceivedEnvelope> received = new();
  private readonly TestServerHubTransport transport;
  private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
  private int sequence;

  public RecordingHubClient(AersTestFactory factory, RegisteredAgent agent, string? apiKey)
  {
    Agent = agent;
    transport = new TestServerHubTransport(factory.HubUri, apiKey, () => factory.Server.CreateHandler());
    transport.MessageReceived += envelope =>
    {
      var clone = envelope.Clone();
      received.Enqueue(new ReceivedEnvelope(
        Interlocked.Increment(ref sequence),
        clone.GetProperty("messageType").GetString() ?? string.Empty,
        clone.GetProperty("payload"),
        DateTimeOffset.UtcNow));
      return Task.CompletedTask;
    };
    transport.Closed += _ =>
    {
      closed.TrySetResult();
      return Task.CompletedTask;
    };

    Connection = new AersAgentConnection(
      factory.CreateClient(),
      new AersAgentConnectionOptions
      {
        HubUrl = factory.HubUri,
        ApiKey = apiKey,
        AutoAcknowledge = false,
        ResultSendRetryCount = 0,
        ResultSendRetryDelay = TimeSpan.FromMilliseconds(50)
      },
      transport);
  }

  public RegisteredAgent Agent { get; }

  public Guid AgentId => Agent.AgentId;

  public AersAgentConnection Connection { get; }

  public bool IsConnected => transport.IsConnected;

  /// <summary>Completes when the server (or a Stop) closes the connection.</summary>
  public Task Closed => closed.Task;

  public IReadOnlyList<ReceivedEnvelope> Received => received.ToArray();

  public IReadOnlyList<ReceivedEnvelope> Of(string messageType) =>
    received.Where(envelope => envelope.MessageType == messageType).ToArray();

  public IReadOnlyList<ReceivedEnvelope> ResultsFor(Guid taskId) =>
    received.Where(envelope => envelope.MessageType == "task.result" && envelope.TaskId == taskId).ToArray();

  public Task StartAsync() => Connection.StartAsync();

  public Task DisconnectAsync() => Connection.StopAsync();

  public Task ReconnectAsync() => Connection.ReconnectAsync();

  // ---- handlers (the target side) -------------------------------------------------------------------------------------

  /// <summary>Answers every invocation of the capability with a completed result.</summary>
  public void Echo(string capability, object? output = null) =>
    Connection.RegisterInvocationHandler(capability, _ => Task.FromResult(new InvocationResult(
      "completed", JsonSerializer.SerializeToElement(output ?? new { message = "ok" }, Json), null)));

  /// <summary>Receives invocations and never answers them (a silent or stuck target).</summary>
  public void Silent(string capability) =>
    Connection.RegisterInvocationHandler(capability, _ => Task.FromResult(new InvocationResult("completed", null, null, SuppressReply: true)));

  public void Handle(string capability, Func<TaskInvocation, Task<InvocationResult>> handler) =>
    Connection.RegisterInvocationHandler(capability, handler);

  public static InvocationResult Completed(object? output = null) =>
    new("completed", JsonSerializer.SerializeToElement(output ?? new { message = "ok" }, Json), null);

  public static InvocationResult Failed(string code, string message = "failed", bool retryable = false) =>
    new("failed", null, new TaskError(code, message, null, retryable));

  public IReadOnlyList<ReceivedEnvelope> Invocations => Of("task.invoke");

  // ---- raw wire operations ---------------------------------------------------------------------------------------------

  public Task<JsonElement> SendEnvelopeAsync(string messageType, object payload, string? correlationId = null) =>
    transport.SendAsync(JsonSerializer.SerializeToElement(new { messageType, correlationId, payload }, Json));

  public Task<JsonElement> SendRawAsync(JsonElement envelope) => transport.SendAsync(envelope);

  /// <summary>Sends task.create and returns the raw acknowledgement { accepted, taskId, status, error }.</summary>
  public Task<JsonElement> CreateAsync(Guid targetAgentId, string capability, object? input = null, Guid? parentTaskId = null, string? correlationId = null) =>
    SendEnvelopeAsync("task.create", new
    {
      targetAgentId,
      capability,
      input = input ?? new { },
      parentTaskId
    }, correlationId);

  public Task<JsonElement> SendResultAsync(Guid taskId, string status, object? output, object? error) =>
    SendEnvelopeAsync("task.result", new { taskId, status, output, error });

  public Task<JsonElement> AckAsync(Guid taskId) => SendEnvelopeAsync("task.ack", new { taskId });

  // ---- waiting ---------------------------------------------------------------------------------------------------------

  public async Task<ReceivedEnvelope> WaitForAsync(Func<ReceivedEnvelope, bool> predicate, string description, TimeSpan? timeout = null)
  {
    ReceivedEnvelope? match = null;
    await TestWait.UntilAsync(() => (match = received.FirstOrDefault(predicate)) is not null, description, timeout);
    return match!;
  }

  public Task<ReceivedEnvelope> WaitForResultAsync(Guid taskId, TimeSpan? timeout = null) =>
    WaitForAsync(envelope => envelope.MessageType == "task.result" && envelope.TaskId == taskId, $"task.result of {taskId}", timeout);

  public Task<ReceivedEnvelope> WaitForInvocationAsync(TimeSpan? timeout = null) =>
    WaitForAsync(envelope => envelope.MessageType == "task.invoke", "a task.invoke", timeout);

  public async ValueTask DisposeAsync() => await Connection.DisposeAsync();
}

/// <summary>Helpers to read acknowledgements of the hub method Send.</summary>
public static class AckExtensions
{
  public static bool Accepted(this JsonElement ack) => ack.GetProperty("accepted").GetBoolean();

  public static Guid TaskId(this JsonElement ack) => Guid.Parse(ack.GetProperty("taskId").GetString()!);

  public static string? Status(this JsonElement ack) =>
    ack.GetProperty("status").ValueKind == JsonValueKind.Null ? null : ack.GetProperty("status").GetString();

  public static string? ErrorCode(this JsonElement ack) =>
    ack.GetProperty("error").ValueKind == JsonValueKind.Null ? null : ack.GetProperty("error").GetProperty("code").GetString();

  public static JsonElement ErrorDetails(this JsonElement ack) => ack.GetProperty("error").GetProperty("details");
}
