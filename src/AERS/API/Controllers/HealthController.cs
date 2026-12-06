using Application.Interfaces.Runtime;
using Application.Options;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace API.Controllers;

[ApiController]
[Route("health")]
public sealed class HealthController(IDependencyHealthChecker healthChecker, IOptions<InstanceOptions> instanceOptions) : ControllerBase
{
  // No credential required. Returns 200 when PostgreSQL and Redis are reachable, otherwise 503 (spec section 2.3).
  // Both answers name the instance that served the request (contract A88).
  [HttpGet]
  public async Task<IActionResult> GetAsync(CancellationToken cancellationToken)
  {
    var healthy = await healthChecker.IsHealthyAsync(cancellationToken);
    return healthy
      ? Ok(new { status = "healthy", instance = instanceOptions.Value.Id })
      : StatusCode(StatusCodes.Status503ServiceUnavailable, new { status = "unhealthy", instance = instanceOptions.Value.Id });
  }
}
