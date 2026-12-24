using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Reflection;
using Application.Constants;
using Application.Interfaces.Observability;

namespace Infrastructure.Observability;

public sealed class AersMetrics : IAersMetrics, IDisposable
{
  public const string MeterName = "Aers";
  public static IReadOnlyList<double> DurationBuckets { get; } =
    Array.AsReadOnly(new double[] { 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60 });
  public static IReadOnlyList<double> DepthBuckets { get; } =
    Array.AsReadOnly(new double[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 });
  private static readonly HashSet<string> KnownErrorCodes = typeof(ErrorCodes)
    .GetFields(BindingFlags.Public | BindingFlags.Static)
    .Where(field => field.IsLiteral && field.FieldType == typeof(string))
    .Select(field => (string)field.GetRawConstantValue()!)
    .ToHashSet(StringComparer.Ordinal);

  private readonly Meter meter;
  private readonly Counter<long> agentsRegistered;
  private readonly Counter<long> agentsDeregistered;
  private readonly Counter<long> authFailures;
  private readonly Counter<long> policyRejections;
  private readonly Counter<long> tasksCreated;
  private readonly Counter<long> tasksTerminal;
  private readonly Counter<long> relayFailures;
  private readonly Counter<long> resultsRedelivered;
  private readonly Counter<long> hubMessages;
  private readonly Counter<long> throttleRejections;
  private readonly Histogram<double> taskLifetime;
  private readonly Histogram<double> taskDispatchDuration;
  private readonly Histogram<long> taskDepth;
  private readonly ConcurrentDictionary<string, long> activeTaskCounts = new(StringComparer.Ordinal);
  private readonly TimeProvider timeProvider;
  private long hubConnections;
  private long instanceUp;
  private long postgresUp;
  private long redisUp;
  private long dependencyCacheUpdatedAtTicks;
  private readonly string version;
  private readonly string commit;

  public AersMetrics(TimeProvider timeProvider)
  {
    this.timeProvider = timeProvider;
    var informationalVersion = typeof(AersMetrics).Assembly
      .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
    var versionParts = informationalVersion.Split('+', 2);
    version = versionParts[0];
    commit = Environment.GetEnvironmentVariable("GIT_COMMIT")
      ?? (versionParts.Length == 2 ? versionParts[1] : "unknown");

    meter = new Meter(MeterName, version);
    agentsRegistered = meter.CreateCounter<long>("aers.agents.registered", "1", "Agents registered.");
    agentsDeregistered = meter.CreateCounter<long>("aers.agents.deregistered", "1", "Agents deregistered.");
    authFailures = meter.CreateCounter<long>("aers.auth.failures", "1", "Authentication failures.");
    policyRejections = meter.CreateCounter<long>("aers.policy.rejections", "1", "Requests rejected by task policy.");
    tasksCreated = meter.CreateCounter<long>("aers.tasks.created", "1", "Tasks created.");
    tasksTerminal = meter.CreateCounter<long>("aers.tasks.terminal", "1", "Tasks reaching a terminal state.");
    relayFailures = meter.CreateCounter<long>("aers.relay.failures", "1", "Relay delivery failures.");
    resultsRedelivered = meter.CreateCounter<long>("aers.results.redelivered", "1", "Terminal results redelivered.");
    hubMessages = meter.CreateCounter<long>("aers.hub.messages", "1", "Hub messages received.");
    throttleRejections = meter.CreateCounter<long>("aers.throttle.rejections", "1", "Requests rejected by throttling.");
    taskLifetime = meter.CreateHistogram<double>("aers.task.lifetime", "s", "Time from task creation to terminal state.");
    taskDispatchDuration = meter.CreateHistogram<double>("aers.task.dispatch.duration", "s", "Time spent dispatching a task.");
    taskDepth = meter.CreateHistogram<long>("aers.task.depth", "1", "Task recursion depth.");
    meter.CreateObservableGauge("aers.hub.connections", () => Volatile.Read(ref hubConnections), "1", "Open hub connections on this instance.");
    meter.CreateObservableGauge("aers.instance.up", () => Volatile.Read(ref instanceUp), "1", "Whether this instance is accepting requests.");
    meter.CreateObservableGauge<long>("aers.dependency.up", ObserveDependencies, "1", "Whether a dependency is reachable.");
    meter.CreateObservableGauge<long>("aers.tasks.active", ObserveActiveTasks, "1", "Active task count by status.");
    meter.CreateObservableGauge("aers.build.info", ObserveBuild, "1", "Build identity.");
  }

  public void RecordAgentRegistered() => agentsRegistered.Add(1);
  public void RecordAgentDeregistered() => agentsDeregistered.Add(1);

  public void RecordAuthenticationFailure(string scheme, string reason)
  {
    var normalizedScheme = scheme switch
    {
      "api_key" => "api_key",
      "registration_key" => "registration_key",
      _ => "hub"
    };
    var normalizedReason = reason switch
    {
      "missing" => "missing",
      "revoked" => "revoked",
      "throttled" => "throttled",
      _ => "invalid"
    };
    authFailures.Add(1, new KeyValuePair<string, object?>("scheme", normalizedScheme), new KeyValuePair<string, object?>("reason", normalizedReason));
  }

