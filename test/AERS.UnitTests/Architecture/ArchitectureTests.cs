using System.Reflection;
using System.Text;
using Infrastructure.Observability;
using Xunit;

namespace AERS.UnitTests.Architecture;

/// <summary>
/// Mechanical proof that AERS is a dumb relay (contract A84a, decision D11-01): the server projects contain no domain knowledge
/// and do not reference any client or agent code. These tests need no Docker and always run.
/// </summary>
public sealed class ArchitectureTests
{
  private static readonly string[] ServerProjects = ["Domain", "Application", "Infrastructure", "API"];

  private static readonly string[] ForbiddenTerms =
    ["jobhunt", "job_search", "analyze_cv", "research_company", "recommend_jobs", "search_jobs"];

  private static readonly string[] ForbiddenReferences = ["AERS.ReferenceAgents", "AERS.DummyAgent", "AERS.AgentClient", "AERS.AgentConsole"];

  private static readonly string[] ScannedExtensions = [".cs", ".csproj", ".json", ".http", ".md", ".yml", ".yaml", ".props", ".targets", ".sql"];

  // The allow-list is deliberately small (A84): configuration files, documentation, and test projects (which are outside src/AERS).
  // appsettings*.json holds environment configuration such as a cross-domain rule; docs/ is documentation, not code.
  private static bool IsAllowed(string relativePath)
  {
    var normalized = relativePath.Replace('\\', '/');
    var fileName = Path.GetFileName(normalized);
    return (fileName.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase) && fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
      || normalized.StartsWith("docs/", StringComparison.Ordinal);
  }

  private static string SolutionRoot()
  {
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null)
    {
      if (File.Exists(Path.Combine(directory.FullName, "SE122.slnx")))
        return directory.FullName;
      directory = directory.Parent;
    }

    throw new DirectoryNotFoundException($"Could not locate SE122.slnx from '{AppContext.BaseDirectory}'.");
  }

  private static IEnumerable<string> ServerFiles(string project)
  {
    var root = Path.Combine(SolutionRoot(), "src", "AERS", project);
    var separator = Path.DirectorySeparatorChar;
    return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
      .Where(path => !path.Contains($"{separator}bin{separator}") && !path.Contains($"{separator}obj{separator}"))
      .Where(path => ScannedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase));
  }

  /// <summary>Returns "file: term" for every forbidden term found (case-insensitive) in the text.</summary>
  internal static IEnumerable<string> Findings(string label, string text) =>
    ForbiddenTerms.Where(term => text.Contains(term, StringComparison.OrdinalIgnoreCase)).Select(term => $"{label}: '{term}'");

  [Fact]
  public void ServerHasNoDomainKnowledge()
  {
    var root = SolutionRoot();
    var findings = new List<string>();

    foreach (var project in ServerProjects)
    {
      var projectDirectory = Path.Combine(root, "src", "AERS", project);
      foreach (var path in ServerFiles(project))
      {
        var relative = Path.GetRelativePath(projectDirectory, path).Replace('\\', '/');
        if (IsAllowed(relative))
          continue;
        findings.AddRange(Findings($"{project}/{relative}", File.ReadAllText(path)));
      }
    }

    // The compiled assemblies: type names, member names, and string literals (UTF-16 in the #US heap, UTF-8 elsewhere).
    foreach (var assembly in ServerAssemblies())
    {
      var bytes = File.ReadAllBytes(assembly.Location);
      var utf8 = Encoding.UTF8.GetString(bytes);
      // String literals are UTF-16 and may start at an odd offset, so both alignments are decoded.
      var utf16 = Encoding.Unicode.GetString(bytes) + Encoding.Unicode.GetString(bytes, 1, bytes.Length - 1);
      var name = assembly.GetName().Name;
      foreach (var term in ForbiddenTerms)
        if (utf8.Contains(term, StringComparison.OrdinalIgnoreCase) || utf16.Contains(term, StringComparison.OrdinalIgnoreCase))
          findings.Add($"assembly {name}: '{term}'");
    }

    Assert.True(findings.Count == 0, "The server must not know any domain. Found:" + Environment.NewLine + string.Join(Environment.NewLine, findings));
  }

  [Fact]
  public void ServerProjectsDoNotReferenceClients()
  {
    var root = SolutionRoot();
    var findings = new List<string>();

    foreach (var project in ServerProjects)
    {
      var csproj = Path.Combine(root, "src", "AERS", project, $"{project}.csproj");
      var text = File.ReadAllText(csproj);
      findings.AddRange(ForbiddenReferences.Where(reference => text.Contains(reference, StringComparison.OrdinalIgnoreCase))
        .Select(reference => $"{project}.csproj references {reference}"));
    }

    foreach (var assembly in ServerAssemblies())
      findings.AddRange(assembly.GetReferencedAssemblies()
        .Where(referenced => ForbiddenReferences.Any(forbidden => referenced.Name!.StartsWith(forbidden, StringComparison.OrdinalIgnoreCase)))
        .Select(referenced => $"assembly {assembly.GetName().Name} references {referenced.Name}"));

    Assert.True(findings.Count == 0, "Server projects must not reference client or agent code:" + Environment.NewLine + string.Join(Environment.NewLine, findings));
  }

  [Fact]
  public void Scanner_FlagsAForbiddenTermAndNamesIt()
  {
    var findings = Findings("Application/Policies/TaskPolicyEvaluator.cs", "if (capability == \"JobHunt\") { }").ToList();

    Assert.Equal(["Application/Policies/TaskPolicyEvaluator.cs: 'jobhunt'"], findings);
  }

  [Fact]
  public void AllowList_IsLimitedToConfigurationAndDocs()
  {
    Assert.True(IsAllowed("appsettings.Development.json"));
    Assert.True(IsAllowed("docs/archive/week-07-demo.md"));
    Assert.False(IsAllowed("Policies/TaskPolicyEvaluator.cs"));
    Assert.False(IsAllowed("API.http"));
  }

  [Fact]
  public void ObservabilityNamesAndDimensions_AvoidDomainAndHighCardinalityFields()
  {
    var labelsAndNames = AersMetricCatalog.Descriptors
      .SelectMany(descriptor => new[] { descriptor.Name }.Concat(descriptor.Labels))
      .Concat(TaskTracer.SpanNames)
      .Concat(TaskTracer.TagNames);
    var forbiddenWords = new[] { "domain", "capability", "input" };
    var forbiddenLabels = new[] { "agentId", "taskId", "capability", "domain", "input" };

    foreach (var value in labelsAndNames)
    {
      Assert.False(forbiddenWords.Any(word => value.Contains(word, StringComparison.OrdinalIgnoreCase)), value);
      Assert.False(forbiddenLabels.Any(label => string.Equals(value, label, StringComparison.OrdinalIgnoreCase)), value);
    }
  }

  private static IEnumerable<Assembly> ServerAssemblies() =>
  [
    typeof(Domain.Entities.AgentTask).Assembly,
    typeof(Application.Constants.ErrorCodes).Assembly,
    typeof(Infrastructure.Persistences.AersDbContext).Assembly,
    typeof(Program).Assembly
  ];
}
