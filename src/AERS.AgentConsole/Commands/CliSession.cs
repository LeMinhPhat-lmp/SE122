using System.Text.Json;
using AERS.AgentClient;
using AERS.AgentConsole.Cli;

namespace AERS.AgentConsole.Commands;

/// <summary>Raised when the server cannot be reached; the console maps it to exit code 3.</summary>
internal sealed class ServerUnreachableException(string message, Exception inner) : Exception(message, inner);

/// <summary>
/// The identity used by the commands that are not an agent of their own (call, discover, watch, inspect). Resolution order:
/// an API key from the configuration, a stored credential selected with --agent-key, or a CLI agent registered (and then
/// resumed) in the configured domain.
/// </summary>
internal sealed class CliSession : IDisposable
{
  public static readonly JsonSerializerOptions OutputJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

  private readonly bool ownsHttp;

  private CliSession(HttpClient http, AersClient client, string apiKey, Guid? agentId, bool ownsHttp = true)
  {
    Http = http;
    Client = client;
    ApiKey = apiKey;
    AgentId = agentId;
    this.ownsHttp = ownsHttp;
  }

  public HttpClient Http { get; }
  public AersClient Client { get; }
  public string ApiKey { get; }
  public Guid? AgentId { get; }

  public static async Task<CliSession> OpenAsync(
    ConsoleSettings settings,
    ConsoleArguments arguments,
    CancellationToken cancellationToken,
    HttpClient? httpClient = null,
    ICredentialStore? credentialStore = null)
  {
    var ownsHttp = httpClient is null;
    var http = httpClient ?? new HttpClient { BaseAddress = settings.BaseUrl };
    var clientOptions = new AersClientOptions { BaseUrl = settings.BaseUrl };
    var store = credentialStore ?? new FileCredentialStore();

    if (arguments.Get("agent-key") is { } agentKey)
    {
      var stored = await store.LoadAsync(agentKey, cancellationToken);
      if (stored is not null)
      {
        clientOptions.ApiKey = stored.ApiKey;
        return new CliSession(http, new AersClient(http, clientOptions), stored.ApiKey, stored.AgentId, ownsHttp);
      }

      if (settings.ApiKey is null)
        throw new ArgumentException($"No stored credential for agent key '{agentKey}' in ./.aers-agents.");
    }

    if (settings.ApiKey is { } configuredKey)
    {
      clientOptions.ApiKey = configuredKey;
      return new CliSession(http, new AersClient(http, clientOptions), configuredKey, null, ownsHttp);
    }

    var client = new AersClient(http, clientOptions);
    var schema = JsonSerializer.SerializeToElement(new { type = "object" });
    var card = new AgentCardSubmission(
      "aers CLI",
      settings.Domain,
      "Command line client of AERS.",
      null,
      [new Capability("cli-caller", "Placeholder capability of the command line client.", schema, schema)]);
    var registration = await client.RegisterOrResumeAsync(
      card, settings.RequireRegistrationKey(), store, $"aers-cli:{settings.Domain}", cancellationToken);
    return new CliSession(http, client, registration.ApiKey, registration.AgentId, ownsHttp);
  }

  public void Dispose()
  {
    if (ownsHttp)
      Http.Dispose();
  }
}