  public void RecordPolicyRejection(string code) =>
    policyRejections.Add(1, new KeyValuePair<string, object?>("code", NormalizeErrorCode(code)));

  public void RecordTaskCreated(int depth)
  {
    tasksCreated.Add(1);
    taskDepth.Record(depth);
  }

  public void RecordTaskTerminal(string status, string? errorCode, double lifetimeSeconds)
  {
    var normalizedStatus = status == "completed" ? "completed" : "failed";
    var normalizedErrorCode = errorCode is null ? "none" : NormalizeErrorCode(errorCode);
    tasksTerminal.Add(1, new KeyValuePair<string, object?>("status", normalizedStatus), new KeyValuePair<string, object?>("error_code", normalizedErrorCode));
    taskLifetime.Record(Math.Max(0, lifetimeSeconds), new KeyValuePair<string, object?>("status", normalizedStatus));
  }

  public void RecordTaskDispatch(double durationSeconds) => taskDispatchDuration.Record(Math.Max(0, durationSeconds));

  public void RecordRelayFailure(string kind)
  {
    var normalized = kind switch
    {
      "invoke" => "invoke",
      "result" => "result",
      "status" => "status",
      _ => "redelivery"
    };
    relayFailures.Add(1, new KeyValuePair<string, object?>("kind", normalized));
  }

  public void RecordResultRedelivered() => resultsRedelivered.Add(1);

  public void RecordHubMessage(string type, string outcome)
  {
    var normalizedType = type switch
    {
      "create" => "create",
      "result" => "result",
      "status" => "status",
      "ack" => "ack",
      "whoami" => "whoami",
      _ => null
    };
    if (normalizedType is null)
      return;

    var normalizedOutcome = outcome switch
    {
      "ok" => "ok",
      "throttled" => "throttled",
      _ => "error"
    };
    hubMessages.Add(1, new KeyValuePair<string, object?>("type", normalizedType), new KeyValuePair<string, object?>("outcome", normalizedOutcome));
  }

  public void RecordThrottleRejection(string kind)
  {
    var normalized = kind switch
    {
      "auth" => "auth",
      "rate_limit" => "rate_limit",
      _ => "hub"
    };
    throttleRejections.Add(1, new KeyValuePair<string, object?>("kind", normalized));
  }

  public void SetHubConnections(long count) => Volatile.Write(ref hubConnections, Math.Max(0, count));
  public void SetInstanceUp(long value) => Volatile.Write(ref instanceUp, value == 0 ? 0 : 1);

  public void SetDependencyUp(string dependency, bool isUp)
  {
    var value = isUp ? 1L : 0L;
    switch (dependency)
    {
      case "postgres":
        Volatile.Write(ref postgresUp, value);
        Volatile.Write(ref dependencyCacheUpdatedAtTicks, timeProvider.GetUtcNow().UtcDateTime.Ticks);
        break;
      case "redis":
        Volatile.Write(ref redisUp, value);
        Volatile.Write(ref dependencyCacheUpdatedAtTicks, timeProvider.GetUtcNow().UtcDateTime.Ticks);
        break;
    }
  }

  public void SetActiveTaskCount(string status, long count)
  {
    if (status is not ("submitted" or "working"))
      return;

    activeTaskCounts[status] = Math.Max(0, count);
  }

  private IEnumerable<Measurement<long>> ObserveDependencies()
  {
    var cacheAgeTicks = timeProvider.GetUtcNow().UtcDateTime.Ticks - Volatile.Read(ref dependencyCacheUpdatedAtTicks);
    var isFresh = cacheAgeTicks is >= 0 and <= TimeSpan.TicksPerSecond * 5;
    yield return new Measurement<long>(isFresh ? Volatile.Read(ref postgresUp) : 0, new KeyValuePair<string, object?>("dependency", "postgres"));
    yield return new Measurement<long>(isFresh ? Volatile.Read(ref redisUp) : 0, new KeyValuePair<string, object?>("dependency", "redis"));
  }

  private IEnumerable<Measurement<long>> ObserveActiveTasks()
  {
    yield return new Measurement<long>(activeTaskCounts.GetValueOrDefault("submitted"), new KeyValuePair<string, object?>("status", "submitted"));
    yield return new Measurement<long>(activeTaskCounts.GetValueOrDefault("working"), new KeyValuePair<string, object?>("status", "working"));
  }

  private Measurement<long> ObserveBuild() =>
    new(1, new KeyValuePair<string, object?>("version", version), new KeyValuePair<string, object?>("commit", commit));

  private static string NormalizeErrorCode(string code) => KnownErrorCodes.Contains(code) ? code : ErrorCodes.InternalError;

  public void Dispose() => meter.Dispose();
}
