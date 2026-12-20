namespace Application.Options;

public static class AuthOptionsValidator
{
  private static readonly HashSet<string> PlaceholderKeys = new(StringComparer.OrdinalIgnoreCase)
  {
    "change-me",
    "dev-registration-key-change-me",
    "integration-registration-key"
  };

  public static bool IsValidOutsideDevelopment(IEnumerable<string> registrationKeys)
  {
    var keys = registrationKeys.ToArray();
    return keys.Length > 0
      && keys.All(key => !string.IsNullOrWhiteSpace(key) && key.Trim().Length >= 32 && !PlaceholderKeys.Contains(key.Trim()));
  }
}
