using AERS.AgentClient;

namespace AERS.ReferenceAgents;

/// <summary>
/// <c>research_company</c>: returns the fixture profile of a company.
/// Researching the reserved company <see cref="LoopbackCompany"/> makes it call <c>recommend_jobs</c>,
/// which closes a call cycle that AERS rejects (contract A77).
/// </summary>
public sealed class CompanyResearchAgent : IReferenceAgent
{
  public const string Capability = "research_company";
  public const string LoopbackCompany = "Loopback Industries";

  public string Key => "company-research";

  public AgentCardSubmission Card { get; } = ReferenceResources.ReadCard("company-research");

  public Func<TaskInvocation, Task<InvocationResult>> CreateHandler(AgentCallContext context)
  {
    var invoker = new ChildInvoker(Key, context);
    return async invocation =>
    {
      context.Trace?.RecordInvocation(Key, invocation);
      if (!InputReader.TryGetString(invocation.Input, "companyName", out var companyName))
        return AgentResults.Validation("companyName must be a non-empty string.");

      if (string.Equals(companyName.Trim(), LoopbackCompany, StringComparison.OrdinalIgnoreCase))
      {
        var child = await invoker.CallAsync(invocation, RecommendationAgent.Capability, new
        {
          cvText = "Integration engineer with loopback experience.",
          keywords = new[] { "loopback" },
          maxResults = 1
        });
        if (child.Failed)
          return AgentResults.UpstreamFailed(Capability, child);
      }

      var company = JobHuntFixtures.Instance.FindCompany(companyName);
      return AgentResults.Completed(new
      {
        companyName = company?.Name ?? companyName.Trim(),
        industry = company?.Industry ?? "Unknown",
        sizeBand = company?.SizeBand ?? "small",
        summary = company?.Summary ?? "No fixture data is available for this company.",
        rating = company?.Rating ?? 0.0
      });
    };
  }
}
