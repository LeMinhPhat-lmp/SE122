using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;

namespace AERS.AgentClient.Hosting;

/// <summary>One violation of a JSON Schema: the JSON Pointer of the offending value and a message.</summary>
public sealed record SchemaViolation(string Path, string Message);

/// <summary>
/// Validates an instance against a JSON Schema (Draft 2020-12) with JsonSchema.Net. Agents use it to check an incoming
/// input against their own capability schema before the handler runs; scenarios use it to check outputs against the card.
/// </summary>
public sealed class InputSchemaValidator
{
  private static readonly EvaluationOptions Evaluation = new() { OutputFormat = OutputFormat.Hierarchical };

  private readonly JsonSchema schema;

  public InputSchemaValidator(JsonElement schema)
  {
    this.schema = JsonSchema.FromText(schema.GetRawText());
  }

  public IReadOnlyList<SchemaViolation> Validate(JsonElement instance)
  {
    var results = schema.Evaluate(JsonNode.Parse(instance.GetRawText()), Evaluation);
    if (results.IsValid)
      return [];

    var violations = new List<SchemaViolation>();
    var seen = new HashSet<(string Path, string Message)>();
    var pending = new Stack<EvaluationResults>(results.Details.Reverse());
    pending.Push(results);
    while (pending.TryPop(out var node))
    {
      if (node.Errors is not null)
      {
        var path = node.InstanceLocation.ToString();
        foreach (var message in node.Errors.Values)
          if (seen.Add((path, message)))
            violations.Add(new SchemaViolation(path, message));
      }

      for (var index = node.Details.Count - 1; index >= 0; index--)
        pending.Push(node.Details[index]);
    }

    if (violations.Count == 0)
      violations.Add(new SchemaViolation(string.Empty, "The value does not match the schema."));
    return violations;
  }
}
