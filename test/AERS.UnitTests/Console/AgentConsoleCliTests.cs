using System.Net;
using System.Text;
using AERS.AgentConsole.Cli;
using AERS.AgentConsole.Commands;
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
