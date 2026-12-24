using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Xunit;

namespace AERS.UnitTests;

[Collection("Discovery integration")]
public sealed class SecurityHardeningIntegrationTests(DiscoveryIntegrationFixture fixture)
{
  [DockerFact]
  public async Task IT_W13_AuthThrottleUsesForwardedClientIpAndReturnsRetryAfter()
  {
    using var factory = fixture.CreateVariant(new Dictionary<string, string?>
    {
      ["Aers:Security:AuthThrottle:Enabled"] = "true",
      ["Aers:Security:AuthThrottle:MaxFailuresPerWindow"] = "2",
      ["Aers:Security:AuthThrottle:WindowSeconds"] = "60"
    });
    using var client = factory.CreateClient();

    using var first = await FailedAuthAsync(client, "203.0.113.11");
    using var second = await FailedAuthAsync(client, "203.0.113.11");
    using var limited = await FailedAuthAsync(client, "203.0.113.11");
    using var otherClient = await FailedAuthAsync(client, "203.0.113.12");

    Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);
    Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
    Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    Assert.True(limited.Headers.RetryAfter is not null);
    using var error = JsonDocument.Parse(await limited.Content.ReadAsStringAsync());
    Assert.Equal("RATE_LIMITED", error.RootElement.GetProperty("code").GetString());
    Assert.Equal(HttpStatusCode.Unauthorized, otherClient.StatusCode);
  }

  [DockerFact]
  public async Task IT_W13_HubFloodReturnsRateLimitedAck()
  {
    using var factory = fixture.CreateVariant(new Dictionary<string, string?>
    {
      ["Aers:Security:Hub:MaxMessagesPerSecond"] = "1",
      ["Aers:Security:Hub:Burst"] = "1"
    });
    var agent = await factory.RegisterAsync("hub-throttle", TestAgents.UniqueDomain());
    await using var hub = await factory.ConnectAsync(agent);

    var acceptedCapacity = await hub.SendEnvelopeAsync("task.ack", new { taskId = Guid.NewGuid() });
    var throttled = await hub.SendEnvelopeAsync("task.ack", new { taskId = Guid.NewGuid() });

    Assert.False(acceptedCapacity.Accepted());
    Assert.Equal("RATE_LIMITED", throttled.ErrorCode());
  }

  [DockerFact]
  public async Task IT_W13_RemoteSchemaReferenceReturnsValidationErrorAndSecurityHeaders()
  {
    using var factory = fixture.CreateVariant();
    using var client = factory.CreateClient();
    using var request = new HttpRequestMessage(HttpMethod.Post, "agents/register")
    {
      Content = JsonContent.Create(new
      {
        agentCard = new
        {
          name = "remote-schema",
          domain = TestAgents.UniqueDomain(),
          description = "schema reference test",
          ownerRef = (string?)null,
          capabilities = new[]
          {
            TestAgents.Capability("remote-ref", new Dictionary<string, object>
            {
              ["type"] = "object",
              ["$ref"] = "https://example.invalid/schema.json"
            })
          }
        }
      })
    };
    request.Headers.Add("X-Registration-Key", AersTestFactory.RegistrationKey);

    using var response = await client.SendAsync(request);
    var body = await response.Content.ReadAsStringAsync();

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    Assert.Equal("no-store", response.Headers.GetValues("Cache-Control").Single());
    Assert.Contains("Only local JSON Schema references", body, StringComparison.Ordinal);
    Assert.Contains("/$ref", body, StringComparison.Ordinal);
    Assert.DoesNotContain("System.Text.Json", body, StringComparison.Ordinal);
  }

  [DockerFact]
  public async Task IT_W13_MalformedAndModelBindingErrorsHideExceptionDetails()
  {
    using var factory = fixture.CreateVariant();
    using var client = factory.CreateClient();
    foreach (var payload in new[] { "{", """{"agentCard":{"name":42}}""" })
    {
      using var request = new HttpRequestMessage(HttpMethod.Post, "agents/register")
      {
        Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json")
      };
      request.Headers.Add("X-Registration-Key", AersTestFactory.RegistrationKey);

      using var response = await client.SendAsync(request);
      var body = await response.Content.ReadAsStringAsync();

      Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
      Assert.DoesNotContain("JsonException", body, StringComparison.Ordinal);
      Assert.DoesNotContain("System.Text.Json", body, StringComparison.Ordinal);
      Assert.DoesNotContain("The JSON value could not be converted", body, StringComparison.Ordinal);
      Assert.Equal("no-store", response.Headers.GetValues("Cache-Control").Single());
    }
  }

  private static async Task<HttpResponseMessage> FailedAuthAsync(HttpClient client, string forwardedAddress)
  {
    using var request = new HttpRequestMessage(HttpMethod.Get, "agents");
    request.Headers.Add("X-Api-Key", "invalid-key");
    request.Headers.Add("X-Forwarded-For", forwardedAddress);
    return await client.SendAsync(request);
  }
}
