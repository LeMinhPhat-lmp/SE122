using System.Security.Claims;
using System.Text.Encodings.Web;
using Application.Interfaces.Repositories;
using Application.Interfaces.Observability;
using Application.Interfaces.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace API.Authentication;

/// <summary>X-Api-Key: the agent identity is always derived from the credential (Protocol Spec sections 8.1 and 8.2).</summary>
public sealed class ApiKeyAuthenticationHandler(
  IOptionsMonitor<AuthenticationSchemeOptions> options,
  ILoggerFactory logger,
  UrlEncoder encoder,
  IApiKeyService apiKeyService,
  IUnitOfWork unitOfWork,
  AuthFailureLogLimiter logLimiter,
  IAersMetrics metrics,
  Application.Interfaces.Security.IAuthFailureThrottle authFailureThrottle,
  Application.Logging.DependencyLogLimiter dependencyLogLimiter)
  : AgentAuthenticationHandlerBase(options, logger, encoder, logLimiter, metrics, authFailureThrottle, dependencyLogLimiter)
{
  public const string HeaderName = "X-Api-Key";

  protected override async Task<AuthenticateResult> HandleCredentialAuthenticationAsync()
  {
    if (!Request.Headers.TryGetValue(HeaderName, out var header))
    {
      LogFailure(Missing);
      return AuthenticateResult.NoResult();
    }

    var rawKey = header.ToString();
    if (string.IsNullOrWhiteSpace(rawKey))
    {
      LogFailure(Malformed);
      return AuthenticateResult.Fail("Invalid credential.");
    }

    // Credential values (raw or hashed) must never be written to logs.
    var lookup = await unitOfWork.AgentCredentialRepository.LookupByHashAsync(apiKeyService.Hash(rawKey), Context.RequestAborted);
    if (lookup.ActiveCredential is null)
    {
      LogFailure(lookup.Revoked ? Revoked : UnknownOrRevoked);
      return AuthenticateResult.Fail("Invalid credential.");
    }

    var credential = lookup.ActiveCredential;
    var identity = new ClaimsIdentity(
      new[]
      {
        new Claim(AgentClaimTypes.AgentId, credential.AgentId.ToString()),
        new Claim(AgentClaimTypes.Domain, credential.Agent.Domain),
        new Claim(AgentClaimTypes.AuthScheme, "API_KEY")
      },
      Scheme.Name);

    return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
  }
}
