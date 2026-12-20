using System.Text.Json;
using System.Text.Json.Nodes;
using Application.Interfaces.Validation;
using Application.Options;
using Json.Schema;
using Microsoft.Extensions.Options;

namespace Infrastructure.Validation;

/// <summary>Validates schemas against the Draft 2020-12 metaschema using JsonSchema.Net (decision D-02).</summary>
public sealed class JsonSchemaMetaValidator(IOptions<SecurityOptions>? securityOptions = null) : ISchemaMetaValidator
{
  private readonly int timeoutMs = securityOptions?.Value.SchemaValidationTimeoutMs ?? 2000;

  static JsonSchemaMetaValidator() =>
    AppContext.SetData("REGEX_DEFAULT_MATCH_TIMEOUT", TimeSpan.FromMilliseconds(2000));

  public bool IsValidDraft202012Schema(JsonElement schema)
  {
    if (schema.ValueKind != JsonValueKind.Object)
      return false;

    var schemaText = schema.GetRawText();
    var evaluation = Task.Run(() =>
    {
      var node = JsonNode.Parse(schemaText);
      return MetaSchemas.Draft202012.Evaluate(node).IsValid;
    });
    try
    {
      return evaluation.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs)).GetAwaiter().GetResult();
    }
    catch (TimeoutException)
    {
      _ = evaluation.ContinueWith(task => _ = task.Exception, CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
      return false;
    }
  }
}
