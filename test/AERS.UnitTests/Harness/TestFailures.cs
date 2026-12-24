using Application.Exceptions;
using Application.Interfaces.Policies;
using Application.Interfaces.Repositories;
using Application.Interfaces.Runtime;
using Application.Models;
using Domain.Entities;
using Domain.Enums;
using System.Text.Json;

namespace AERS.UnitTests;

/// <summary>Test doubles that simulate infrastructure failures inside a real host (replacing one registration).</summary>
internal static class TestFailures
{
  public static StateStoreUnavailableException RedisOutage() => new(new InvalidOperationException("Simulated Redis outage."));
}

/// <summary>Redis runtime state write that always fails (best effort in production code: the outcome must not change).</summary>
internal sealed class ThrowingRuntimeStateStore : ITaskRuntimeStateStore
{
  public Task SetAsync(TaskRuntimeState state, TimeSpan ttl, CancellationToken cancellationToken = default) =>
    throw TestFailures.RedisOutage();

  public Task<TaskRuntimeState?> GetAsync(Guid taskId, CancellationToken cancellationToken = default) =>
    throw TestFailures.RedisOutage();
}

/// <summary>A limiter whose Redis is down: production code is fail-closed (decision ADR-W8-01).</summary>
internal sealed class ThrowingRateLimiter : IRateLimiter
{
  public Task<RateLimitDecision> TryAcquireAsync(Guid callerAgentId, CancellationToken cancellationToken = default) =>
    throw TestFailures.RedisOutage();
}

/// <summary>Revocation publisher that does nothing, so a deregistered agent keeps its open connection (second line of defense test).</summary>
internal sealed class NoOpConnectionTerminator : IConnectionTerminator
{
  public Task TerminateAsync(Guid agentId, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public sealed class FailureSwitch
{
  private int failures;
  private int successes;

  public volatile bool Enabled;

  public int Failures => Volatile.Read(ref failures);

  public int Successes => Volatile.Read(ref successes);

  internal void RecordFailure() => Interlocked.Increment(ref failures);

  internal void RecordSuccess() => Interlocked.Increment(ref successes);
}

/// <summary>Delegates to the real repository; <see cref="ListExpiredAsync"/> throws while the switch is on (a repository failure inside the timeout worker).</summary>
internal sealed class FlakyTaskRepository(ITaskRepository inner, FailureSwitch failureSwitch) : ITaskRepository
{
  public Task<AgentTask?> GetByIdAsync(Guid taskId, bool trackChanges = false, CancellationToken cancellationToken = default) =>
    inner.GetByIdAsync(taskId, trackChanges, cancellationToken);

  public Task AddAsync(AgentTask task, CancellationToken cancellationToken = default) => inner.AddAsync(task, cancellationToken);

  public Task<bool> TryTransitionAsync(Guid taskId, AgentTaskStatus expected, AgentTaskStatus next, DateTimeOffset now,
    JsonElement? output, TaskError? error, CancellationToken cancellationToken = default) =>
    inner.TryTransitionAsync(taskId, expected, next, now, output, error, cancellationToken);

  public Task AddHistoryAsync(TaskStatusHistory entry, CancellationToken cancellationToken = default) =>
    inner.AddHistoryAsync(entry, cancellationToken);

  public async Task<IReadOnlyList<ExpiredTaskRef>> ListExpiredAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default)
  {
    if (failureSwitch.Enabled)
    {
      failureSwitch.RecordFailure();
      throw new InvalidOperationException("Simulated repository failure.");
    }

    var result = await inner.ListExpiredAsync(now, limit, cancellationToken);
    failureSwitch.RecordSuccess();
    return result;
  }

  public Task<IReadOnlyList<WorkingTaskRef>> ListWorkingByTargetAsync(Guid targetAgentId, int limit, CancellationToken cancellationToken = default) =>
    inner.ListWorkingByTargetAsync(targetAgentId, limit, cancellationToken);

  public Task<IReadOnlyList<ActiveTaskCount>> GetActiveCountsAsync(CancellationToken cancellationToken = default) =>
    inner.GetActiveCountsAsync(cancellationToken);

  public Task<IReadOnlyList<AgentTask>> ListUnacknowledgedTerminalAsync(Guid callerAgentId, int limit, CancellationToken cancellationToken = default) =>
    inner.ListUnacknowledgedTerminalAsync(callerAgentId, limit, cancellationToken);

  public Task<bool> TryAcknowledgeAsync(Guid taskId, Guid callerAgentId, DateTimeOffset now, CancellationToken cancellationToken = default) =>
    inner.TryAcknowledgeAsync(taskId, callerAgentId, now, cancellationToken);

  public Task<int> CountWorkingAsTargetAsync(Guid agentId, CancellationToken cancellationToken = default) =>
    inner.CountWorkingAsTargetAsync(agentId, cancellationToken);
}
