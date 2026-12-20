namespace API.Middleware;

public sealed class MetricsEndpointAccessMiddleware(RequestDelegate next, bool enabled, string path)
{
  public async Task InvokeAsync(HttpContext context)
  {
    if (string.Equals(context.Request.Path.Value, path, StringComparison.OrdinalIgnoreCase)
      && (!enabled
        || context.Request.Headers.ContainsKey("X-Forwarded-For")
        || context.Request.Headers.ContainsKey("X-Original-For")))
    {
      context.Response.StatusCode = StatusCodes.Status404NotFound;
      return;
    }

    await next(context);
  }
}
