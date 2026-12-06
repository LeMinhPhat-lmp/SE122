namespace AERS.AgentConsole;

/// <summary>Plain argument parser: <c>aers &lt;command&gt; [positional...] [--option value] [--flag]</c>.</summary>
internal sealed class ConsoleArguments
{
  private static readonly HashSet<string> Flags = new(StringComparer.OrdinalIgnoreCase)
  {
    "verbose", "online-only", "json", "all", "async", "deregister-on-stop", "answer-after-reconnect", "follow"
  };

  private readonly Dictionary<string, string> options = new(StringComparer.OrdinalIgnoreCase);
  private readonly List<string> positional = [];

  private ConsoleArguments(string command) => Command = command;

  public string Command { get; }

  public IReadOnlyList<string> Positional => positional;

  public static ConsoleArguments Parse(string[] args)
  {
    if (args.Length == 0)
      throw new ArgumentException("A command is required.");

    var result = new ConsoleArguments(args[0].ToLowerInvariant());
    for (var index = 1; index < args.Length; index++)
    {
      var argument = args[index];
      if (!argument.StartsWith("--", StringComparison.Ordinal))
      {
        result.positional.Add(argument);
        continue;
      }

      var name = argument[2..];
      if (name.Length == 0)
        throw new ArgumentException("Option names cannot be empty.");
      if (Flags.Contains(name))
      {
        result.options[name] = "true";
        continue;
      }

      if (++index >= args.Length)
        throw new ArgumentException($"Option '--{name}' requires a value.");
      result.options[name] = args[index];
    }

    return result;
  }

  public string? Get(string name) => options.TryGetValue(name, out var value) ? value : null;

  public bool Has(string name) => options.ContainsKey(name);

  public int GetInt(string name, int defaultValue) =>
    Get(name) is not { } value ? defaultValue
    : int.TryParse(value, out var parsed) ? parsed
    : throw new ArgumentException($"'--{name}' must be an integer.");

  public double GetDouble(string name, double defaultValue) =>
    Get(name) is not { } value ? defaultValue
    : double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed
    : throw new ArgumentException($"'--{name}' must be a number.");
}
