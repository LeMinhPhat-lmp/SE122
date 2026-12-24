using System.Text.RegularExpressions;

namespace Application.Logging;

public static partial class CorrelationIdNormalizer
{
  [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$", RegexOptions.CultureInvariant)]
  private static partial Regex ValidCorrelationId();

  public static string Normalize(string? value, params string?[] credentialValues)
  {
    if (value is not null
      && ValidCorrelationId().IsMatch(value)
      && !value.StartsWith("aers_", StringComparison.OrdinalIgnoreCase)
      && !credentialValues.Contains(value, StringComparer.Ordinal))
      return value;

    return Guid.NewGuid().ToString("N");
  }
}
