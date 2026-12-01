using System.Text.Json;
using AERS.AgentClient;

namespace AERS.ReferenceAgents;

internal static class ReferenceResources
{
  private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

  public static T ReadFixture<T>(string name)
  {
    using var stream = Open($"AERS.ReferenceAgents.Fixtures.{name}.json");
    return JsonSerializer.Deserialize<T>(stream, Options)
      ?? throw new InvalidOperationException($"Fixture '{name}' is empty.");
  }

  public static AgentCardSubmission ReadCard(string key)
  {
    using var stream = Open($"AERS.ReferenceAgents.Cards.{key}.agent-card.json");
    var file = JsonSerializer.Deserialize<CardFile>(stream, Options)
      ?? throw new InvalidOperationException($"Card '{key}' is empty.");
    return file.AgentCard;
  }

  private static Stream Open(string resourceName) =>
    typeof(ReferenceResources).Assembly.GetManifestResourceStream(resourceName)
      ?? throw new InvalidOperationException($"Embedded resource '{resourceName}' was not found.");

  internal sealed record CardFile(AgentCardSubmission AgentCard);
}
