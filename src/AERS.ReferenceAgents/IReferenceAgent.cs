using System.Text.Json;
using AERS.AgentClient;

namespace AERS.ReferenceAgents;

/// <summary>
/// A deterministic, rule-based agent that implements one JobHunt agent card.
/// The implementation never talks to AERS directly; every outgoing call goes through <see cref="AgentCallContext"/>.
/// </summary>
public interface IReferenceAgent
{
  /// <summary>Short key used by the catalog and the console (for example <c>job-search</c>).</summary>
  string Key { get; }

  /// <summary>The registration payload of the agent (the card file under <c>agents/jobhunt</c>).</summary>
  AgentCardSubmission Card { get; }

  /// <summary>
  /// Creates the invocation handler for the single capability of the card.
  /// Every call owns its own capability cache, so two hosts never share mutable state.
  /// </summary>
  Func<TaskInvocation, Task<InvocationResult>> CreateHandler(AgentCallContext context);
}

/// <summary>
/// Everything a reference agent needs from its host.
/// </summary>
/// <param name="CallChild">
/// Submits a child task (target agent id, capability, input, parent task id) and returns its final outcome.
/// A child that is rejected at creation must be reported as a <c>failed</c> outcome carrying the rejection code.
/// When the implementation knows the id of the created child task it should publish it through
/// <see cref="TraceCollector.NoteChildTask"/> so that failures can carry <c>childTaskId</c>.
/// </param>
/// <param name="FindAgentByCapability">Resolves a capability name to the id of an online agent offering it, or null.</param>
/// <param name="Trace">Optional collector of received invocations and child calls.</param>
public sealed record AgentCallContext(
  Func<Guid, string, JsonElement, Guid, CancellationToken, Task<TaskOutcome>> CallChild,
  Func<string, CancellationToken, Task<Guid?>> FindAgentByCapability,
  TraceCollector? Trace);
