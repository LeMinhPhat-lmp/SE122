using System.Collections.Concurrent;

namespace AERS.AgentClient;

/// <summary>Keeps credentials in memory only. Used by scenarios and tests so that nothing is written to disk.</summary>
public sealed class MemoryCredentialStore : ICredentialStore
{
  private readonly ConcurrentDictionary<string, StoredCredential> credentials = new(StringComparer.Ordinal);

  public Task<StoredCredential?> LoadAsync(string agentKey, CancellationToken cancellationToken = default) =>
    Task.FromResult(credentials.TryGetValue(agentKey, out var credential) ? credential : null);

  public Task SaveAsync(string agentKey, StoredCredential credential, CancellationToken cancellationToken = default)
  {
    credentials[agentKey] = credential;
    return Task.CompletedTask;
  }

  public Task DeleteAsync(string agentKey, CancellationToken cancellationToken = default)
  {
    credentials.TryRemove(agentKey, out _);
    return Task.CompletedTask;
  }
}
