using System.Text;
using AERS.AgentConsole.Demo;

namespace AERS.AgentConsole.Cli;

/// <summary>Entry point of the <c>aers</c> tool. This build ships <c>demo recursive</c>; the other commands of contract A80 belong to T-04/T-05.</summary>
internal static class ConsoleApp
{
  private const string Usage = """
    usage: aers demo recursive [--base-url URL] [--registration-key KEY] [--act 1..5|all] [--domain NAME] [--max-wait SECONDS] [--json] [--no-color]
    exit codes: 0 success, 1 an act failed, 2 usage/configuration/server profile error, 3 server unreachable or authentication failure
    """;

  private static readonly string[] PlannedCommands = ["run", "discover", "call", "watch", "inspect", "scenario"];

  public static async Task<int> RunAsync(string[] args)
  {
    Console.OutputEncoding = new UTF8Encoding(false);
    using var cancellation = new CancellationTokenSource();
    ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
    {
      eventArgs.Cancel = true;
      cancellation.Cancel();
    };
    Console.CancelKeyPress += onCancel;
    try
    {
      var arguments = ConsoleArguments.Parse(args);
      var words = arguments.Positional;
      if (words.Count == 2 && words[0] == "demo" && words[1] == "recursive")
        return await RecursiveDemoCommand.RunAsync(arguments, cancellation.Token);
      if (words.Count > 0 && PlannedCommands.Contains(words[0], StringComparer.Ordinal))
        throw new ArgumentException($"The command '{words[0]}' is not part of this build (planned in T-04/T-05).");
      throw new ArgumentException("Unknown or missing command.");
    }
    catch (ArgumentException ex)
    {
      Console.Error.WriteLine(ex.Message);
      Console.Error.WriteLine(Usage);
      return ExitCodes.Usage;
    }
    catch (OperationCanceledException)
    {
      Console.Error.WriteLine("Cancelled.");
      return ExitCodes.Failed;
    }
    finally
    {
      Console.CancelKeyPress -= onCancel;
    }
  }
}
