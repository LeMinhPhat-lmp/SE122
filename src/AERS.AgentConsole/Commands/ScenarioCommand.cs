using AERS.AgentConsole.Cli;
using AERS.DummyAgent.Core.Chaos;
using AERS.DummyAgent.Core.Scenarios;

namespace AERS.AgentConsole.Commands;

/// <summary><c>aers scenario &lt;name|list|all|multi&gt; [--agents n] [--tasks n] [--instances n]</c>.</summary>
internal static class ScenarioCommand
{
  public static async Task<int> RunAsync(ConsoleArguments arguments, TextWriter output, CancellationToken cancellationToken)
  {
    arguments.RequireOnly("base-url", "url", "registration-key", "agents", "tasks", "instances");
    if (arguments.SubArguments.Count != 1)
      throw new ArgumentException("Usage: scenario <name|list|all|multi> [--agents n] [--tasks n] [--instances n]");

    var target = arguments.SubArguments[0];
    if (string.Equals(target, "list", StringComparison.OrdinalIgnoreCase))
    {
      using var unusedHttp = new HttpClient();
      var listContext = new ScenarioContext
      {
        BaseUrl = new Uri("http://localhost:8080/"),
        RegistrationKey = string.Empty,
        Http = unusedHttp,
        Log = output.WriteLine
      };
      return await ScenarioCli.RunAsync(["list"], listContext, output, cancellationToken);
    }

    var settings = ConsoleSettings.Resolve(arguments);
    var registrationKey = settings.RequireRegistrationKey();
    using var http = new HttpClient { BaseAddress = settings.BaseUrl };
    var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var key in new[] { "agents", "tasks", "instances" })
      if (arguments.Get(key) is { } value)
        parameters[key] = value;

    var composeOptions = DockerComposeChaosOptions.FromEnvironment();
    var auditProbe = await DockerComposeAuditProbe.TryCreateAsync(composeOptions, cancellationToken);
    var context = new ScenarioContext
    {
      BaseUrl = settings.BaseUrl,
      RegistrationKey = registrationKey,
      Http = http,
      Log = output.WriteLine,
      Chaos = new DockerComposeChaos(composeOptions),
      AuditProbe = auditProbe,
      Parameters = parameters
    };
    return await ScenarioCli.RunAsync([target], context, output, cancellationToken);
  }
}
