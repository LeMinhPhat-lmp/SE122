using System.Net;
using System.Reflection;
using System.Text;
using AERS.AgentClient;
using AERS.AgentConsole.Cli;
using AERS.AgentConsole.Commands;
using AERS.DummyAgent.Core.Scenarios;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AERS.UnitTests.Console;

public sealed class AgentConsoleCliTests
{
  [Fact]
  public void ConsoleSettings_AcceptsBaseUrlAndUrlAlias_AndOptionalKeys()
  {
    var config = new ConfigurationBuilder()
      .AddInMemoryCollection(new Dictionary<string, string?>
      {
        ["AERS:BaseUrl"] = "http://from-config:8080",
        ["AERS:ApiKey"] = "aers_cfg_key"
      })
      .Build();

    var fromBaseUrl = ConsoleSettings.Resolve(ConsoleArguments.Parse(["discover", "--base-url", "http://flag-one:9000"]), config);
    Assert.Equal(new Uri("http://flag-one:9000/"), fromBaseUrl.BaseUrl);
    Assert.Null(fromBaseUrl.RegistrationKey);
    Assert.Equal("aers_cfg_key", fromBaseUrl.ApiKey);
    Assert.Equal("jobhunt", fromBaseUrl.Domain);

    var fromUrlAlias = ConsoleSettings.Resolve(ConsoleArguments.Parse(["discover", "--url", "http://flag-two:9001", "--domain", "custom"]), config);
    Assert.Equal(new Uri("http://flag-two:9001/"), fromUrlAlias.BaseUrl);
    Assert.Equal("custom", fromUrlAlias.Domain);

    Assert.Throws<ArgumentException>(() => fromBaseUrl.RequireRegistrationKey());
    Assert.Equal("aers_cfg_key", fromBaseUrl.RequireApiKey());
  }

  [Fact]
  public async Task DiscoverCommand_WorksWithOnlyAnApiKey()
  {
    var handler = new StubDiscoverHandler();
    using var http = new HttpClient(handler) { BaseAddress = new Uri("http://aers.test/") };
    var arguments = ConsoleArguments.Parse(["discover", "--base-url", "http://aers.test", "--api-key", "aers_only_api_key", "--online-only"]);
    var settings = ConsoleSettings.Resolve(arguments, new ConfigurationBuilder().Build());
    using var output = new StringWriter();

    var exit = await DiscoverCommand.RunAsync(arguments, settings, CancellationToken.None, http, output);

    Assert.Equal(ExitCodes.Success, exit);
    Assert.Equal("aers_only_api_key", handler.SeenApiKey);
    Assert.Contains("Company Research", output.ToString(), StringComparison.Ordinal);
  }

