using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using API.Controllers;
using API.Middleware;
using API.Workers;
using Application.Constants;
using Application.Interfaces.Observability;
using Application.Interfaces.Repositories;
using Application.Interfaces.Runtime;
using Application.Options;
using Domain.Enums;
using Infrastructure.Observability;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.TestHost;
using OpenTelemetry.Metrics;
using Microsoft.Extensions.Options;
using Xunit;

namespace AERS.UnitTests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ObservabilityCollection
{
  public const string Name = "Observability";
}

[Collection(ObservabilityCollection.Name)]
public sealed class ObservabilityTests
{
  [Fact]
  public void Registered_instruments_match_the_generated_catalog()
  {
    using var capture = new MetricCapture();
    var metrics = capture.Metrics;
    metrics.RecordAgentRegistered();
    metrics.RecordAgentDeregistered();
    metrics.RecordAuthenticationFailure("api_key", "missing");
    metrics.RecordPolicyRejection(ErrorCodes.RateLimited);
    metrics.RecordTaskCreated(1);
    metrics.RecordTaskTerminal("failed", ErrorCodes.TargetUnavailable, 1.25);
    metrics.RecordTaskDispatch(0.5);
    metrics.RecordRelayFailure("invoke");
    metrics.RecordRelayFailure("result");
    metrics.RecordRelayFailure("status");
    metrics.RecordRelayFailure("redelivery");
    metrics.RecordResultRedelivered();
    foreach (var type in new[] { "create", "result", "status", "ack", "whoami" })
      foreach (var outcome in new[] { "ok", "error", "throttled" })
        metrics.RecordHubMessage(type, outcome);
    metrics.RecordThrottleRejection("auth");
    metrics.RecordThrottleRejection("hub");
    metrics.RecordThrottleRejection("rate_limit");
    metrics.SetHubConnections(1);
    metrics.SetInstanceUp(1);
    metrics.SetDependencyUp("postgres", true);
    metrics.SetDependencyUp("redis", false);
    metrics.SetActiveTaskCount("submitted", 2);
    metrics.SetActiveTaskCount("working", 3);
    capture.Listener.RecordObservableInstruments();

    var descriptors = AersMetricCatalog.Descriptors.ToDictionary(descriptor => descriptor.Name);
    Assert.Equal(descriptors.Keys.Order(), capture.Instruments.Keys.Order());
    foreach (var (name, descriptor) in descriptors)
    {
      Assert.Equal(descriptor.Unit, capture.Instruments[name].Unit);
      Assert.Equal(descriptor.Description, capture.Instruments[name].Description);
      var observedLabels = capture.Labels.TryGetValue(name, out var labels) ? labels.Order() : Enumerable.Empty<string>();
      Assert.Equal(descriptor.Labels.Order(), observedLabels);
    }

    var catalogPath = Path.Combine(SolutionRoot(), "deploy", "observability", "metrics-catalog.txt");
    var text = string.Join(
      Environment.NewLine,
      new[] { "# Generated from the registered Aers meter instruments.", "name | unit | labels" }
        .Concat(descriptors.Values.OrderBy(descriptor => descriptor.Name, StringComparer.Ordinal).Select(descriptor =>
          $"{descriptor.Name} | {descriptor.Unit} | {string.Join(",", descriptor.Labels.Order(StringComparer.Ordinal))}")))
      + Environment.NewLine;

    if (Environment.GetEnvironmentVariable("AERS_UPDATE_METRICS_CATALOG") == "1")
      File.WriteAllText(catalogPath, text);
    else
      Assert.Equal(text, File.ReadAllText(catalogPath));
  }

  [Fact]
  public async Task Terminal_metrics_are_recorded_once_when_only_one_transition_wins()
  {
    using var capture = new MetricCapture();
    var stopped = new ConcurrentBag<Activity>();
    using var listener = new ActivityListener
    {
      ShouldListenTo = source => source.Name == TaskTracer.ActivitySourceName,
      Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
      ActivityStopped = stopped.Add
    };
    ActivitySource.AddActivityListener(listener);
    var fixture = new TaskFixture(capture.Metrics, new TaskTracer());
    var task = await fixture.CreateAsync(fixture.AddAgent(), fixture.AddAgent(), working: false);
    fixture.Time.Advance(TimeSpan.FromSeconds(301));

    await Task.WhenAll(
      fixture.Service.ExpireAsync(task.Id),
      fixture.Service.ExpireAsync(task.Id));

    Assert.Equal(1, capture.Sum("aers.tasks.created"));
    Assert.Equal(1, capture.Sum("aers.tasks.terminal"));
    Assert.Equal(1, capture.Sum("aers.task.lifetime"));
    Assert.Single(stopped, activity => activity.DisplayName == "task.lifetime");
  }

