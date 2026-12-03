using Application.Options;
using Microsoft.Extensions.Options;

namespace API.Middleware;

/// <summary>
/// Adds <c>X-Aers-Instance: &lt;instance id&gt;</c> to every HTTP response (contract A88), so the instance that served a request
/// is visible without scraping logs. Controlled by <c>Aers:Instance:ExposeHeader</c>.
/// </summary>
public sealed class InstanceHeaderMiddleware(RequestDelegate next, IOptions<InstanceOptions> instanceOptions)
{
  public const string HeaderName = "X-Aers-Instance";

  public Task InvokeAsync(HttpContext context)
  {
    var options = instanceOptions.Value;
    if (options.ExposeHeader)
    {
      // OnStarting runs for every response, including the ones written by the exception handler and by authentication failures.
      context.Response.OnStarting(() =>
      {
        context.Response.Headers[HeaderName] = options.Id;
        return Task.CompletedTask;
      });
    }

    return next(context);
  }
}
