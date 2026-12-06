using System.Text.Json;
using AERS.AgentClient;

namespace AERS.AgentConsole;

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

  private CliSession(HttpClient http, AersClient client, string apiKey, Guid? agentId)
  {
    Http = http;
    Client = client;
    ApiKey = apiKey;
    AgentId = agentId;
  }

  public HttpClient Http { get; }
  public AersClient Client { get; }
  public string ApiKey { get; }
  public Guid? AgentId { get; }

  public static async Task<CliSession> OpenAsync(ConsoleSettings settings, ConsoleArguments arguments, CancellationToken cancellationToken)
  {
    var http = new HttpClient { BaseAddress = settings.BaseUrl };
    var clientOptions = new AersClientOptions { BaseUrl = settings.BaseUrl };
    if (settings.ApiKey is { } configuredKey)
    {
      clientOptions.ApiKey = configuredKey;
      return new CliSession(http, new AersClient(http, clientOptions), configuredKey, null);
    }

    if (arguments.Get("agent-key") is { } agentKey)
    {
      var stored = await new FileCredentialStore().LoadAsync(agentKey, cancellationToken)
        ?? throw new ArgumentException($"No stored credential for agent key '{agentKey}' in ./.aers-agents.");
      clientOptions.ApiKey = stored.ApiKey;
      return new CliSession(http, new AersClient(http, clientOptions), stored.ApiKey, stored.AgentId);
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
      card, settings.RequireRegistrationKey(), new FileCredentialStore(), $"aers-cli:{settings.Domain}", cancellationToken);
    return new CliSession(http, client, registration.ApiKey, registration.AgentId);
  }

  public void Dispose() => Http.Dispose();
}
