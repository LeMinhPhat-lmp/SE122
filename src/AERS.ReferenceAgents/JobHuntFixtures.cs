namespace AERS.ReferenceAgents;

public sealed record JobFixture(
  string JobId,
  string Title,
  string Company,
  string Location,
  IReadOnlyList<string> Tags,
  string Summary);

public sealed record CompanyFixture(string Name, string Industry, string SizeBand, string Summary, double Rating);

public sealed record SkillFixture(string Name, IReadOnlyList<string> Terms);

public sealed record LocationFixture(string Name, IReadOnlyList<string> Aliases);

/// <summary>
/// Immutable fixture data shared by the reference agents (jobs, companies, skills, locations).
/// Loaded once from embedded resources; nothing in it changes at run time.
/// </summary>
public sealed class JobHuntFixtures
{
  private static readonly Lazy<JobHuntFixtures> Shared = new(Load);

  private readonly Dictionary<string, JobFixture> jobsById;
  private readonly Dictionary<string, CompanyFixture> companiesByName;

  private JobHuntFixtures(
    IReadOnlyList<JobFixture> jobs,
    IReadOnlyList<CompanyFixture> companies,
    IReadOnlyList<SkillFixture> skills,
    IReadOnlyList<LocationFixture> locations)
  {
    Jobs = jobs;
    Companies = companies;
    Skills = skills;
    Locations = locations;
    jobsById = jobs.ToDictionary(job => job.JobId, StringComparer.Ordinal);
    companiesByName = companies.ToDictionary(company => company.Name, StringComparer.OrdinalIgnoreCase);
  }

  public static JobHuntFixtures Instance => Shared.Value;

  public IReadOnlyList<JobFixture> Jobs { get; }
  public IReadOnlyList<CompanyFixture> Companies { get; }
  public IReadOnlyList<SkillFixture> Skills { get; }
  public IReadOnlyList<LocationFixture> Locations { get; }

  public CompanyFixture? FindCompany(string name) =>
    companiesByName.GetValueOrDefault(name.Trim());

  public JobFixture? FindJob(string jobId) => jobsById.GetValueOrDefault(jobId);

  /// <summary>Lower-cases, trims and de-duplicates keywords, keeping the first occurrence order.</summary>
  public static IReadOnlyList<string> NormalizeKeywords(IEnumerable<string> keywords) =>
    keywords
      .Select(keyword => keyword.Trim().ToLowerInvariant())
      .Where(keyword => keyword.Length > 0)
      .Distinct(StringComparer.Ordinal)
      .ToArray();

  /// <summary>Number of normalized keywords that equal a tag or occur in the title (case-insensitive).</summary>
  public static int MatchCount(JobFixture job, IEnumerable<string> normalizedKeywords) =>
    normalizedKeywords.Count(keyword =>
      job.Tags.Any(tag => string.Equals(tag, keyword, StringComparison.OrdinalIgnoreCase))
      || job.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase));

  /// <summary>True when the job is in the filtered location; the filter may be a known alias such as HCMC.</summary>
  public bool MatchesLocation(JobFixture job, string filter)
  {
    var wanted = filter.Trim();
    var known = Locations.FirstOrDefault(location =>
      string.Equals(location.Name, wanted, StringComparison.OrdinalIgnoreCase)
      || location.Aliases.Any(alias => string.Equals(alias, wanted, StringComparison.OrdinalIgnoreCase)));
    return known is not null
      ? string.Equals(job.Location, known.Name, StringComparison.OrdinalIgnoreCase)
      : job.Location.Contains(wanted, StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>Names of the fixture skills that occur in the text, ordinally sorted.</summary>
  public IReadOnlyList<string> FindSkills(string text) =>
    Skills
      .Where(skill => skill.Terms.Any(term => ContainsTerm(text, term)))
      .Select(skill => skill.Name)
      .OrderBy(name => name, StringComparer.Ordinal)
      .ToArray();

  private static bool ContainsTerm(string text, string term)
  {
    var start = 0;
    while (start <= text.Length - term.Length)
    {
      var index = text.IndexOf(term, start, StringComparison.OrdinalIgnoreCase);
      if (index < 0)
        return false;
      var end = index + term.Length;
      var boundaryBefore = index == 0 || !char.IsLetterOrDigit(text[index - 1]);
      var boundaryAfter = end >= text.Length || !char.IsLetterOrDigit(text[end]);
      if (boundaryBefore && boundaryAfter)
        return true;
      start = index + 1;
    }

    return false;
  }

  private static JobHuntFixtures Load() => new(
    ReferenceResources.ReadFixture<List<JobFixture>>("jobs").OrderBy(job => job.JobId, StringComparer.Ordinal).ToArray(),
    ReferenceResources.ReadFixture<List<CompanyFixture>>("companies"),
    ReferenceResources.ReadFixture<List<SkillFixture>>("skills"),
    ReferenceResources.ReadFixture<List<LocationFixture>>("locations"));
}
