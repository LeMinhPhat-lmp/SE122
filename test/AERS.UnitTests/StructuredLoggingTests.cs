using System.Reflection;
using System.Text.Json;
using API.Logging;
using API.Middleware;
using Application.Logging;
using Application.Options;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Xunit;

namespace AERS.UnitTests;

public sealed class StructuredLoggingTests
{
  [Fact]
  public void UT_W13_01_Catalog_event_ids_are_unique_and_in_the_documented_range()
  {
    var events = typeof(LogEvents).GetMethods(BindingFlags.Public | BindingFlags.Static)
      .Select(method => method.GetCustomAttribute<LoggerMessageAttribute>())
      .Where(attribute => attribute is not null)
      .Select(attribute => attribute!)
      .ToList();

    Assert.NotEmpty(events);
    Assert.Equal(events.Count, events.Select(attribute => attribute.EventId).Distinct().Count());
    Assert.Equal(events.Count, events.Select(attribute => attribute.EventName).Distinct(StringComparer.Ordinal).Count());
    Assert.All(events, attribute => Assert.InRange(attribute.EventId, 1000, 1900));
  }

  [Fact]
  public void UT_W13_02_Correlation_ids_are_normalized_and_never_echo_credentials()
  {
    const string credential = "aers_secret-key-sentinel";

    Assert.Equal("trace.id-42", CorrelationIdNormalizer.Normalize("trace.id-42", credential));

    foreach (var invalid in new[] { null, "", "bad value", new string('x', 65), credential, "aers_trace-id" })
    {
      var normalized = CorrelationIdNormalizer.Normalize(invalid, credential);
      Assert.NotEqual(invalid, normalized);
      Assert.Matches("^[A-Fa-f0-9]{32}$", normalized);
    }
  }

  [Fact]
  public async Task IT_W13_01_Correlation_header_is_echoed_only_after_normalization()
  {
    const string credential = "aers_api-key-sentinel";
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseTestServer();
    var app = builder.Build();
    app.UseMiddleware<CorrelationIdMiddleware>();
    app.Run(context => context.Response.WriteAsync("ok"));
    await app.StartAsync();
    await using var disposableApp = app;
    using var client = app.GetTestClient();

    using var validRequest = new HttpRequestMessage(HttpMethod.Get, "/");
    validRequest.Headers.Add(CorrelationIdMiddleware.HeaderName, "trace.id-42");
    validRequest.Headers.Add("X-Api-Key", credential);
    using var validResponse = await client.SendAsync(validRequest);
    Assert.Equal("trace.id-42", Assert.Single(validResponse.Headers.GetValues(CorrelationIdMiddleware.HeaderName)));

    using var invalidRequest = new HttpRequestMessage(HttpMethod.Get, "/");
    invalidRequest.Headers.Add(CorrelationIdMiddleware.HeaderName, credential);
    invalidRequest.Headers.Add("X-Api-Key", credential);
    using var invalidResponse = await client.SendAsync(invalidRequest);
    var normalized = Assert.Single(invalidResponse.Headers.GetValues(CorrelationIdMiddleware.HeaderName));
    Assert.NotEqual(credential, normalized);
    Assert.Matches("^[A-Fa-f0-9]{32}$", normalized);
  }

  [Theory]
  [InlineData("json")]
  [InlineData("text")]
  public void IT_W13_02_Formatter_emits_configured_event_with_instance_and_version(string format)
  {
    var settings = new Dictionary<string, string?>
    {
      ["Aers:Observability:Logging:Format"] = format,
      ["Serilog:MinimumLevel:Default"] = "Information",
      ["Serilog:MinimumLevel:Override:Microsoft.AspNetCore"] = "Warning",
      ["Serilog:MinimumLevel:Override:Microsoft.EntityFrameworkCore.Database.Command"] = "Warning"
    };
    var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    var loggerConfiguration = new LoggerConfiguration();
    var formatter = ApiLoggingConfiguration.Configure(
      loggerConfiguration,
      configuration,
      new InstanceOptions { Id = "test-instance" },
      "13.0.0-test",
      isDevelopment: false);
    var sink = new CapturingSink();
    loggerConfiguration.WriteTo.Sink(sink);

    using var serilogLogger = loggerConfiguration.CreateLogger();
    using var loggerFactory = new SerilogLoggerFactory(serilogLogger, dispose: false);
    LogEvents.TaskCreated(loggerFactory.CreateLogger("structured-logging-test"));

    using var writer = new StringWriter();
    formatter.Format(Assert.IsType<LogEvent>(sink.Event), writer);
    var output = writer.ToString();

    if (format == "json")
    {
      using var document = JsonDocument.Parse(output);
      var properties = document.RootElement;
      Assert.True(properties.TryGetProperty("@t", out _));
      Assert.True(properties.TryGetProperty("@mt", out _) || properties.TryGetProperty("@m", out _));
      Assert.True(properties.TryGetProperty("EventId", out _));
      var eventId = properties.GetProperty("EventId");
      Assert.Equal(1300, eventId.GetProperty("Id").GetInt32());
      Assert.Equal("task.created", eventId.GetProperty("Name").GetString());
      Assert.Equal("test-instance", properties.GetProperty("InstanceId").GetString());
      Assert.Equal("13.0.0-test", properties.GetProperty("Version").GetString());
    }
    else
    {
      Assert.Contains("Task was created.", output, StringComparison.Ordinal);
      Assert.Contains("test-instance", output, StringComparison.Ordinal);
      Assert.Contains("13.0.0-test", output, StringComparison.Ordinal);
    }
  }

  [Fact]
  public void UT_W13_03_Dependency_log_limiter_allows_one_event_per_dependency_per_ten_seconds()
  {
    var time = new ManualTimeProvider(TestData.BaseTime);
    var limiter = new DependencyLogLimiter(time);

    Assert.True(limiter.TryAcquire(DependencyLogLimiter.Redis));
    Assert.False(limiter.TryAcquire(DependencyLogLimiter.Redis));
    Assert.True(limiter.TryAcquire(DependencyLogLimiter.Postgres));
    Assert.False(limiter.TryAcquire("unknown"));

    time.Advance(TimeSpan.FromSeconds(10));

    Assert.True(limiter.TryAcquire(DependencyLogLimiter.Redis));
    Assert.True(limiter.TryAcquire(DependencyLogLimiter.Postgres));
  }

  private sealed class CapturingSink : ILogEventSink
  {
    public LogEvent? Event { get; private set; }

    public void Emit(LogEvent logEvent) => Event = logEvent;
  }
}
