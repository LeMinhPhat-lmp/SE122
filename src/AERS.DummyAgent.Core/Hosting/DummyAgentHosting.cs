using AERS.AgentClient;
using AERS.AgentClient.Hosting;
using AERS.DummyAgent.Core.Behaviors;

namespace AERS.DummyAgent.Core.Hosting;

/// <summary>A dummy behavior bound to one capability of the card.</summary>
public sealed record DummyCapabilityBinding(string Capability, DummyBehaviorOptions Behavior);

/// <summary>Builds an <see cref="AgentHost"/> whose capabilities are answered by dummy behaviors.</summary>
public static class DummyAgentHosting
{
  public static AgentHost Create(
    AgentHostOptions options,
    IReadOnlyList<DummyCapabilityBinding> bindings,
    TimeSpan childWait,
    Microsoft.Extensions.Logging.ILoggerFactory? loggerFactory = null)
  {
    AgentHost? host = null;
    var handlers = new Dictionary<string, Func<TaskInvocation, Task<InvocationResult>>>(StringComparer.Ordinal);
    foreach (var binding in bindings)
    {
      var next = binding.Behavior.NextAgentId;
      Func<TaskInvocation, CancellationToken, Task<InvocationResult>>? childCall = next is null
        ? null
        : async (child, token) =>
        {
          var handle = await host!.Connection.SubmitAsync(next.Value, child.Capability, child.Input, child.ParentTaskId, token);
          var outcome = await handle.WaitAsync(childWait, token);
          return new InvocationResult(outcome.Status, outcome.Output, outcome.Error);
        };

      // Fails fast on an unknown or incomplete behavior instead of failing on the first invocation.
      handlers[binding.Capability] = DummyCatalog.Create(
        binding.Behavior,
        disconnect: ct => host!.Connection.StopAsync(ct),
        reconnect: ct => host!.Connection.ReconnectAsync(ct),
        childCall: childCall);
    }

    host = new AgentHost(options with { Handlers = handlers }, loggerFactory);
    return host;
  }
}
