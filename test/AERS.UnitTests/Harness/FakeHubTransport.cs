using System.Text.Json;
using AERS.AgentClient;

namespace AERS.UnitTests;

/// <summary>A scripted IHubTransport: records every envelope sent and lets a test push server messages.</summary>
internal sealed class FakeHubTransport : IHubTransport
{
  private readonly List<JsonElement> sent = [];

  public bool IsConnected { get; private set; }

  public event Func<JsonElement, Task>? MessageReceived;
  public event Func<Exception?, Task>? Closed;
  public event Action? Reconnecting;
  public event Action<string?>? Reconnected;

  /// <summary>Answers every envelope; the default accepts it.</summary>
  public Func<JsonElement, JsonElement> Respond { get; set; } = _ => Json("""{"accepted":true,"taskId":null,"status":null,"error":null}""");

  public List<string> InvokedMethods { get; } = [];

  public IReadOnlyList<JsonElement> Sent
  {
    get
    {
      lock (sent)
        return sent.ToArray();
    }
  }

  public IReadOnlyList<JsonElement> Of(string messageType) =>
    Sent.Where(envelope => envelope.GetProperty("messageType").GetString() == messageType).ToArray();

  public static JsonElement Json(string text)
  {
    using var document = JsonDocument.Parse(text);
    return document.RootElement.Clone();
  }

  public Task StartAsync(CancellationToken cancellationToken = default)
  {
    IsConnected = true;
    return Task.CompletedTask;
  }

  public Task StopAsync(CancellationToken cancellationToken = default)
  {
    IsConnected = false;
    return Closed?.Invoke(null) ?? Task.CompletedTask;
  }

  public Task<JsonElement> SendAsync(JsonElement envelope, CancellationToken cancellationToken = default)
  {
    var copy = envelope.Clone();
    var response = Respond(copy);
    lock (sent)
      sent.Add(copy);
    return Task.FromResult(response);
  }

  public Task<T> InvokeAsync<T>(string method, object?[] args, CancellationToken cancellationToken = default)
  {
    InvokedMethods.Add(method);
    return Task.FromResult((T)(object)new ServerIdentity("aers-1", "connection-1"));
  }

  public Task PushAsync(string messageType, object payload) =>
    MessageReceived?.Invoke(JsonSerializer.SerializeToElement(new { messageType, correlationId = (string?)null, payload }))
    ?? Task.CompletedTask;

  public void RaiseReconnected()
  {
    Reconnecting?.Invoke();
    Reconnected?.Invoke("connection-2");
  }

  public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
