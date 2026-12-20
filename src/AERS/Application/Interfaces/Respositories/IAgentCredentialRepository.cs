using Domain.Entities;

namespace Application.Interfaces.Repositories;

public interface IAgentCredentialRepository : IGenericRespository<AgentCredential>
{
  Task<List<AgentCredential>> ListByAgentIdAsync(Guid agentId, bool trackChanges = false, CancellationToken cancellationToken = default);

  /// <summary>Looks up a hash and distinguishes an active credential, a revoked credential, and an unknown hash.</summary>
  Task<AgentCredentialLookup> LookupByHashAsync(string apiKeyHash, CancellationToken cancellationToken = default);
}

public sealed record AgentCredentialLookup(AgentCredential? ActiveCredential, bool Revoked);
