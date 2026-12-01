namespace AERS.AgentConsole.Cli;

/// <summary>Minimal option parser: positional words followed by <c>--name value</c> options and the boolean flags below.</summary>
internal sealed class ConsoleArguments
{
  private static readonly HashSet<string> BooleanFlags = new(StringComparer.OrdinalIgnoreCase) { "json", "no-color" };

  private readonly Dictionary<string, string> options = new(StringComparer.OrdinalIgnoreCase);

  private ConsoleArguments(IReadOnlyList<string> positional) => Positional = positional;

  public IReadOnlyList<string> Positional { get; }

  public static ConsoleArguments Parse(string[] args)
  {
    var positional = new List<string>();
    var parsed = new ConsoleArguments(positional);
    for (var index = 0; index < args.Length; index++)
    {
      var argument = args[index];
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

  /// <summary>Throws when an option other than the allowed ones was given.</summary>
  public void RequireOnly(params string[] allowed)
  {
    var unknown = options.Keys.FirstOrDefault(key => !allowed.Contains(key, StringComparer.OrdinalIgnoreCase));
    if (unknown is not null)
      throw new ArgumentException($"Unknown option '--{unknown}'.");
  }
}
