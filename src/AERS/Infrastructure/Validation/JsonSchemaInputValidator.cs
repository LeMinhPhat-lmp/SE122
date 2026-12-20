using System.Text.Json;
using System.Text.Json.Nodes;
using Application.DTOs.Result.Responses;
using Application.Interfaces.Validation;
using Application.Options;
using Application.Validation;
using Json.Schema;
using Microsoft.Extensions.Options;

namespace Infrastructure.Validation;

/// <summary>
/// Validates a task input against a capability input schema with JsonSchema.Net (Draft 2020-12, decision D-02).
/// Nothing is cached in Week 6. The 'format' keyword is an annotation only (not asserted), which is the library default.
/// </summary>
public sealed class JsonSchemaInputValidator(IOptions<SecurityOptions>? securityOptions = null) : IInputSchemaValidator
{
  private readonly int timeoutMs = securityOptions?.Value.SchemaValidationTimeoutMs ?? 2000;
  private static readonly EvaluationOptions Evaluation = new() { OutputFormat = OutputFormat.Hierarchical };

  static JsonSchemaInputValidator() =>
    AppContext.SetData("REGEX_DEFAULT_MATCH_TIMEOUT", TimeSpan.FromMilliseconds(2000));

  public IReadOnlyList<ErrorDetail> Validate(JsonElement schema, JsonElement instance)
  {
    var schemaSafetyErrors = JsonSchemaSafetyInspector.InspectSchema(schema);
    if (schemaSafetyErrors.Count > 0)
      return schemaSafetyErrors;
    var instanceSafetyErrors = JsonSchemaSafetyInspector.InspectInstance(instance);
    if (instanceSafetyErrors.Count > 0)
      return instanceSafetyErrors;

    var schemaText = schema.GetRawText();
    var instanceText = instance.GetRawText();
    var evaluation = Task.Run(() =>
    {
      JsonSchema jsonSchema;
      try
      {
        jsonSchema = JsonSchema.FromText(schemaText);
      }
      catch (Exception ex)
      {
        // The schema was meta-validated at registration; failing to build it now is a server problem, not bad input.
        throw new InvalidOperationException("The stored capability input schema cannot be built.", ex);
      }
      return jsonSchema.Evaluate(JsonNode.Parse(instanceText), Evaluation);
    });
    EvaluationResults results;
    try
    {
      results = evaluation.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs)).GetAwaiter().GetResult();
    }
    catch (TimeoutException)
    {
      _ = evaluation.ContinueWith(task => _ = task.Exception, CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
      return [new ErrorDetail(string.Empty, "schema validation timed out")];
    }
    if (results.IsValid)
      return [];

    var violations = new List<ErrorDetail>();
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
            violations.Add(new ErrorDetail(path, message));
      }

      for (var index = node.Details.Count - 1; index >= 0; index--)
        pending.Push(node.Details[index]);
    }

    // Defensive: an invalid result without any message still has to be reported as invalid.
    if (violations.Count == 0)
      violations.Add(new ErrorDetail(string.Empty, "The input does not match the schema."));

    return violations;
  }
}