  [Fact]
  public async Task Help_ListsEveryCommandAndExitsZero()
  {
    using var stdout = new StringWriter();
    using var stderr = new StringWriter();

    var exit = await ConsoleApp.RunAsync(["--help"], stdout, stderr);

    Assert.Equal(ExitCodes.Success, exit);
    var text = stdout.ToString();
    foreach (var command in new[] { "run", "discover", "call", "watch", "inspect", "scenario", "demo recursive" })
      Assert.Contains(command, text, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Version_PrintsAssemblyInformationalVersion()
  {
    using var stdout = new StringWriter();
    using var stderr = new StringWriter();

    var exit = await ConsoleApp.RunAsync(["--version"], stdout, stderr);
    var version = typeof(ConsoleApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    Assert.Equal(ExitCodes.Success, exit);
    Assert.Equal(version + Environment.NewLine, stdout.ToString());
    Assert.Empty(stderr.ToString());
  }

  [Theory]
  [InlineData(new object[] { new string[] { "run" } })]
  [InlineData(new object[] { new string[] { "discover", "unexpected-positional" } })]
  [InlineData(new object[] { new string[] { "call" } })]
  [InlineData(new object[] { new string[] { "watch" } })]
  [InlineData(new object[] { new string[] { "inspect" } })]
  [InlineData(new object[] { new string[] { "scenario" } })]
  [InlineData(new object[] { new string[] { "demo" } })]
  [InlineData(new object[] { new string[] { "demo", "recursive", "--base-url", "not-a-uri" } })]
  public async Task MissingOrInvalidRequiredArgument_ReturnsExitCode2(string[] args)
  {
    using var stdout = new StringWriter();
    using var stderr = new StringWriter();

    var exit = await ConsoleApp.RunAsync(args, stdout, stderr);

    Assert.Equal(ExitCodes.Usage, exit);
    Assert.DoesNotContain("not part of this build", stderr.ToString(), StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public async Task ScenarioList_PrintsAllCatalogNamesAndExitsZero()
  {
    using var stdout = new StringWriter();
    using var stderr = new StringWriter();

    var exit = await ConsoleApp.RunAsync(["scenario", "list"], stdout, stderr);

    Assert.Equal(ExitCodes.Success, exit);
    var output = stdout.ToString();
    foreach (var scenario in ScenarioCatalog.All.Concat(ScenarioCatalog.MultiInstance))
      Assert.Contains(scenario.Name, output, StringComparison.Ordinal);
  }

  [Fact]
  public void MapException_MapsServerUnreachableAndUnauthorizedToExitCode3()
  {
    using var err = new StringWriter();
    Assert.Equal(ExitCodes.Unreachable, ConsoleApp.MapException(new ServerUnreachableException("down", new IOException()), err));
    Assert.Equal(ExitCodes.Unreachable, ConsoleApp.MapException(new AersApiException(401, "UNAUTHORIZED", "bad key"), err));
    Assert.Equal(ExitCodes.Unreachable, ConsoleApp.MapException(new HttpRequestException("refused"), err));
    Assert.Equal(ExitCodes.Failed, ConsoleApp.MapException(new AersApiException(500, "INTERNAL_ERROR", "boom"), err));
  }

  [Fact]
  public void RunCommand_ParsesAgentKeyAndOtherFlags_AndRejectsUnknownFlags()
  {
    var config = new ConfigurationBuilder().Build();
    var args = ConsoleArguments.Parse([
      "run", "company-research",
      "--base-url", "http://aers.test",
      "--registration-key", "reg_key",
      "--agent-key", "cr-manual",
      "--name", "Custom CR",
      "--domain", "custom-domain",
      "--heartbeat", "10",
      "--drain", "3",
      "--deregister-on-stop",
      "--verbose"
    ]);
    var settings = ConsoleSettings.Resolve(args, config);

    var (options, reference) = RunCommand.BuildOptions(args, settings);

    Assert.NotNull(reference);
    Assert.Equal("cr-manual", options.AgentKey);
    Assert.Equal("Custom CR", options.Card.Name);
    Assert.Equal("custom-domain", options.Card.Domain);
    Assert.Equal(TimeSpan.FromSeconds(10), options.HeartbeatInterval);
    Assert.Equal(3, options.DrainSeconds);
    Assert.True(options.DeregisterOnStop);
    Assert.NotNull(options.InvocationObserver);

    var badArgs = ConsoleArguments.Parse(["run", "company-research", "--base-url", "http://aers.test", "--registration-key", "k", "--nope", "1"]);
    Assert.Throws<ArgumentException>(() => RunCommand.BuildOptions(badArgs, ConsoleSettings.Resolve(badArgs, config)));
  }

  [Fact]
  public void CallCommand_ParsesWaitAsyncTargetParentAndInputFile()
  {
    var targetId = Guid.NewGuid();
    var parentId = Guid.NewGuid();
    var tempFile = Path.GetTempFileName();
    try
    {
      File.WriteAllText(tempFile, """{"companyName":"Acme"}""");
      var args = ConsoleArguments.Parse([
        "call",
        "--capability", "research_company",
        "--target", targetId.ToString("D"),
        "--parent", parentId.ToString("D"),
        "--input-file", tempFile,
        "--wait", "15",
        "--async"
      ]);

      var parsed = CallCommand.ParseRequest(args);

      Assert.Equal("research_company", parsed.Capability);
      Assert.Equal(targetId, parsed.Target);
      Assert.Equal(parentId, parsed.Parent);
      Assert.Equal("Acme", parsed.Input.GetProperty("companyName").GetString());
      Assert.Equal(TimeSpan.FromSeconds(15), parsed.Wait);
      Assert.True(parsed.Async);
    }
    finally
    {
      File.Delete(tempFile);
    }

    var badArgs = ConsoleArguments.Parse(["call", "--capability", "research_company", "--bogus", "1"]);
    Assert.Throws<ArgumentException>(() => CallCommand.ParseRequest(badArgs));
  }

  [Fact]
  public async Task CliSession_UsesStoredAgentKey_AndFallsBackToApiKey()
  {
    var store = new MemoryCredentialStore();
    var storedId = Guid.NewGuid();
    await store.SaveAsync("cr-manual", new StoredCredential(storedId, "aers_stored_cr"));

    var config = new ConfigurationBuilder().Build();
    using var http = new HttpClient { BaseAddress = new Uri("http://aers.test/") };

    var args = ConsoleArguments.Parse(["inspect", Guid.NewGuid().ToString("D"), "--base-url", "http://aers.test", "--agent-key", "cr-manual"]);
    using var session = await CliSession.OpenAsync(ConsoleSettings.Resolve(args, config), args, CancellationToken.None, http, store);
    Assert.Equal("aers_stored_cr", session.ApiKey);
    Assert.Equal(storedId, session.AgentId);

    var fallbackArgs = ConsoleArguments.Parse(["inspect", Guid.NewGuid().ToString("D"), "--base-url", "http://aers.test", "--agent-key", "missing", "--api-key", "aers_fallback"]);
    using var fallback = await CliSession.OpenAsync(ConsoleSettings.Resolve(fallbackArgs, config), fallbackArgs, CancellationToken.None, http, store);
    Assert.Equal("aers_fallback", fallback.ApiKey);
  }

  [Fact]
  public async Task InspectCommand_FollowsChildTaskIdChain_AndWatchAcceptsWait()
  {
    var parentId = Guid.NewGuid();
    var childId = Guid.NewGuid();
    var handler = new StubTaskHandler(parentId, childId);
    using var http = new HttpClient(handler) { BaseAddress = new Uri("http://aers.test/") };
    var config = new ConfigurationBuilder().Build();

    var inspectArgs = ConsoleArguments.Parse(["inspect", parentId.ToString("D"), "--base-url", "http://aers.test", "--api-key", "aers_k", "--follow"]);
    using var inspectOut = new StringWriter();
    var inspectExit = await TaskCommands.InspectAsync(inspectArgs, ConsoleSettings.Resolve(inspectArgs, config), CancellationToken.None, http, output: inspectOut);

    Assert.Equal(ExitCodes.Success, inspectExit);
    Assert.Contains(parentId.ToString("D"), inspectOut.ToString(), StringComparison.Ordinal);
    Assert.Contains(childId.ToString("D"), inspectOut.ToString(), StringComparison.Ordinal);

    var watchArgs = ConsoleArguments.Parse(["watch", childId.ToString("D"), "--base-url", "http://aers.test", "--api-key", "aers_k", "--wait", "5"]);
    using var watchOut = new StringWriter();
    var watchExit = await TaskCommands.WatchAsync(watchArgs, ConsoleSettings.Resolve(watchArgs, config), CancellationToken.None, http, output: watchOut);

    Assert.Equal(ExitCodes.Success, watchExit);
    Assert.Contains("completed", watchOut.ToString(), StringComparison.Ordinal);
  }

  [Fact]
  public async Task DiscoverCommand_SupportsAllJsonAndOnlineOnlyFlags()
  {
    var handler = new StubDiscoverHandler();
    using var http = new HttpClient(handler) { BaseAddress = new Uri("http://aers.test/") };
    var args = ConsoleArguments.Parse(["discover", "--base-url", "http://aers.test", "--api-key", "aers_k", "--online-only", "--all", "--json"]);
    using var output = new StringWriter();

    var exit = await DiscoverCommand.RunAsync(args, ConsoleSettings.Resolve(args, new ConfigurationBuilder().Build()), CancellationToken.None, http, output);

    Assert.Equal(ExitCodes.Success, exit);
    Assert.Contains("\"agents\"", output.ToString(), StringComparison.Ordinal);
  }

  [Fact]
  public async Task RunCommand_PrintsLifecycleLinesWithoutLeakingKeys()
  {
    using var server = new FakeAersServer();
    using var http = server.CreateHttpClient();
    var store = new MemoryCredentialStore();
    var config = new ConfigurationBuilder().Build();
    var args = ConsoleArguments.Parse([
      "run", "company-research",
      "--base-url", http.BaseAddress!.ToString(),
      "--registration-key", "super-secret-reg-key-41",
      "--agent-key", "cr-lifecycle-test",
      "--heartbeat", "0.08"
    ]);
    var settings = ConsoleSettings.Resolve(args, config);
    using var output = new StringWriter();
    using var cts = new CancellationTokenSource();
    var context = server.CreateScenarioContext(http);

    var runTask = RunCommand.RunAsync(
      args,
      settings,
      cts.Token,
      output: output,
      httpClient: http,
      transportFactory: context.TransportFactory,
      credentialStore: store);

    await TestWait.UntilAsync(() => output.ToString().Contains("heartbeat ok", StringComparison.Ordinal), "heartbeat ok line");

    // Call the hosted agent so RunCommand prints the invocation lifecycle line.
    var callArgs = ConsoleArguments.Parse([
      "call",
      "--base-url", http.BaseAddress.ToString(),
      "--registration-key", "super-secret-reg-key-41",
      "--capability", "research_company",
      "--input", """{"companyName":"Acme"}""",
      "--wait", "5"
    ]);
    using var callOutput = new StringWriter();
    var callExit = await CallCommand.RunAsync(
      callArgs,
      ConsoleSettings.Resolve(callArgs, config),
      CancellationToken.None,
      httpClient: http,
      transportFactory: context.TransportFactory,
      credentialStore: new MemoryCredentialStore(),
      output: callOutput);
    Assert.Equal(ExitCodes.Success, callExit);

    await TestWait.UntilAsync(
      () => output.ToString().Contains("research_company -> completed in", StringComparison.Ordinal),
      "invocation completed line");

    cts.Cancel();
    var runExit = await runTask.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal(ExitCodes.Success, runExit);

    var text = output.ToString();
    Assert.Contains("[Company Research Agent] registered id=", text, StringComparison.Ordinal);
    Assert.Contains("[Company Research Agent] connected", text, StringComparison.Ordinal);
    Assert.Contains("[Company Research Agent] heartbeat ok", text, StringComparison.Ordinal);
    Assert.Contains("research_company -> completed in", text, StringComparison.Ordinal);
    Assert.DoesNotContain("super-secret-reg-key-41", text, StringComparison.Ordinal);
    Assert.DoesNotContain("aers_", text, StringComparison.Ordinal);
  }

  private sealed class StubTaskHandler(Guid parentId, Guid childId) : HttpMessageHandler
  {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
      var path = request.RequestUri!.AbsolutePath;
      string body;
      if (path.EndsWith(parentId.ToString("D"), StringComparison.OrdinalIgnoreCase))
      {
        body = $$"""
          {
            "taskId": "{{parentId:D}}",
            "rootTaskId": "{{parentId:D}}",
            "parentTaskId": null,
            "depth": 0,
            "capability": "recommend_jobs",
            "status": "failed",
            "output": null,
            "error": { "code": "UPSTREAM_FAILED", "message": "child failed", "details": { "childTaskId": "{{childId:D}}" } }
          }
          """;
      }
      else
      {
        body = $$"""
          {
            "taskId": "{{childId:D}}",
            "rootTaskId": "{{parentId:D}}",
            "parentTaskId": "{{parentId:D}}",
            "depth": 1,
            "capability": "search_jobs",
            "status": "completed",
            "output": { "total": 1 },
            "error": null
          }
          """;
      }

      return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
      {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
      });
    }
  }

  private sealed class StubDiscoverHandler : HttpMessageHandler
  {
    public string? SeenApiKey { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
      if (request.Headers.TryGetValues("X-Api-Key", out var values))
        SeenApiKey = values.FirstOrDefault();
      var body = """
        {
          "agents": [
            {
              "agentId": "11111111-1111-1111-1111-111111111111",
              "name": "Company Research",
              "domain": "jobhunt",
              "description": "Looks up companies",
              "version": "1.0.0",
              "capabilities": [
                { "name": "research_company", "description": "Lookup", "inputSchema": { "type": "object" }, "outputSchema": { "type": "object" } }
              ]
            }
          ],
          "nextCursor": null
        }
        """;
      return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
      {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
      });
    }
  }
}
