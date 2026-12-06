using System.Text.Json;
using AERS.AgentClient;
using AERS.AgentClient.Hosting;

namespace AERS.ReferenceAgents.Hosting;

/// <summary>
/// Builds an <see cref="AgentHost"/> for a reference agent and the host-side implementation of
/// <see cref="AgentCallContext"/>: child calls go through the agent's own connection, rejections become failed outcomes and
/// the id of every created child task is published to the <see cref="TraceCollector"/> (contract A83).
/// </summary>
public static class ReferenceAgentHost
{
  /// <summary>A little longer than the default task timeout, so the server decides first.</summary>
  public static readonly TimeSpan DefaultChildWait = TimeSpan.FromSeconds(330);

  /// <summary>
  /// Creates the host. <paramref name="options"/> carries the final card (name and domain may be overridden); its
  /// <c>Handlers</c> are replaced by the handler of the reference agent.
  /// </summary>
  public static AgentHost Create(
    IReferenceAgent agent,
    AgentHostOptions options,
    TraceCollector? trace = null,
    TimeSpan? childWait = null,
    Microsoft.Extensions.Logging.ILoggerFactory? loggerFactory = null)
  {
    ArgumentNullException.ThrowIfNull(agent);
    ArgumentNullException.ThrowIfNull(options);
    AgentHost? host = null;
    var wait = childWait ?? DefaultChildWait;
    var context = new AgentCallContext(
      (target, capability, input, parentTaskId, ct) =>
        CallChildAsync(host!.Connection, trace, target, capability, input, parentTaskId, wait, ct),
      (capability, ct) => FindAgentAsync(host!.Client, options.Card.Domain, host.AgentId, capability, ct),
      trace);
    var handlers = new Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>>(StringComparer.Ordinal)
    {
      [agent.Card.Capabilities[0].Name] = agent.CreateHandler(context)
    };
    host = new AgentHost(options with { Handlers = handlers }, loggerFactory);
    return host;
  }

  /// <summary>
  /// Submits a child task and waits for its outcome. A rejection at creation is returned as a failed outcome with the
  /// rejection code and details; <see cref="TraceCollector.NoteChildTask"/> is called for every call (null when rejected).
  /// </summary>
  public static async Task<TaskOutcome> CallChildAsync(
    AersAgentConnection connection,
    TraceCollector? trace,
    Guid targetAgentId,
    string capability,
    JsonElement input,
    Guid parentTaskId,
    TimeSpan wait,
    CancellationToken cancellationToken)
  {
    TaskHandle handle;
    try
    {
      handle = await connection.SubmitAsync(targetAgentId, capability, input, parentTaskId, cancellationToken);
    }
    catch (AersApiException ex)
    {
      trace?.NoteChildTask(parentTaskId, capability, null);
      return new TaskOutcome("failed", null, new TaskError(ex.Code, ex.Message, ex.Details));
    }

    trace?.NoteChildTask(parentTaskId, capability, handle.TaskId);
    return await handle.WaitAsync(wait, cancellationToken);
  }

  /// <summary>First online agent of the own domain that offers the capability, excluding the caller itself.</summary>
  public static async Task<Guid?> FindAgentAsync(
    AersClient client,
    string domain,
    Guid selfAgentId,
    string capability,
    CancellationToken cancellationToken)
  {
    var query = new AgentQuery(domain, capability, OnlineOnly: true, Limit: null);
    await foreach (var candidate in client.ListAllAgentsAsync(query, cancellationToken))
      if (candidate.AgentId != selfAgentId && candidate.Capabilities.Any(item => item.Name == capability))
        return candidate.AgentId;
    return null;
  }
}
