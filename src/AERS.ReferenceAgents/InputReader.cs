using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace AERS.ReferenceAgents;

internal static class InputReader
{
  public static bool TryGetString(JsonElement input, string name, [NotNullWhen(true)] out string? value)
  {
    value = OptionalString(input, name);
    return value is not null;
  }

  public static string? OptionalString(JsonElement input, string name)
  {
    if (input.ValueKind != JsonValueKind.Object
        || !input.TryGetProperty(name, out var element)
        || element.ValueKind != JsonValueKind.String)
      return null;
    var value = element.GetString();
    return string.IsNullOrWhiteSpace(value) ? null : value;
  }

  public static int? OptionalInt(JsonElement input, string name)
  {
    if (input.ValueKind == JsonValueKind.Object
        && input.TryGetProperty(name, out var element)
        && element.ValueKind == JsonValueKind.Number
        && element.TryGetInt32(out var value))
      return value;
    return null;
  }

  /// <summary>Non-blank string items of the array property, or null when the property is missing or empty.</summary>
  public static IReadOnlyList<string>? StringList(JsonElement input, string name)
  {
    if (input.ValueKind != JsonValueKind.Object
        || !input.TryGetProperty(name, out var element)
        || element.ValueKind != JsonValueKind.Array)
      return null;
    var items = new List<string>();
    foreach (var item in element.EnumerateArray())
    {
      var text = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
      if (!string.IsNullOrWhiteSpace(text))
        items.Add(text);
    }

    return items.Count == 0 ? null : items;
  }
}
