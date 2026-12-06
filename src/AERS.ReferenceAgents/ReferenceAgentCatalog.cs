namespace AERS.ReferenceAgents;

/// <summary>The four JobHunt reference agents by their short keys.</summary>
public static class ReferenceAgentCatalog
{
  public static IReadOnlyDictionary<string, Func<IReferenceAgent>> All { get; } =
    new Dictionary<string, Func<IReferenceAgent>>(StringComparer.Ordinal)
    {
      ["company-research"] = () => new CompanyResearchAgent(),
      ["cv-analysis"] = () => new CvAnalysisAgent(),
      ["job-search"] = () => new JobSearchAgent(),
      ["recommendation"] = () => new RecommendationAgent()
    };
}
