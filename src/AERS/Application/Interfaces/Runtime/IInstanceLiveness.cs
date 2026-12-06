namespace Application.Interfaces.Runtime;

/// <summary>
/// Which AERS instances are alive (contract A90): Redis key {prefix}instance:{id}:alive with a TTL, refreshed by the instance.
/// A connection mapping that names an instance without an alive key belongs to a dead instance and resolves to "no connection".
/// </summary>
public interface IInstanceLiveness
{
  Task<bool> IsAliveAsync(string instanceId, CancellationToken cancellationToken = default);

  Task MarkAliveAsync(string instanceId, TimeSpan ttl, CancellationToken cancellationToken = default);

  Task RemoveAsync(string instanceId, CancellationToken cancellationToken = default);
}
