using System.Reflection;
using API.Extensions;
using API.Logging;
using API.Middleware;
using API.Realtime;
using Application.Constants;
using Application.Extensions;
using Application.Interfaces.Runtime;
using Application.Interfaces.Observability;
using Application.Logging;
using Application.Options;
using Infrastructure.Extensions;
using Infrastructure.Observability;
using Infrastructure.Persistences;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Events;

var builder = WebApplication.CreateBuilder(args);
var productVersion = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
var metricsEnabled = builder.Configuration.GetValue("Aers:Observability:Metrics:Enabled", true);
var metricsPath = builder.Configuration.GetValue<string>("Aers:Observability:Metrics:Path") ?? "/metrics";
if (string.IsNullOrWhiteSpace(metricsPath) || !metricsPath.StartsWith('/'))
  throw new InvalidOperationException("Aers:Observability:Metrics:Path must be an absolute path.");
var otlpEndpoint = builder.Configuration["Aers:Observability:Tracing:OtlpEndpoint"];
var samplingRatio = builder.Configuration.GetValue("Aers:Observability:Tracing:SamplingRatio", 1.0);
if (samplingRatio is < 0 or > 1 || double.IsNaN(samplingRatio))
  throw new InvalidOperationException("Aers:Observability:Tracing:SamplingRatio must be between 0 and 1.");

var openTelemetry = builder.Services.AddOpenTelemetry()
  .ConfigureResource(resource => resource.AddService("aers", serviceVersion: productVersion))
  .WithMetrics(metrics =>
  {
    metrics.AddMeter(AersMetrics.MeterName)
      .AddAspNetCoreInstrumentation()
      .AddRuntimeInstrumentation()
      .AddView("aers.task.lifetime", new ExplicitBucketHistogramConfiguration { Boundaries = AersMetrics.DurationBuckets.ToArray() })
      .AddView("aers.task.dispatch.duration", new ExplicitBucketHistogramConfiguration { Boundaries = AersMetrics.DurationBuckets.ToArray() })
      .AddView("aers.task.depth", new ExplicitBucketHistogramConfiguration { Boundaries = AersMetrics.DepthBuckets.ToArray() });
    if (metricsEnabled)
      metrics.AddPrometheusExporter();
  });
if (!string.IsNullOrWhiteSpace(otlpEndpoint))
{
  openTelemetry.WithTracing(tracing => tracing
    .AddSource(TaskTracer.ActivitySourceName)
    .SetSampler(new TraceIdRatioBasedSampler(samplingRatio))
    .AddOtlpExporter(options => options.Endpoint = new Uri(otlpEndpoint, UriKind.Absolute)));
}

// Decision A10: there is no default "open door". Outside Development the app refuses to start without a registration key.
var registrationKeys = builder.Configuration.GetSection(AuthOptions.SectionName + ":RegistrationKeys").Get<string[]>() ?? [];
if (!builder.Environment.IsDevelopment() && !AuthOptionsValidator.IsValidOutsideDevelopment(registrationKeys))
  throw new InvalidOperationException("Aers:Auth:RegistrationKeys must contain only non-placeholder keys of at least 32 characters outside Development.");

// Enforce the request body limit from configuration (Protocol Spec section 1.2.1).
var registrationLimits = builder.Configuration.GetSection(RegistrationLimitsOptions.SectionName).Get<RegistrationLimitsOptions>() ?? new RegistrationLimitsOptions();
builder.WebHost.ConfigureKestrel(options =>
{
  options.Limits.MaxRequestBodySize = registrationLimits.MaxBodyBytes;
  options.AddServerHeader = false;
});

var securityOptions = builder.Configuration.GetSection(SecurityOptions.SectionName).Get<SecurityOptions>() ?? new SecurityOptions();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
  options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
  options.ForwardLimit = 1;
  options.KnownIPNetworks.Clear();
  options.KnownProxies.Clear();
  foreach (var proxy in securityOptions.TrustedProxies ?? [])
  {
    if (!SecurityOptionsValidator.TryParseNetwork(proxy, out var network))
      throw new InvalidOperationException("Aers:Security:TrustedProxies contains an invalid CIDR value.");
    options.KnownIPNetworks.Add(network);
  }
});

// From API layer
builder.Services.AddApiServices();
builder.Services.AddApiAuthentication();
builder.Services.AddApiRealtime(builder.Configuration);

// From Infrastructure layer
builder.Services.AddInfrastructureServices();
builder.Services.AddInfrastructureOptions(builder.Configuration);

