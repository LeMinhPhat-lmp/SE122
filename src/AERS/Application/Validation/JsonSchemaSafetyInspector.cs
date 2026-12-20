using System.Text.Json;
using Application.DTOs.Result.Responses;

namespace Application.Validation;

public static class JsonSchemaSafetyInspector
{
  public const int MaxSchemaDepth = 32;
  public const int MaxInstanceDepth = 64;
  public const int MaxPatternLength = 256;

  public static IReadOnlyList<ErrorDetail> InspectSchema(JsonElement schema)
  {
    var errors = new List<ErrorDetail>();
    var pending = new Stack<(JsonElement Element, string Path, int Depth)>();
    pending.Push((schema, string.Empty, 0));

    while (pending.TryPop(out var current))
    {
      if (current.Depth > MaxSchemaDepth)
      {
        errors.Add(new ErrorDetail(current.Path, $"Schema nesting must not exceed {MaxSchemaDepth}."));
        return errors;
      }

      if (current.Element.ValueKind == JsonValueKind.Object)
      {
        foreach (var property in current.Element.EnumerateObject())
        {
          var path = $"{current.Path}/{Escape(property.Name)}";
          if ((property.NameEquals("$ref") || property.NameEquals("$dynamicRef"))
            && property.Value.ValueKind == JsonValueKind.String
            && property.Value.GetString() is { } reference
            && !reference.StartsWith('#'))
            errors.Add(new ErrorDetail(path, "Only local JSON Schema references are allowed."));

          if (property.NameEquals("pattern")
            && property.Value.ValueKind == JsonValueKind.String
            && property.Value.GetString() is { } pattern
            && pattern.Length > MaxPatternLength)
            errors.Add(new ErrorDetail(path, $"Regular expression patterns must not exceed {MaxPatternLength} characters."));

          if (property.NameEquals("patternProperties") && property.Value.ValueKind == JsonValueKind.Object)
            foreach (var patternProperty in property.Value.EnumerateObject())
              if (patternProperty.Name.Length > MaxPatternLength)
                errors.Add(new ErrorDetail($"{path}/{Escape(patternProperty.Name)}", $"Regular expression patterns must not exceed {MaxPatternLength} characters."));

          pending.Push((property.Value, path, current.Depth + 1));
        }
      }
      else if (current.Element.ValueKind == JsonValueKind.Array)
      {
        var index = 0;
        foreach (var item in current.Element.EnumerateArray())
          pending.Push((item, $"{current.Path}/{index++}", current.Depth + 1));
      }
    }

    return errors;
  }

  public static IReadOnlyList<ErrorDetail> InspectInstance(JsonElement instance)
  {
    var pending = new Stack<(JsonElement Element, string Path, int Depth)>();
    pending.Push((instance, string.Empty, 0));
    while (pending.TryPop(out var current))
    {
      if (current.Depth > MaxInstanceDepth)
        return [new ErrorDetail(current.Path, $"Input/output nesting must not exceed {MaxInstanceDepth}.")];

      if (current.Element.ValueKind == JsonValueKind.Object)
      {
        foreach (var property in current.Element.EnumerateObject())
          pending.Push((property.Value, $"{current.Path}/{Escape(property.Name)}", current.Depth + 1));
      }
      else if (current.Element.ValueKind == JsonValueKind.Array)
      {
        var index = 0;
        foreach (var item in current.Element.EnumerateArray())
          pending.Push((item, $"{current.Path}/{index++}", current.Depth + 1));
      }
    }

    return [];
  }

  private static string Escape(string value) => value.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
}
