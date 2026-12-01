using System.Text.Json;
using AERS.AgentClient;
using AERS.ReferenceAgents;
using Infrastructure.Validation;
using Xunit;

namespace AERS.UnitTests.JobHunt;

internal static class JobHuntTestSupport
{
  private static readonly JsonSchemaInputValidator Validator = new();

  public static InProcessMesh AllAgents() => new(
    new CompanyResearchAgent(),
    new CvAnalysisAgent(),
    new JobSearchAgent(),
    new RecommendationAgent());

  public static int Violations(JsonElement schema, JsonElement instance) => Validator.Validate(schema, instance).Count;

  public static JsonElement Output(InvocationResult result)
  {
    Assert.Equal("completed", result.Status);
    return result.Output!.Value;
  }

  public static string[] JobIds(JsonElement output, string property) =>
    output.GetProperty(property).EnumerateArray().Select(item => item.GetProperty("jobId").GetString()!).ToArray();

  public static string ExamplesDirectory()
  {
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null)
    {
      var candidate = Path.Combine(directory.FullName, "agents", "jobhunt", "examples");
      if (Directory.Exists(candidate))
        return candidate;
      directory = directory.Parent;
    }

    throw new DirectoryNotFoundException($"Could not locate agents/jobhunt/examples from '{AppContext.BaseDirectory}'.");
  }

  public static JsonElement ReadExample(string fileName) =>
    InProcessMesh.Parse(File.ReadAllText(Path.Combine(ExamplesDirectory(), fileName)));

  public static TaskOutcome Completed(string json) => new("completed", InProcessMesh.Parse(json), null);

  public static TaskOutcome Failed(string code, string? detailsJson = null) =>
    new("failed", null, new TaskError(code, code, detailsJson is null ? null : InProcessMesh.Parse(detailsJson)));
}
