namespace AERS.DummyAgent.Core.Chaos;

/// <summary>
/// Container control for the failure scenarios of Week 12 (contract A93, task T-10). The service names are the compose service
/// names; an AERS instance id equals its service name (<c>aers-1</c>, <c>aers-2</c>).
/// </summary>
public interface IChaos
{
  /// <summary>Returns null when the compose stack can be controlled, otherwise a short reason (docker missing, stack not running).</summary>
  Task<string?> CheckAvailableAsync(CancellationToken cancellationToken);

  /// <summary>Kills the service container abruptly (SIGKILL): no graceful shutdown, no clean-up.</summary>
  Task KillInstanceAsync(string service, CancellationToken cancellationToken);

  /// <summary>Starts a stopped service and waits until its container is healthy.</summary>
  Task StartInstanceAsync(string service, CancellationToken cancellationToken);

  /// <summary>Restarts Redis (its data is lost: the compose Redis has no persistence) and waits until it is healthy.</summary>
  Task RestartRedisAsync(CancellationToken cancellationToken);
}
