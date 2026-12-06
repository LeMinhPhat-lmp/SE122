using System.Text.RegularExpressions;

namespace EvidenceReport;

/// <summary>Scans generated reports and raw logs for leaked API keys or registration keys.</summary>
public static partial class SecretScanner
{
  [GeneratedRegex(@"aers_[A-Za-z0-9_-]{8,}", RegexOptions.CultureInvariant)]
  private static partial Regex ApiKeyPattern();

  public static IReadOnlyList<string> ScanDirectory(string rootDir, string? registrationKey = null)
  {
    var findings = new List<string>();
    if (!Directory.Exists(rootDir))
      return findings;

    var key = string.IsNullOrWhiteSpace(registrationKey) ? null : registrationKey;
    foreach (var file in Directory.GetFiles(rootDir, "*", SearchOption.AllDirectories))
    {
      var text = File.ReadAllText(file);
      var relative = Path.GetRelativePath(rootDir, file).Replace('\\', '/');
      if (ApiKeyPattern().IsMatch(text))
        findings.Add($"{relative}: contains an API-key-like 'aers_' token");
      if (key is not null && text.Contains(key, StringComparison.Ordinal))
        findings.Add($"{relative}: contains the registration key");
    }

    return findings;
  }
}
