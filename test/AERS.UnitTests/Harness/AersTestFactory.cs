using System.Net.Http.Json;
using System.Text.Json;
using Application.Options;
using Domain.Enums;
using Infrastructure.Options;
using Infrastructure.Persistences;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace AERS.UnitTests;

/// <summary>
/// One AERS host in-process against the shared Testcontainers PostgreSQL and Redis. The fixture owns a default factory; tests
/// that need other server settings or replaced services create a variant with its own instance id (see
/// <see cref="DiscoveryIntegrationFixture.CreateVariant"/>). Defaults follow contract section 1.10: no test waits for a
/// production default.
/// </summary>
public sealed class AersTestFactory : WebApplicationFactory<Program>
{
  public const string RegistrationKey = "integration-registration-key";

  private readonly Dictionary<string, string?> settings;
  private readonly Action<IServiceCollection>? configureServices;
  private readonly Action<ILoggingBuilder>? configureLogging;

  public AersTestFactory(
    string postgresConnectionString,
    string redisConnectionString,
    string instanceId,
    IReadOnlyDictionary<string, string?>? overrides = null,
    Action<IServiceCollection>? configureServices = null,
    Action<ILoggingBuilder>? configureLogging = null)
  {
    InstanceId = instanceId;
    this.configureServices = configureServices;
    this.configureLogging = configureLogging;
    settings = new Dictionary<string, string?>
    {
      ["Database:ConnectionString"] = postgresConnectionString,
      ["Aers:Redis:ConnectionString"] = redisConnectionString,
      ["Aers:Auth:RegistrationKeys:0"] = RegistrationKey,
      // Dedicated throttle tests opt in with a unique forwarded IP; other tests share a Redis window.
      ["Aers:Security:AuthThrottle:Enabled"] = "false",
      ["Aers:Instance:Id"] = instanceId,
      ["Aers:Policy:DomainPolicy:Mode"] = "DenyByDefault",
      ["Aers:Policy:MaxRecursionDepth"] = "3",
      ["Aers:Policy:RateLimit:WindowSeconds"] = "5",
      ["Aers:Policy:RateLimit:MaxTasksPerWindow"] = "5",
      ["Aers:Tasks:DefaultTaskTimeoutSeconds"] = "2",
      ["Aers:Tasks:TimeoutScanIntervalSeconds"] = "1",
      ["Aers:Tasks:TargetDisconnectGraceSeconds"] = "2"
    };

    if (overrides is not null)
      foreach (var (key, value) in overrides)
        settings[key] = value;
  }

  public string InstanceId { get; }

  protected override void ConfigureWebHost(IWebHostBuilder builder)
  {
    builder.UseEnvironment("Development");
    foreach (var (key, value) in settings)
      builder.UseSetting(key, value);

    if (configureServices is not null)
      builder.ConfigureTestServices(configureServices);
    if (configureLogging is not null)
      builder.ConfigureLogging(configureLogging);
  }

  public string KeyPrefix => Services.GetRequiredService<IOptions<RedisOptions>>().Value.KeyPrefix;

  public IConnectionMultiplexer Redis => Services.GetRequiredService<IConnectionMultiplexer>();

  public IDatabase RedisDb => Redis.GetDatabase();

  public AersPolicyOptions PolicyOptions => Services.GetRequiredService<IOptions<AersPolicyOptions>>().Value;

  public TaskOptions TaskOptionValues => Services.GetRequiredService<IOptions<TaskOptions>>().Value;

  public Uri HubUri => new(Server.BaseAddress, "/hubs/agent");

  public Task<RegisteredAgent> RegisterAsync(string name, string domain, params string[] capabilityNames) =>
    TestAgents.RegisterAsync(CreateClient(), name, domain, capabilityNames);

  public Task<RegisteredAgent> RegisterWithAsync(string name, string domain, params object[] capabilities) =>
    TestAgents.RegisterWithAsync(CreateClient(), name, domain, capabilities);

  /// <summary>Connects an agent over the in-process TestServer and records every envelope it receives.</summary>
  public async Task<RecordingHubClient> ConnectAsync(RegisteredAgent agent, string? apiKeyOverride = null)
  {
    var client = new RecordingHubClient(this, agent, apiKeyOverride ?? agent.ApiKey);
    await client.StartAsync();
    if (apiKeyOverride is null)
      await TestWait.UntilAsync(async () => await RedisDb.KeyExistsAsync($"{KeyPrefix}conn:{agent.AgentId:D}"), $"connection binding for {agent.AgentId:D}");
    return client;
  }

