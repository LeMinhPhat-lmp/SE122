namespace API.Middleware;

public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
  public Task InvokeAsync(HttpContext context)
  {
    context.Response.OnStarting(() =>
    {
      context.Response.Headers.XContentTypeOptions = "nosniff";
      context.Response.Headers.CacheControl = "no-store";
      return Task.CompletedTask;
    });

    return next(context);
  }
}
