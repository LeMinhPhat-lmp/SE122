using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Http.Connections.Client;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace AERS.AgentClient;

public sealed class SignalRHubTransport : IHubTransport
{
  private readonly HubConnection connection;

  public SignalRHubTransport(AersAgentConnectionOptions options)
  {
    ArgumentNullException.ThrowIfNull(options);
    if (!options.HubUrl.IsAbsoluteUri)
      throw new ArgumentException("HubUrl must be an absolute URI.", nameof(options));

    connection = new HubConnectionBuilder()
      .WithUrl(options.HubUrl, http => Configure(http, options))
      .WithAutomaticReconnect(new AgentReconnectPolicy())
      .AddJsonProtocol()
      .Build();
    connection.On<JsonElement>("Receive", payload => MessageReceived?.Invoke(payload) ?? Task.CompletedTask);
    connection.Reconnecting += exception =>
    {
      Reconnecting?.Invoke();
      return Task.CompletedTask;
    };
    connection.Reconnected += connectionId =>
    {
      Reconnected?.Invoke(connectionId);
      return Task.CompletedTask;
    };
    connection.Closed += exception => Closed?.Invoke(exception) ?? Task.CompletedTask;
  }

  public bool IsConnected => connection.State == HubConnectionState.Connected;
  public event Func<JsonElement, Task>? MessageReceived;
  public event Func<Exception?, Task>? Closed;
  public event Action? Reconnecting;
  public event Action<string?>? Reconnected;

  public Task StartAsync(CancellationToken cancellationToken = default) => connection.StartAsync(cancellationToken);
  public Task StopAsync(CancellationToken cancellationToken = default) => connection.StopAsync(cancellationToken);
  public Task<JsonElement> SendAsync(JsonElement envelope, CancellationToken cancellationToken = default) =>
    connection.InvokeAsync<JsonElement>("Send", envelope, cancellationToken);
  public Task<T> InvokeAsync<T>(string method, object?[] args, CancellationToken cancellationToken = default) =>
    connection.InvokeCoreAsync<T>(method, args, cancellationToken);
  public ValueTask DisposeAsync() => connection.DisposeAsync();

  /// <summary>Applies the credential header and the transport choice. Internal so that the options can be asserted in tests.</summary>
  internal static void Configure(HttpConnectionOptions http, AersAgentConnectionOptions options)
  {
    if (!string.IsNullOrWhiteSpace(options.ApiKey))
      http.Headers["X-Api-Key"] = options.ApiKey;
    if (options.WebSocketsOnly)
    {
      http.Transports = HttpTransportType.WebSockets;
      http.SkipNegotiation = true;
    }
  }
}
