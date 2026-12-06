using AERS.AgentClient;

namespace AERS.ReferenceAgents;

/// <summary>
/// <c>analyze_cv</c>: extracts fixture skills from the CV text.
/// With a job description that mentions known skills the score is the share of those skills found in the CV;
/// otherwise it is the number of CV skills as a percentage of ten, capped at 100.
/// </summary>
public sealed class CvAnalysisAgent : IReferenceAgent
{
  public const string Capability = "analyze_cv";

  public string Key => "cv-analysis";

  public AgentCardSubmission Card { get; } = ReferenceResources.ReadCard("cv-analysis");

  public Func<TaskInvocation, Task<InvocationResult>> CreateHandler(AgentCallContext context) =>
    invocation =>
    {
      context.Trace?.RecordInvocation(Key, invocation);
      if (!InputReader.TryGetString(invocation.Input, "cvText", out var cvText))
        return Task.FromResult(AgentResults.Validation("cvText must be a non-empty string."));

      var fixtures = JobHuntFixtures.Instance;
      var cvSkills = fixtures.FindSkills(cvText);
      var jobDescription = InputReader.OptionalString(invocation.Input, "jobDescription");
      IReadOnlyList<string> requiredSkills = jobDescription is null ? Array.Empty<string>() : fixtures.FindSkills(jobDescription);

      string[] matched;
      string[] missing;
      int score;
      if (requiredSkills.Count > 0)
      {
        matched = requiredSkills.Where(skill => cvSkills.Contains(skill, StringComparer.Ordinal)).ToArray();
        missing = requiredSkills.Where(skill => !cvSkills.Contains(skill, StringComparer.Ordinal)).ToArray();
        score = (int)Math.Round(100.0 * matched.Length / requiredSkills.Count, MidpointRounding.AwayFromZero);
      }
      else
      {
        matched = cvSkills.ToArray();
        missing = [];
        score = Math.Min(100, (int)Math.Round(100.0 * matched.Length / 10, MidpointRounding.AwayFromZero));
      }

      return Task.FromResult(AgentResults.Completed(new { score, matchedSkills = matched, missingSkills = missing }));
    };
}