  [Fact]
  public void Dependency_gauge_expires_cached_values_after_five_seconds()
  {
    var clock = new ManualTimeProvider(TestData.BaseTime);
    using var capture = new MetricCapture(clock);
    capture.Metrics.SetDependencyUp("postgres", true);
    capture.Metrics.SetDependencyUp("redis", true);

    capture.Listener.RecordObservableInstruments();
    Assert.Equal(1, capture.GaugeValue("aers.dependency.up", "dependency", "postgres"));
    Assert.Equal(1, capture.GaugeValue("aers.dependency.up", "dependency", "redis"));

    clock.Advance(TimeSpan.FromSeconds(6));
    capture.Listener.RecordObservableInstruments();
    Assert.Equal(0, capture.GaugeValue("aers.dependency.up", "dependency", "postgres"));
    Assert.Equal(0, capture.GaugeValue("aers.dependency.up", "dependency", "redis"));
  }

  [Fact]
  public void Random_label_inputs_do_not_create_unbounded_series()
  {
    using var capture = new MetricCapture();
    for (var index = 0; index < 200; index++)
    {
      var random = Guid.NewGuid().ToString("N");
      capture.Metrics.RecordAuthenticationFailure(random, random);
      capture.Metrics.RecordPolicyRejection(random);
      capture.Metrics.RecordTaskTerminal(random, random, index);
      capture.Metrics.RecordRelayFailure(random);
      capture.Metrics.RecordHubMessage(random, random);
      capture.Metrics.RecordThrottleRejection(random);
    }

    capture.Listener.RecordObservableInstruments();

    Assert.True(capture.Series.Count < 400, $"Observed {capture.Series.Count} metric series.");
  }

  [Fact]
  public async Task Active_task_gauge_refreshes_grouped_status_counts()
  {
    using var capture = new MetricCapture();
    var fixture = new TaskFixture();
    var caller = fixture.AddAgent();
    var target = fixture.AddAgent();
    await fixture.CreateAsync(caller, target, working: false);
    await fixture.CreateAsync(caller, target, working: true);
    using var services = new ServiceCollection()
      .AddSingleton<IUnitOfWork>(fixture.UnitOfWork)
      .AddSingleton<IDependencyHealthChecker>(new FakeHealthChecker(true))
      .BuildServiceProvider();
    var worker = new ActiveTaskGaugeWorker(
      services.GetRequiredService<IServiceScopeFactory>(),
      capture.Metrics,
      fixture.Time,
      Microsoft.Extensions.Logging.Abstractions.NullLogger<ActiveTaskGaugeWorker>.Instance);

    await worker.RunOnceAsync();
    capture.Listener.RecordObservableInstruments();

    Assert.Equal(1, capture.GaugeValue("aers.tasks.active", "status", "submitted"));
    Assert.Equal(1, capture.GaugeValue("aers.tasks.active", "status", "working"));
  }

  [Fact]
  public async Task Throwing_metrics_do_not_change_task_creation_or_terminal_results()
  {
    var fixture = new TaskFixture(new ThrowingMetrics());
    var task = await fixture.CreateAsync(fixture.AddAgent(), fixture.AddAgent(), working: false);

    var result = await fixture.Service.DispatchAsync(task);

    Assert.True(result.IsSuccess);
    Assert.Equal(AgentTaskStatus.Failed, task.Status);
    Assert.Equal(ErrorCodes.TargetUnavailable, task.Error!.Code);
  }

