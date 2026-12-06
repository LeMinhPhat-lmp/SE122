using AERS.AgentClient;
using AERS.AgentConsole.Cli;

namespace AERS.AgentConsole.Demo;

/// <summary><c>aers demo recursive [--base-url … --registration-key … --act 1..5|all --domain d --max-wait s --json --no-color]</c>.</summary>
internal static class RecursiveDemoCommand
{
  public static async Task<int> RunAsync(ConsoleArguments arguments, CancellationToken cancellationToken)
  {
    arguments.RequireOnly("base-url", "url", "registration-key", "act", "domain", "max-wait", "json", "no-color");
    var settings = ConsoleSettings.Resolve(arguments);
    var registrationKey = settings.RequireRegistrationKey();
    var options = new DemoOptions(
      DemoOptions.ParseActs(arguments.Get("act")),
      arguments.Get("domain") ?? DemoOptions.DefaultDomain,
      arguments.Has("json"),
      arguments.Has("no-color") || Console.IsOutputRedirected || Environment.GetEnvironmentVariable("NO_COLOR") is not null);
    var maxWait = arguments.Get("max-wait") is { } text
      ? double.TryParse(text, out var seconds) && seconds > 0 ? TimeSpan.FromSeconds(seconds) : throw new ArgumentException("'--max-wait' must be a positive number of seconds.")
      : TimeSpan.FromSeconds(25);
    var environment = new DemoEnvironment { BaseUrl = settings.BaseUrl, RegistrationKey = registrationKey, MaxWait = maxWait };

    Action<string> write = options.Json ? _ => { } : Console.WriteLine;
    write($"AERS recursive demo against {settings.BaseUrl} (domain '{options.Domain}')");
    try
    {
      var report = await new RecursiveDemoRunner(environment, options, write).RunAsync(cancellationToken);
      if (options.Json)
        Console.WriteLine(DemoRenderer.Json(report));
      else
        foreach (var line in DemoRenderer.VerdictLines(report, !options.NoColor))
          Console.WriteLine(line);
      return report.ExitCode == 0 ? ExitCodes.Success : ExitCodes.Failed;
    }
    catch (ProfileMismatchException ex)
    {
      Console.Error.WriteLine(ex.Message);
      return ExitCodes.Usage;
    }
    catch (AersApiException ex) when (ex.StatusCode is 401 or 403)
    {
      Console.Error.WriteLine($"Authentication failed: {ex.Code}. Check the registration key.");
      return ExitCodes.Unreachable;
    }
    catch (HttpRequestException ex)
    {
      Console.Error.WriteLine($"The server is unreachable: {ex.Message}");
      return ExitCodes.Unreachable;
    }
  }

  public static Task<DemoReport> RunInProcessAsync(DemoEnvironment environment, DemoOptions options, CancellationToken cancellationToken) =>
    new RecursiveDemoRunner(environment, options, _ => { }).RunAsync(cancellationToken);
}
