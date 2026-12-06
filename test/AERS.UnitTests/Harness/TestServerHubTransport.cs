using System.Text.Json;
using AERS.AgentClient;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

namespace AERS.UnitTests;

/// <summary>
/// IHubTransport over the in-process TestServer (long polling). It never reconnects on its own: tests decide when a client
/// disconnects and reconnects, so every redelivery and grace-period scenario is explicit.
/// </summary>
internal sealed class TestServerHubTransport : IHubTransport
{
  private readonly HubConnection connection;

  public TestServerHubTransport(Uri hubUri, string? apiKey, Func<HttpMessageHandler> handlerFactory)
  {
    connection = new HubConnectionBuilder()
      .WithUrl(hubUri, options =>
      {
        if (apiKey is not null)
          options.Headers["X-Api-Key"] = apiKey;
        options.HttpMessageHandlerFactory = _ => handlerFactory();
        options.Transports = HttpTransportType.LongPolling;
      })
      .Build();

    connection.On<JsonElement>("Receive", envelope => MessageReceived?.Invoke(envelope) ?? Task.CompletedTask);
    connection.Closed += exception => Closed?.Invoke(exception) ?? Task.CompletedTask;
  }

  public bool IsConnected => connection.State == HubConnectionState.Connected;

  public event Func<JsonElement, Task>? MessageReceived;
  public event Func<Exception?, Task>? Closed;
  public event Action? Reconnecting
  {
    add { }
    remove { }
  }
  public event Action<string?>? Reconnected
  {
    add { }
    remove { }
  }

  public Task StartAsync(CancellationToken cancellationToken = default) => connection.StartAsync(cancellationToken);

  public Task StopAsync(CancellationToken cancellationToken = default) => connection.StopAsync(cancellationToken);

  public async Task<JsonElement> SendAsync(JsonElement envelope, CancellationToken cancellationToken = default) =>
    (await connection.InvokeAsync<JsonElement>("Send", envelope, cancellationToken)).Clone();

  public Task<T> InvokeAsync<T>(string method, object?[] args, CancellationToken cancellationToken = default) =>
    connection.InvokeCoreAsync<T>(method, args, cancellationToken);

  public ValueTask DisposeAsync() => connection.DisposeAsync();
}