  [Fact]
  public async Task Three_level_task_chain_uses_one_trace_id_and_deterministic_parent_contexts()
  {
    var stopped = new ConcurrentBag<Activity>();
    using var listener = new ActivityListener
    {
      ShouldListenTo = source => source.Name == TaskTracer.ActivitySourceName,
      Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
      ActivityStopped = stopped.Add
    };
    ActivitySource.AddActivityListener(listener);
    var fixture = new TaskFixture(tracer: new TaskTracer());
    var firstAgent = fixture.AddAgent();
    var secondAgent = fixture.AddAgent();
    var thirdAgent = fixture.AddAgent();
    var fourthAgent = fixture.AddAgent();
    var root = await fixture.CreateAsync(firstAgent, secondAgent, working: false);
    root.Status = AgentTaskStatus.Working;
    var child = await fixture.CreateAsync(secondAgent, thirdAgent, root, working: false);
    child.Status = AgentTaskStatus.Working;
    await fixture.CreateAsync(thirdAgent, fourthAgent, child, working: false);

    var activities = stopped.OrderBy(activity => activity.GetTagItem("aers.task.depth")).ToArray();
    Assert.Equal(3, activities.Length);
    Assert.All(activities, activity => Assert.Equal(root.Id.ToString("N"), activity.TraceId.ToHexString()));
    Assert.Equal(root.Id.ToString("N")[..16], activities[0].ParentSpanId.ToHexString());
    Assert.Equal(root.Id.ToString("N")[..16], activities[1].ParentSpanId.ToHexString());
    Assert.Equal(child.Id.ToString("N")[..16], activities[2].ParentSpanId.ToHexString());
    Assert.DoesNotContain(activities.SelectMany(activity => activity.Tags), tag => tag.Key.Contains("input", StringComparison.OrdinalIgnoreCase));
  }

  [Fact]
  public async Task Health_live_skips_dependencies_and_ready_requires_dependencies_and_instance_liveness()
  {
    var checker = new FakeHealthChecker(false);
    var liveness = new FakeInstanceLiveness(true);
    var controller = new HealthController(
      checker,
      liveness,
      Options.Create(new InstanceOptions { Id = "test" }),
      new Application.Logging.DependencyLogLimiter(TimeProvider.System),
      Microsoft.Extensions.Logging.Abstractions.NullLogger<HealthController>.Instance);

    var live = Assert.IsType<OkObjectResult>(controller.Live());
    var notReady = Assert.IsType<ObjectResult>(await controller.ReadyAsync(CancellationToken.None));

    Assert.Equal(StatusCodes.Status503ServiceUnavailable, notReady.StatusCode);
    Assert.Equal(1, checker.Calls);
    Assert.Equal(1, liveness.Calls);
    Assert.NotNull(live.Value!.GetType().GetProperty("version"));
  }

  [Theory]
  [InlineData(true, false, 200)]
  [InlineData(true, true, 404)]
  [InlineData(false, false, 404)]
  public async Task Metrics_endpoint_guard_hides_forwarded_or_disabled_requests(bool enabled, bool forwarded, int expectedStatus)
  {
    var nextCalled = false;
    var middleware = new MetricsEndpointAccessMiddleware(context =>
    {
      nextCalled = true;
      context.Response.StatusCode = StatusCodes.Status200OK;
      return Task.CompletedTask;
    }, enabled, "/metrics");
    var context = new DefaultHttpContext();
    context.Request.Path = "/metrics";
    if (forwarded)
      context.Request.Headers["X-Forwarded-For"] = "203.0.113.1";

    await middleware.InvokeAsync(context);

    Assert.Equal(expectedStatus, context.Response.StatusCode);
    Assert.Equal(expectedStatus == 200, nextCalled);
  }

  [Fact]
  public async Task Prometheus_endpoint_exports_counter_and_rejects_forwarded_requests()
  {
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseTestServer();
    builder.Services.AddOpenTelemetry()
      .WithMetrics(metrics => metrics.AddMeter(AersMetrics.MeterName).AddPrometheusExporter());
    var app = builder.Build();
    app.UseMiddleware<MetricsEndpointAccessMiddleware>(true, "/metrics");
    app.MapPrometheusScrapingEndpoint("/metrics");
    await app.StartAsync();
    using var client = app.GetTestClient();
    using var metrics = new AersMetrics(TimeProvider.System);
    metrics.RecordTaskCreated(0);

    var response = await client.GetAsync("/metrics");
    var body = await response.Content.ReadAsStringAsync();
    using var forwardedRequest = new HttpRequestMessage(HttpMethod.Get, "/metrics");
    forwardedRequest.Headers.Add("X-Forwarded-For", "203.0.113.1");
    using var forwardedResponse = await client.SendAsync(forwardedRequest);

    Assert.Equal(StatusCodes.Status200OK, (int)response.StatusCode);
    Assert.Contains("aers_tasks_created_total", body, StringComparison.Ordinal);
    Assert.Equal(StatusCodes.Status404NotFound, (int)forwardedResponse.StatusCode);
    await app.StopAsync();
    await app.DisposeAsync();
  }

  private static string SolutionRoot()
  {
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null)
    {
      if (File.Exists(Path.Combine(directory.FullName, "SE122.slnx")))
        return directory.FullName;
      directory = directory.Parent;
    }

