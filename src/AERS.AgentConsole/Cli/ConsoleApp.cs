using System.Text;
using System.Reflection;
using AERS.AgentClient;
using AERS.AgentConsole.Commands;
using AERS.AgentConsole.Demo;

namespace AERS.AgentConsole.Cli;

/// <summary>Entry point and command dispatch of the <c>aers</c> console tool (contract A80).</summary>
internal static class ConsoleApp
{
  internal const string Usage = """
    usage:
      aers run <agent|file.json> [--name NAME] [--domain DOMAIN] [--agent-key KEY] [--capability-behavior SPEC] [--deregister-on-stop] [--verbose]
      aers discover [--domain DOMAIN] [--capability CAP] [--online-only] [--limit N] [--all] [--json] [--agent-key KEY]
      aers call --capability CAP [--target ID] [--input JSON | --input-file FILE] [--wait SECONDS] [--async] [--parent ID] [--agent-key KEY]
      aers watch <taskId> [--timeout SECONDS] [--agent-key KEY]
      aers inspect <taskId> [--follow] [--agent-key KEY]
      aers scenario <name|list|all|multi> [--agents N] [--tasks N] [--instances N]
      aers demo recursive [--base-url URL] [--registration-key KEY] [--act 1..5|all] [--domain NAME] [--max-wait SECONDS] [--json] [--no-color]
    common options: --base-url URL (alias --url), --registration-key KEY, --api-key KEY
    exit codes: 0 success/PASS, 1 task failed or scenario FAIL, 2 usage/config error, 3 server unreachable or auth failure
    """;

  public static async Task<int> RunAsync(string[] args, TextWriter? stdout = null, TextWriter? stderr = null)
  {
    var outWriter = stdout ?? Console.Out;
    var errWriter = stderr ?? Console.Error;
    if (stdout is null)
      Console.OutputEncoding = new UTF8Encoding(false);

    if (args is ["--version"])
    {
      var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
      outWriter.WriteLine(version ?? throw new InvalidOperationException("The assembly informational version is missing."));
      return ExitCodes.Success;
    }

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
      if (arguments.Has("help") || (arguments.Positional.Count == 1 && arguments.Command == "help"))
      {
        outWriter.WriteLine(Usage);
        return ExitCodes.Success;
      }

      if (arguments.Positional.Count == 0)
        throw new ArgumentException("A command is required.");

      return arguments.Command switch
      {
        "run" => await RunCommand.RunAsync(arguments, ConsoleSettings.Resolve(arguments), cancellation.Token, output: outWriter),
        "discover" => await DiscoverCommand.RunAsync(arguments, ConsoleSettings.Resolve(arguments), cancellation.Token, output: outWriter),
        "call" => await CallCommand.RunAsync(arguments, ConsoleSettings.Resolve(arguments), cancellation.Token),
        "watch" => await TaskCommands.WatchAsync(arguments, ConsoleSettings.Resolve(arguments), cancellation.Token),
        "inspect" => await TaskCommands.InspectAsync(arguments, ConsoleSettings.Resolve(arguments), cancellation.Token),
        "scenario" => await ScenarioCommand.RunAsync(arguments, outWriter, cancellation.Token),
        "demo" when arguments.SubArguments.Count == 1 && string.Equals(arguments.SubArguments[0], "recursive", StringComparison.OrdinalIgnoreCase) =>
          await RecursiveDemoCommand.RunAsync(arguments, cancellation.Token),
        "demo" => throw new ArgumentException("Usage: demo recursive [--base-url URL] [--registration-key KEY] [--act 1..5|all] [--domain NAME] [--max-wait SECONDS] [--json] [--no-color]"),
        _ => throw new ArgumentException($"Unknown command '{arguments.Command}'.")
      };
    }
    catch (Exception ex) when (ex is ArgumentException or ServerUnreachableException or HttpRequestException or AersApiException or OperationCanceledException)
    {
      return MapException(ex, errWriter);
    }
    finally
    {
      Console.CancelKeyPress -= onCancel;
    }
  }

  internal static int MapException(Exception ex, TextWriter errWriter)
  {
    switch (ex)
    {
      case ArgumentException:
        errWriter.WriteLine(ex.Message);
        errWriter.WriteLine(Usage);
        return ExitCodes.Usage;
      case ServerUnreachableException:
        errWriter.WriteLine(ex.Message);
        return ExitCodes.Unreachable;
      case HttpRequestException:
        errWriter.WriteLine($"The server is unreachable: {ex.Message}");
        return ExitCodes.Unreachable;
      case AersApiException api when api.StatusCode is 401 or 403:
        errWriter.WriteLine($"Authentication failed ({api.StatusCode}): {api.Code}.");
        return ExitCodes.Unreachable;
      case AersApiException api:
        errWriter.WriteLine($"Server error ({api.StatusCode}): {api.Code} - {api.Message}");
        return ExitCodes.Failed;
      case OperationCanceledException:
        errWriter.WriteLine("Cancelled.");
        return ExitCodes.Failed;
      default:
        errWriter.WriteLine(ex.Message);
        return ExitCodes.Failed;
    }
  }
}