// From Application layer
builder.Services.AddApplicationOptions(builder.Configuration);
builder.Services.AddApplicationServices();
builder.Services.AddApplicationValidators();

builder.Host.UseSerilog((context, services, loggerConfiguration) =>
{
  var instanceOptions = services.GetRequiredService<IOptions<InstanceOptions>>().Value;
  var version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
  var formatter = ApiLoggingConfiguration.Configure(loggerConfiguration, context.Configuration, instanceOptions, version, context.HostingEnvironment.IsDevelopment());
  loggerConfiguration.WriteTo.Console(formatter);
}, writeToProviders: true);

var app = builder.Build();
var dependencyLogLimiter = app.Services.GetRequiredService<DependencyLogLimiter>();

// Decision A87: "--migrate-only" applies the migrations and exits, without starting Kestrel (compose "migrator" service).
if (args.Contains("--migrate-only"))
{
  try
  {
    using var migrationScope = app.Services.CreateScope();
    await migrationScope.ServiceProvider.GetRequiredService<AersDbContext>().Database.MigrateAsync();
    return 0;
  }
  catch (Exception ex)
  {
    LogEvents.UnhandledException(app.Logger, ex.GetType().Name, ErrorCodes.InternalError);
    return 1;
  }
}

// Decision A9: migrations are applied automatically in Development only; other environments apply them with a separate command.
if (app.Environment.IsDevelopment())
{
  using var scope = app.Services.CreateScope();
  await scope.ServiceProvider.GetRequiredService<AersDbContext>().Database.MigrateAsync();
}

// Decision A31: SignalR silently drops messages for unknown connection ids, so a connection mapping left over from a
// previous run of this instance would hide TARGET_UNAVAILABLE. Purge them before accepting connections.
using (var purgeScope = app.Services.CreateScope())
{
  var instanceId = purgeScope.ServiceProvider.GetRequiredService<IOptions<InstanceOptions>>().Value.Id;
  try
  {
    await purgeScope.ServiceProvider.GetRequiredService<IConnectionRegistry>().PurgeInstanceAsync(instanceId);
  }
  catch (Exception ex)
  {
    // Consistent with AbortOnConnectFail = false: the app starts even if Redis is down.
    if (dependencyLogLimiter.TryAcquire(DependencyLogLimiter.Redis))
      LogEvents.DependencyUnavailable(app.Logger, DependencyLogLimiter.Redis, ex.GetType().Name);
  }
}

app.UseForwardedHeaders();
app.UseMiddleware<SecurityHeadersMiddleware>();

// First application-specific middleware: the instance header must also be on exception-handler responses (A88).
app.UseMiddleware<InstanceHeaderMiddleware>();
app.UseMiddleware<CorrelationIdMiddleware>();

app.UseSerilogRequestLogging(options =>
{
  options.GetLevel = (httpContext, elapsed, exception) =>
  {
    var path = httpContext.Request.Path.Value ?? string.Empty;
    if (path.StartsWith("/health", StringComparison.OrdinalIgnoreCase)
      || path.StartsWith("/metrics", StringComparison.OrdinalIgnoreCase))
      return LogEventLevel.Verbose;
    if (httpContext.Response.StatusCode >= 500)
      return LogEventLevel.Error;
    if (elapsed >= 1000)
      return LogEventLevel.Warning;
    return app.Environment.IsDevelopment() ? LogEventLevel.Information : LogEventLevel.Verbose;
  };
  options.EnrichDiagnosticContext = (diagnosticContext, _) => diagnosticContext.Set("EventName", "http.request");
});

app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
  app.MapOpenApi();
}

app.UseMiddleware<MetricsEndpointAccessMiddleware>(metricsEnabled, metricsPath);

app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHub<AgentHub>("/hubs/agent");
if (metricsEnabled)
  app.MapPrometheusScrapingEndpoint(metricsPath);

var applicationLifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
var startupLogger = app.Services.GetRequiredService<ILogger<Program>>();
applicationLifetime.ApplicationStarted.Register(() =>
{
  app.Services.GetRequiredService<IAersMetrics>().TryRecord(metrics => metrics.SetInstanceUp(1));
  LogEvents.InstanceStarted(startupLogger);
});
applicationLifetime.ApplicationStopping.Register(() =>
{
  app.Services.GetRequiredService<IAersMetrics>().TryRecord(metrics => metrics.SetInstanceUp(0));
  LogEvents.InstanceStopping(startupLogger);
});

app.Run();
return 0;

public partial class Program;
