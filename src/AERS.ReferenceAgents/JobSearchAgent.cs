using System.Globalization;
using System.Text.Json;
using AERS.AgentClient;

namespace AERS.ReferenceAgents;

/// <summary>
/// <c>search_jobs</c>: filters fixture jobs by keyword overlap and optional location, then enriches the job summaries of
/// up to <see cref="MaxEnrichedCompanies"/> distinct companies through sequential <c>research_company</c> child tasks.
/// An ordinary failed enrichment is skipped; a cycle or depth rejection is never swallowed.
/// </summary>
public sealed class JobSearchAgent : IReferenceAgent
{
  public const string Capability = "search_jobs";
  public const int DefaultMaxResults = 10;
  public const int MaxEnrichedCompanies = 3;

  public string Key => "job-search";

  public AgentCardSubmission Card { get; } = ReferenceResources.ReadCard("job-search");

  public Func<TaskInvocation, Task<InvocationResult>> CreateHandler(AgentCallContext context)
  {
    var invoker = new ChildInvoker(Key, context);
    return async invocation =>
    {
      context.Trace?.RecordInvocation(Key, invocation);
      var rawKeywords = InputReader.StringList(invocation.Input, "keywords");
      if (rawKeywords is null)
        return AgentResults.Validation("keywords must contain at least one non-empty string.");
      var maxResults = InputReader.OptionalInt(invocation.Input, "maxResults") ?? DefaultMaxResults;
      if (maxResults < 1)
        return AgentResults.Validation("maxResults must be at least 1.");

      var fixtures = JobHuntFixtures.Instance;
      var keywords = JobHuntFixtures.NormalizeKeywords(rawKeywords);
      var location = InputReader.OptionalString(invocation.Input, "location");
      var matches = fixtures.Jobs
        .Where(job => location is null || fixtures.MatchesLocation(job, location))
        .Select(job => (Job: job, Count: JobHuntFixtures.MatchCount(job, keywords)))
        .Where(match => match.Count > 0)
        .OrderByDescending(match => match.Count)
        .ThenBy(match => match.Job.JobId, StringComparer.Ordinal)
        .ToList();
      var page = matches.Take(maxResults).Select(match => match.Job).ToList();

      var companyNotes = new Dictionary<string, string>(StringComparer.Ordinal);
      foreach (var company in page.Select(job => job.Company).Distinct(StringComparer.Ordinal).Take(MaxEnrichedCompanies))
      {
        var child = await invoker.CallAsync(invocation, CompanyResearchAgent.Capability, new { companyName = company });
        if (child.IsProtectionFailure)
          return AgentResults.UpstreamFailed(Capability, child);
        if (!child.Failed && child.Outcome.Output is { } output)
          companyNotes[company] = Describe(output);
      }

      return AgentResults.Completed(new
      {
        jobs = page.Select(job => new
        {
          jobId = job.JobId,
          title = job.Title,
          company = job.Company,
          location = job.Location,
          summary = companyNotes.TryGetValue(job.Company, out var note) ? $"{job.Summary} {note}" : job.Summary
        }).ToArray(),
        total = matches.Count
      });
    };
  }

  private static string Describe(JsonElement profile)
  {
    var industry = profile.TryGetProperty("industry", out var industryElement) ? industryElement.GetString() : null;
    var size = profile.TryGetProperty("sizeBand", out var sizeElement) ? sizeElement.GetString() : null;
    var rating = profile.TryGetProperty("rating", out var ratingElement) && ratingElement.TryGetDouble(out var value)
      ? value.ToString("0.0", CultureInfo.InvariantCulture)
      : "n/a";
    return $"Company: {industry}, {size}, rated {rating}/5.";
  }
}
