using System.Reflection;
using Application.Logging;
using Application.Interfaces.Runtime;
using Application.Options;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace API.Controllers;

[ApiController]
[Route("health")]
public sealed class HealthController(
  IDependencyHealthChecker healthChecker,
  IInstanceLiveness instanceLiveness,
  IOptions<InstanceOptions> instanceOptions,
  DependencyLogLimiter dependencyLogLimiter,
  ILogger<HealthController> logger) : ControllerBase
{
  private static readonly string Version = typeof(Program).Assembly
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

  [HttpGet("live")]
  public IActionResult Live() => Ok(Payload("healthy"));

  [HttpGet]
  [HttpGet("ready")]
  public async Task<IActionResult> ReadyAsync(CancellationToken cancellationToken) =>
    await ReadinessAsync(cancellationToken);

  private async Task<IActionResult> ReadinessAsync(CancellationToken cancellationToken)
  {
    var healthy = await healthChecker.IsHealthyAsync(cancellationToken);
    try
    {
      healthy &= await instanceLiveness.IsAliveAsync(instanceOptions.Value.Id, cancellationToken);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      healthy = false;
      if (dependencyLogLimiter.TryAcquire(DependencyLogLimiter.Redis))
        LogEvents.DependencyUnavailable(logger, DependencyLogLimiter.Redis, ex.GetType().Name);
    }

    return healthy
      ? Ok(Payload("healthy"))
      : StatusCode(StatusCodes.Status503ServiceUnavailable, Payload("unhealthy"));
  }

  private object Payload(string status) => new { status, instance = instanceOptions.Value.Id, version = Version };
}
