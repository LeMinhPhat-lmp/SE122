using System.Net.Http.Json;
using System.Text.Json;

namespace AERS.UnitTests;

public sealed record RegisteredAgent(Guid AgentId, string ApiKey);

/// <summary>
/// Valid AgentCardSubmission bodies (decision A70). Registration needs at least one capability; a card with an empty
/// capabilities array is rejected with 400 VALIDATION_ERROR, which was the cause of the red Week 7-9 fixtures.
/// </summary>
public static class TestAgents
{
  public const string DefaultCapability = "probe";

  public static object Capability(string name, object? inputSchema = null, object? outputSchema = null) => new
  {
    name,
    description = "Integration capability.",
    inputSchema = inputSchema ?? new { type = "object" },
    outputSchema = outputSchema ?? new { type = "object" }
  };

  /// <summary>Registers an agent with one capability per name (or the default capability when no name is given). Schemas are {"type":"object"}.</summary>
  public static Task<RegisteredAgent> RegisterAsync(HttpClient client, string name, string domain, params string[] capabilityNames) =>
    RegisterWithAsync(client, name, domain,
      (capabilityNames.Length == 0 ? new[] { DefaultCapability } : capabilityNames).Select(capability => Capability(capability)).ToArray());

  /// <summary>Registers an agent with explicit capability objects. An empty list is replaced by the default capability.</summary>
  public static async Task<RegisteredAgent> RegisterWithAsync(HttpClient client, string name, string domain, params object[] capabilities)
  {
    using var request = new HttpRequestMessage(HttpMethod.Post, "agents/register")
    {
      Content = JsonContent.Create(new
      {
        agentCard = new
        {
          name,
          domain,
          description = "Integration test agent.",
          ownerRef = (string?)null,
          capabilities = capabilities.Length == 0 ? new[] { Capability(DefaultCapability) } : capabilities
        }
      })
    };
    request.Headers.Add("X-Registration-Key", AersTestFactory.RegistrationKey);
    using var response = await client.SendAsync(request);
    var body = await response.Content.ReadAsStringAsync();
    if (!response.IsSuccessStatusCode)
      throw new InvalidOperationException($"Registration failed with {(int)response.StatusCode}: {body}");

    using var document = JsonDocument.Parse(body);
    return new RegisteredAgent(
      document.RootElement.GetProperty("agentId").GetGuid(),
      document.RootElement.GetProperty("apiKey").GetString()!);
  }

  public static string UniqueDomain() => $"it{Guid.NewGuid():N}"[..20];
}
