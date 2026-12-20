using System.Text.Encodings.Web;
using API.Extensions;
using Application.Constants;
using Application.DTOs.Result.Enums;
using Application.DTOs.Result.Responses;
using Application.Interfaces.Observability;
using Application.Interfaces.Security;
using Application.Logging;
using Application.Exceptions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace API.Authentication;

/// <summary>
/// Missing, wrong or revoked credentials all produce the same 401 AUTHENTICATION_FAILED response
/// so the cause is never revealed (Protocol Spec section 8.5).
/// </summary>
public abstract class AgentAuthenticationHandlerBase(
  IOptionsMonitor<AuthenticationSchemeOptions> options,
  ILoggerFactory logger,
  UrlEncoder encoder,
  AuthFailureLogLimiter logLimiter,
  IAersMetrics metrics,
  IAuthFailureThrottle authFailureThrottle,
  DependencyLogLimiter dependencyLogLimiter) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
  public const string Missing = "missing";
  public const string Malformed = "malformed";
  public const string Revoked = "revoked";
  public const string UnknownOrRevoked = "unknown_or_revoked";
  private const string ThrottledItem = "Aers.Auth.Throttled";

  /// <summary>
  /// ADR-W8-04: one rate limited structured warning, never the credential (raw or hashed), never a header, and nothing in the
  /// database (a flood would fill audit_events).
  /// </summary>
  protected void LogFailure(string failureClass)
  {
    var scheme = Context.Request.Path.StartsWithSegments("/hubs")
      ? "hub"
      : Scheme.Name == AuthSchemes.RegistrationKey ? "registration_key" : "api_key";
    var reason = failureClass switch
    {
      Missing => "missing",
      Revoked => "revoked",
      _ => "invalid"
    };
    metrics.TryRecord(meter => meter.RecordAuthenticationFailure(scheme, reason));

    var remoteAddress = Context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    if (!logLimiter.ShouldLog(remoteAddress, failureClass))
      return;

    LogEvents.AuthFailed(Logger, Scheme.Name, failureClass, Request.Path.Value ?? string.Empty, Request.Path.StartsWithSegments("/hubs"));
  }

  protected sealed override async Task<AuthenticateResult> HandleAuthenticateAsync()
  {
    var remoteAddress = Context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    try
    {
      var decision = await authFailureThrottle.CheckAsync(remoteAddress, Context.RequestAborted);
      if (decision.IsThrottled)
      {
        Context.Items[ThrottledItem] = decision.RetryAfterSeconds;
        var scheme = Request.Path.StartsWithSegments("/hubs") ? "hub" : Scheme.Name == AuthSchemes.RegistrationKey ? "registration_key" : "api_key";
        metrics.TryRecord(meter =>
        {
          meter.RecordAuthenticationFailure(scheme, "throttled");
          meter.RecordThrottleRejection("auth");
        });
        if (logLimiter.ShouldLog(remoteAddress, "throttled"))
          LogEvents.AuthThrottled(Logger);
        return AuthenticateResult.Fail("Authentication failed.");
      }
    }
    catch (StateStoreUnavailableException ex)
    {
      if (dependencyLogLimiter.TryAcquire(DependencyLogLimiter.Redis))
        LogEvents.DependencyUnavailable(Logger, DependencyLogLimiter.Redis, ex.GetType().Name);
    }

    var result = await HandleCredentialAuthenticationAsync();
    if (!result.Succeeded && !Context.Items.ContainsKey(ThrottledItem))
    {
      try
      {
        await authFailureThrottle.RecordFailureAsync(remoteAddress, Context.RequestAborted);
      }
      catch (StateStoreUnavailableException ex)
      {
        if (dependencyLogLimiter.TryAcquire(DependencyLogLimiter.Redis))
          LogEvents.DependencyUnavailable(Logger, DependencyLogLimiter.Redis, ex.GetType().Name);
      }
    }

    return result;
  }

  protected abstract Task<AuthenticateResult> HandleCredentialAuthenticationAsync();

  protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
  {
    if (Context.Items.TryGetValue(ThrottledItem, out var retryAfter) && retryAfter is int seconds)
    {
      Response.Headers.RetryAfter = Math.Max(1, seconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
      await Response.WriteErrorAsync(
        Result.Failure(ResultStatus.TooManyRequests, ErrorCodes.RateLimited, "The rate limit was exceeded.", (System.Text.Json.JsonElement?)null, true),
        Context.RequestAborted);
      return;
    }

    await Response.WriteErrorAsync(
      Result.Failure(ResultStatus.Unauthorized, ErrorCodes.AuthenticationFailed, "Authentication failed."),
      Context.RequestAborted);
  }
}
