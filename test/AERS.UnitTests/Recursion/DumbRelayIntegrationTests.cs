using AERS.ReferenceAgents;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AERS.UnitTests.Recursion;

/// <summary>IT_W11_50 (contract A84b): after the full JobHunt chain the server only recorded relayed work.</summary>
[Collection("Discovery integration")]
public sealed class DumbRelayIntegrationTests(DiscoveryIntegrationFixture fixture)
{
  private static readonly string[] BaselineEventTypes =
    ["agent.registered", "agent.deregistered", "task.created", "task.status_changed", "policy.rejected"];

  [DockerFact]
  public async Task IT_W11_50_AuditOnlyShowsRelayedWork()
  {
    await using var h = await ChainHarness.CreateAsync(fixture);
    foreach (var key in new[] { "company-research", "cv-analysis", "job-search", "recommendation" })
      await h.StartReferenceAsync(key);
    await h.StartHopAsync(new HopSpec("caller"));

    var call = await h.CallAsync("caller", "recommendation", RecommendationAgent.Capability,
      new { cvText = "Senior C# developer with dotnet, SQL and Docker experience.", keywords = new[] { "dotnet" } });
    Assert.Equal("completed", call.Outcome.Status);

    // Tasks of the tree = the root plus every child submission the agents recorded in their trace.
    var invocations = h.Trace.Invocations;
    var childSubmissions = h.Trace.ChildCalls.Where(child => child.ChildTaskId is not null).ToList();
    var rows = await h.TerminalTreeAsync(call.TaskId, 1 + childSubmissions.Count);
    Assert.Equal(
      childSubmissions.Select(child => child.ChildTaskId!.Value).Append(call.TaskId).Order(),
      rows.Select(row => row.Id).Order());

    // AERS never creates a task on its own: the caller of every child is the agent that received the parent invocation.
    foreach (var row in rows.Where(row => row.ParentTaskId is not null))
    {
      var parentInvocation = Assert.Single(invocations, record => record.TaskId == row.ParentTaskId);
      Assert.Equal(h.IdOf(parentInvocation.Agent), row.CallerAgentId);
    }

    // Every audit event about these tasks or agents is one of the five baseline types.
    var taskIds = rows.Select(row => row.Id).ToList();
    var agentIds = new[] { "company-research", "cv-analysis", "job-search", "recommendation", "caller" }.Select(h.IdOf).ToList();
    var events = await h.Server.QueryDbAsync(db => db.AuditEvents.AsNoTracking()
      .Where(audit => (audit.TaskId != null && taskIds.Contains(audit.TaskId.Value)) || (audit.AgentId != null && agentIds.Contains(audit.AgentId.Value)))
      .ToListAsync());
    Assert.NotEmpty(events);
    Assert.All(events, audit => Assert.Contains(audit.EventType, BaselineEventTypes));

    // task.created exists once per task and always names the agent that submitted it; none was written by the server for an agent.
    var created = events.Where(audit => audit.EventType == "task.created").ToList();
    Assert.Equal(rows.Count, created.Count);
    Assert.All(created, audit => Assert.Equal(rows.Single(row => row.Id == audit.TaskId).CallerAgentId, audit.AgentId));
    Assert.DoesNotContain(events, audit => audit.EventType == "policy.rejected");
    await h.AssertInvariantsAsync(rows);
  }
}