    throw new DirectoryNotFoundException("Could not locate SE122.slnx.");
  }

  private sealed class MetricCapture : IDisposable
  {
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> labels = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> sums = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> values = new(StringComparer.Ordinal);
    public ConcurrentDictionary<string, byte> Series { get; } = new(StringComparer.Ordinal);
    public MeterListener Listener { get; } = new();
    public AersMetrics Metrics { get; }
    public ConcurrentDictionary<string, Instrument> Instruments { get; } = new(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, IEnumerable<string>> Labels =>
      labels.ToDictionary(pair => pair.Key, pair => pair.Value.Keys.AsEnumerable(), StringComparer.Ordinal);

    public MetricCapture(TimeProvider? timeProvider = null)
    {
      Listener.InstrumentPublished = (instrument, listener) =>
      {
        if (instrument.Meter.Name != AersMetrics.MeterName)
          return;

        Instruments[instrument.Name] = instrument;
        listener.EnableMeasurementEvents(instrument);
      };
      Listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) =>
      {
        RecordTags(instrument, tags);
        Series.TryAdd(ValueKey(instrument.Name, tags), 0);
        values[ValueKey(instrument.Name, tags)] = measurement;
        if (instrument is Counter<long>)
          sums.AddOrUpdate(instrument.Name, measurement, (_, value) => value + measurement);
      });
      Listener.SetMeasurementEventCallback<double>((instrument, measurement, tags, _) =>
      {
        RecordTags(instrument, tags);
        Series.TryAdd(ValueKey(instrument.Name, tags), 0);
        values[ValueKey(instrument.Name, tags)] = (long)measurement;
        if (instrument is Histogram<double>)
          sums.AddOrUpdate(instrument.Name, 1, (_, value) => value + 1);
      });
      Listener.Start();
      Metrics = new AersMetrics(timeProvider ?? TimeProvider.System);
    }

    public long Sum(string name) => sums.GetValueOrDefault(name);
    public long GaugeValue(string name, string label, string value) =>
      values.GetValueOrDefault($"{name}|{label}={value}");

    private void RecordTags(Instrument instrument, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
      var instrumentLabels = labels.GetOrAdd(instrument.Name, _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal));
      foreach (var tag in tags)
        instrumentLabels.TryAdd(tag.Key, 0);
    }

    private static string ValueKey(string name, ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
      tags.Length == 0 ? name : $"{name}|{string.Join("|", tags.ToArray().Select(tag => $"{tag.Key}={tag.Value}"))}";

    public void Dispose()
    {
      Metrics.Dispose();
      Listener.Dispose();
    }
  }

  private sealed class ThrowingMetrics : IAersMetrics
  {
    private static void Throw() => throw new InvalidOperationException("instrumentation failure");
    public void RecordAgentRegistered() => Throw();
    public void RecordAgentDeregistered() => Throw();
    public void RecordAuthenticationFailure(string scheme, string reason) => Throw();
    public void RecordPolicyRejection(string code) => Throw();
    public void RecordTaskCreated(int depth) => Throw();
    public void RecordTaskTerminal(string status, string? errorCode, double lifetimeSeconds) => Throw();
    public void RecordTaskDispatch(double durationSeconds) => Throw();
    public void RecordRelayFailure(string kind) => Throw();
    public void RecordResultRedelivered() => Throw();
    public void RecordHubMessage(string type, string outcome) => Throw();
    public void RecordThrottleRejection(string kind) => Throw();
    public void SetHubConnections(long count) => Throw();
    public void SetInstanceUp(long value) => Throw();
    public void SetDependencyUp(string dependency, bool isUp) => Throw();
    public void SetActiveTaskCount(string status, long count) => Throw();
  }

  private sealed class FakeHealthChecker(bool healthy) : IDependencyHealthChecker
  {
    public int Calls { get; private set; }
    public Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default)
    {
      Calls++;
      return Task.FromResult(healthy);
    }

    public Task<DependencyHealthStatus> GetDependencyHealthAsync(CancellationToken cancellationToken = default) =>
      Task.FromResult(new DependencyHealthStatus(healthy, healthy));
  }

  private sealed class FakeInstanceLiveness(bool alive) : IInstanceLiveness
  {
    public int Calls { get; private set; }
    public Task<bool> IsAliveAsync(string instanceId, CancellationToken cancellationToken = default)
    {
      Calls++;
      return Task.FromResult(alive);
    }

    public Task MarkAliveAsync(string instanceId, TimeSpan ttl, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task RemoveAsync(string instanceId, CancellationToken cancellationToken = default) => Task.CompletedTask;
  }
}