  /// <summary>Runs a read (or arrange) against PostgreSQL in its own scope. Reads use AsNoTracking at the call site.</summary>
  public async Task<T> QueryDbAsync<T>(Func<AersDbContext, Task<T>> query)
  {
    using var scope = Services.CreateScope();
    return await query(scope.ServiceProvider.GetRequiredService<AersDbContext>());
  }

  public async Task ExecuteDbAsync(Func<AersDbContext, Task> action)
  {
    using var scope = Services.CreateScope();
    await action(scope.ServiceProvider.GetRequiredService<AersDbContext>());
  }

  public Task<Domain.Entities.AgentTask?> GetTaskAsync(Guid taskId) =>
    QueryDbAsync(db => db.AgentTasks.AsNoTracking().FirstOrDefaultAsync(task => task.Id == taskId));

  public Task<List<Domain.Entities.TaskStatusHistory>> GetHistoryAsync(Guid taskId) =>
    QueryDbAsync(db => db.TaskStatusHistories.AsNoTracking().Where(entry => entry.TaskId == taskId).OrderBy(entry => entry.Id).ToListAsync());

  public Task<List<Domain.Entities.AuditEvent>> GetAuditAsync(string eventType, Guid? agentId = null, Guid? taskId = null) =>
    QueryDbAsync(db => db.AuditEvents.AsNoTracking()
      .Where(audit => audit.EventType == eventType
        && (agentId == null || audit.AgentId == agentId)
        && (taskId == null || audit.TaskId == taskId))
      .OrderBy(audit => audit.Id)
      .ToListAsync());

  /// <summary>GET with the agent's API key. The caller disposes the response.</summary>
  public async Task<HttpResponseMessage> GetAsync(string path, string? apiKey)
  {
    using var request = new HttpRequestMessage(HttpMethod.Get, path);
    if (apiKey is not null)
      request.Headers.Add("X-Api-Key", apiKey);
    return await CreateClient().SendAsync(request);
  }

  public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? apiKey, object? body = null)
  {
    using var request = new HttpRequestMessage(method, path);
    if (apiKey is not null)
      request.Headers.Add("X-Api-Key", apiKey);
    if (body is not null)
      request.Content = JsonContent.Create(body);
    return await CreateClient().SendAsync(request);
  }

  public async Task<HttpResponseMessage> DeregisterAsync(RegisteredAgent agent) =>
    await SendAsync(HttpMethod.Delete, $"agents/{agent.AgentId:D}", agent.ApiKey);

  /// <summary>
  /// Inserts a task row directly (arrange step for scenarios that cannot be produced through the hub, such as a task that is
  /// still submitted or a batch of unacknowledged results). Both agents must exist.
  /// </summary>
  public async Task<Guid> InsertTaskAsync(
    Guid callerId,
    Guid targetId,
    string capability,
    DateTimeOffset deadlineAt,
    AgentTaskStatus status = AgentTaskStatus.Submitted,
    DateTimeOffset? createdAt = null)
  {
    var id = Guid.NewGuid();
    var created = createdAt ?? DateTimeOffset.UtcNow;
    var task = Domain.Entities.AgentTask.Create(
      id, callerId, targetId, capability, JsonSerializer.SerializeToElement(new { }), null, id, 0, [callerId], deadlineAt, created);
    task.Status = status;

    if (status == AgentTaskStatus.Working)
      task.StartedAt = created;

    if (status is AgentTaskStatus.Completed or AgentTaskStatus.Failed)
    {
      task.StartedAt = created;
      task.CompletedAt = created;
      if (status == AgentTaskStatus.Completed)
        task.Output = JsonSerializer.SerializeToElement(new { seeded = true });
      else
        task.Error = new Domain.Entities.TaskError("SEEDED", "Seeded failure.", null, false);
    }

    await ExecuteDbAsync(async db =>
    {
      db.AgentTasks.Add(task);
      await db.SaveChangesAsync();
    });
    return id;
  }
}
