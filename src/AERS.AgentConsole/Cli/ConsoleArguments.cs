using System.Globalization;

namespace AERS.AgentConsole.Cli;

/// <summary>Option parser: positional words plus <c>--name value</c> options and boolean flags.</summary>
internal sealed class ConsoleArguments
{
  private static readonly HashSet<string> BooleanFlags = new(StringComparer.OrdinalIgnoreCase)
  {
    "json",
    "no-color",
    "verbose",
    "online-only",
    "all",
    "async",
    "deregister-on-stop",
    "answer-after-reconnect",
    "follow",
    "help"
  };

  private readonly Dictionary<string, string> options = new(StringComparer.OrdinalIgnoreCase);

  private ConsoleArguments(IReadOnlyList<string> positional) => Positional = positional;

  public IReadOnlyList<string> Positional { get; }

  public string Command => Positional.Count > 0 ? Positional[0].ToLowerInvariant() : string.Empty;

  public IReadOnlyList<string> SubArguments => Positional.Count > 1 ? Positional.Skip(1).ToArray() : [];

  public static ConsoleArguments Parse(string[] args)
  {
    var positional = new List<string>();
    var parsed = new ConsoleArguments(positional);
    for (var index = 0; index < args.Length; index++)
    {
      var argument = args[index];
      if (argument is "-h")
      {
        parsed.options["help"] = "true";
        continue;
      }

      if (!argument.StartsWith("--", StringComparison.Ordinal))
      {
        positional.Add(argument);
        continue;
      }

      var name = argument[2..];
      if (name.Length == 0)
        throw new ArgumentException("Option names cannot be empty.");
      if (BooleanFlags.Contains(name))
      {
        parsed.options[name] = "true";
        continue;
      }

      if (++index >= args.Length || args[index].StartsWith("--", StringComparison.Ordinal))
        throw new ArgumentException($"Option '--{name}' requires a value.");
      parsed.options[name] = args[index];
    }

    return parsed;
  }

  public string? Get(string name) => options.TryGetValue(name, out var value) ? value : null;

  public bool Has(string name) => options.ContainsKey(name);

  public int GetInt(string name, int defaultValue) =>
    Get(name) is not { } value ? defaultValue
    : int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed
    : throw new ArgumentException($"'--{name}' must be an integer.");

  public double GetDouble(string name, double defaultValue) =>
    Get(name) is not { } value ? defaultValue
    : double.TryParse(value, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed) ? parsed
    : throw new ArgumentException($"'--{name}' must be a number.");

  /// <summary>Throws when an option other than the allowed ones was given.</summary>
  public void RequireOnly(params string[] allowed)
  {
    var unknown = options.Keys.FirstOrDefault(key => !allowed.Contains(key, StringComparer.OrdinalIgnoreCase));
    if (unknown is not null)
      throw new ArgumentException($"Unknown option '--{unknown}'.");
  }
}
