using System.Text.Json;
using AERS.AgentClient;

namespace AERS.ReferenceAgents;

/// <summary>
/// <c>recommend_jobs</c>: discovers Job Search and CV Analysis by capability, runs them as two parallel child tasks and ranks
/// the jobs by <c>0.6 * cvScore + 0.4 * keywordMatchPercent</c>. The company rating comes from the shared fixtures.
/// </summary>
public sealed class RecommendationAgent : IReferenceAgent
{
  public const string Capability = "recommend_jobs";
  public const int DefaultMaxResults = 5;
  private const int SearchPoolSize = 20;

  public string Key => "recommendation";

  public AgentCardSubmission Card { get; } = ReferenceResources.ReadCard("recommendation");

  public Func<TaskInvocation, Task<InvocationResult>> CreateHandler(AgentCallContext context)
  {
    var invoker = new ChildInvoker(Key, context);
    return async invocation =>
    {
      context.Trace?.RecordInvocation(Key, invocation);
      if (!InputReader.TryGetString(invocation.Input, "cvText", out var cvText))
        return AgentResults.Validation("cvText must be a non-empty string.");
      var keywords = InputReader.StringList(invocation.Input, "keywords");
      if (keywords is null)
        return AgentResults.Validation("keywords must contain at least one non-empty string.");
      var limit = InputReader.OptionalInt(invocation.Input, "maxResults") ?? DefaultMaxResults;
      if (limit < 1)
        return AgentResults.Validation("maxResults must be at least 1.");

      var searchInput = new Dictionary<string, object> { ["keywords"] = keywords, ["maxResults"] = SearchPoolSize };
      var location = InputReader.OptionalString(invocation.Input, "location");
      if (location is not null)
        searchInput["location"] = location;

      var search = invoker.CallAsync(invocation, JobSearchAgent.Capability, searchInput);
      var cv = invoker.CallAsync(invocation, CvAnalysisAgent.Capability, new { cvText });
      await Task.WhenAll(search, cv);

      // Failures are examined in ordinal order of the capability names so the reported childCode is deterministic.
      var failed = cv.Result.Failed ? cv.Result : search.Result.Failed ? search.Result : null;
      if (failed is not null)
        return AgentResults.UpstreamFailed(Capability, failed);

      var cvScore = cv.Result.Outcome.Output is { } cvOutput
        && cvOutput.TryGetProperty("score", out var scoreElement)
        && scoreElement.TryGetDouble(out var parsedScore)
          ? parsedScore
          : 0.0;
      var fixtures = JobHuntFixtures.Instance;
      var normalized = JobHuntFixtures.NormalizeKeywords(keywords);
      var recommendations = ReadJobs(search.Result.Outcome.Output)
        .Select(job =>
        {
          var fixtureJob = fixtures.FindJob(job.JobId);
          var matched = fixtureJob is null ? 0 : JobHuntFixtures.MatchCount(fixtureJob, normalized);
          var keywordPercent = 100.0 * matched / Math.Max(1, normalized.Count);
          var fit = Math.Round(0.6 * cvScore + 0.4 * keywordPercent, 1, MidpointRounding.AwayFromZero);
          return new
          {
            jobId = job.JobId,
            title = job.Title,
            company = job.Company,
            fitScore = Math.Clamp(fit, 0.0, 100.0),
            companyRating = fixtures.FindCompany(job.Company)?.Rating ?? 0.0
          };
        })
        .OrderByDescending(item => item.fitScore)
        .ThenBy(item => item.jobId, StringComparer.Ordinal)
        .Take(limit)
        .ToArray();

      return AgentResults.Completed(new { recommendations });
    };
  }

  private static List<(string JobId, string Title, string Company)> ReadJobs(JsonElement? output)
  {
    var jobs = new List<(string, string, string)>();
    if (output is not { ValueKind: JsonValueKind.Object } root
        || !root.TryGetProperty("jobs", out var array)
        || array.ValueKind != JsonValueKind.Array)
      return jobs;
    foreach (var item in array.EnumerateArray())
    {
      var jobId = item.TryGetProperty("jobId", out var id) ? id.GetString() : null;
      var title = item.TryGetProperty("title", out var titleElement) ? titleElement.GetString() : null;
      var company = item.TryGetProperty("company", out var companyElement) ? companyElement.GetString() : null;
      if (jobId is not null && title is not null && company is not null)
        jobs.Add((jobId, title, company));
    }

    return jobs;
  }
}
