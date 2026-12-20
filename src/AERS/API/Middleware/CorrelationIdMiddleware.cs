using Application.Logging;

namespace API.Middleware;

public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
  public const string HeaderName = "X-Correlation-Id";

  public async Task InvokeAsync(HttpContext context)
  {
    var correlationId = CorrelationIdNormalizer.Normalize(
      context.Request.Headers[HeaderName].FirstOrDefault(),
      context.Request.Headers["X-Api-Key"].FirstOrDefault(),
      context.Request.Headers["X-Registration-Key"].FirstOrDefault());
    context.Response.OnStarting(() =>
    {
      context.Response.Headers[HeaderName] = correlationId;
      return Task.CompletedTask;
    });

    using var scope = logger.BeginScope(new Dictionary<string, object?> { ["CorrelationId"] = correlationId });
    await next(context);
  }
}
