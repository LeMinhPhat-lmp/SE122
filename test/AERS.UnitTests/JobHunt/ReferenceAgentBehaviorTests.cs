using System.Text.Json;
using AERS.AgentClient;
using AERS.ReferenceAgents;
using Xunit;
using static AERS.UnitTests.JobHunt.JobHuntTestSupport;

namespace AERS.UnitTests.JobHunt;

public sealed class ReferenceAgentCatalogTests
{
  [Fact]
  public void CatalogExposesTheFourAgentsByShortKey()
  {
    Assert.Equal(
      new[] { "company-research", "cv-analysis", "job-search", "recommendation" },
      ReferenceAgentCatalog.All.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray());
    foreach (var (key, factory) in ReferenceAgentCatalog.All)
      Assert.Equal(key, factory().Key);
  }

  [Theory]
  [InlineData("company-research", "research_company")]
  [InlineData("cv-analysis", "analyze_cv")]
  [InlineData("job-search", "search_jobs")]
  [InlineData("recommendation", "recommend_jobs")]
  public async Task ValidExampleCompletesWithOutputThatMatchesTheOutputSchema(string key, string capability)
  {
    var card = ReferenceAgentCatalog.All[key]().Card.Capabilities[0];
    Assert.Equal(capability, card.Name);
    var example = ReadExample($"{capability}.valid.json");
    Assert.Equal(0, Violations(card.InputSchema, example));

    var result = await AllAgents().InvokeRootAsync(capability, example);

    Assert.Equal(0, Violations(card.OutputSchema, Output(result)));
  }

  [Theory]
  [InlineData("company-research", "research_company")]
  [InlineData("cv-analysis", "analyze_cv")]
  [InlineData("job-search", "search_jobs")]
  [InlineData("recommendation", "recommend_jobs")]
  public void InvalidExamplesAreRejectedByTheInputSchema(string key, string capability)
  {
    var card = ReferenceAgentCatalog.All[key]().Card.Capabilities[0];
    var files = Directory.GetFiles(ExamplesDirectory(), $"{capability}.invalid*.json");
    Assert.True(files.Length >= 2);
    foreach (var file in files)
      Assert.True(Violations(card.InputSchema, InProcessMesh.Parse(File.ReadAllText(file))) > 0, file);
  }

  [Theory]
  [InlineData("research_company")]
  [InlineData("analyze_cv")]
  [InlineData("search_jobs")]
  [InlineData("recommend_jobs")]
  public async Task HandlersAreDeterministic(string capability)
  {
    var mesh = AllAgents();
    var example = ReadExample($"{capability}.valid.json");
    var first = Output(await mesh.InvokeRootAsync(capability, example)).GetRawText();
    for (var run = 0; run < 20; run++)
      Assert.Equal(first, Output(await mesh.InvokeRootAsync(capability, example)).GetRawText());
  }

  [Fact]
  public async Task RecommendationChainIsTracedWithDepths()
  {
    var mesh = AllAgents();
    Output(await mesh.InvokeRootAsync("recommend_jobs", ReadExample("recommend_jobs.valid.json")));

    var invocations = mesh.Trace.Invocations;
    Assert.Equal(0, invocations.Single(item => item.Capability == "recommend_jobs").Depth);
    Assert.Equal(1, invocations.Single(item => item.Capability == "search_jobs").Depth);
    Assert.Equal(1, invocations.Single(item => item.Capability == "analyze_cv").Depth);
    var research = invocations.Where(item => item.Capability == "research_company").ToList();
    Assert.InRange(research.Count, 1, JobSearchAgent.MaxEnrichedCompanies);
    Assert.All(research, item => Assert.Equal(2, item.Depth));
    Assert.All(invocations, item => Assert.Equal(invocations[0].RootTaskId, item.RootTaskId));
    Assert.Equal(mesh.Calls.Count, mesh.Trace.ChildCalls.Count);
  }
}

public sealed class CompanyResearchAgentTests
{
  [Theory]
  [InlineData("Acme")]
  [InlineData("acme")]
  [InlineData("  ACME ")]
  public async Task KnownCompanyReturnsItsFixtureProfile(string name)
  {
    var mesh = new InProcessMesh(new CompanyResearchAgent());

    var output = Output(await mesh.InvokeRootAsync("research_company", JsonSerializer.Serialize(new { companyName = name })));

    Assert.Equal("Acme", output.GetProperty("companyName").GetString());
    Assert.Equal("Technology", output.GetProperty("industry").GetString());
    Assert.Equal("medium", output.GetProperty("sizeBand").GetString());
    Assert.Equal(4.2, output.GetProperty("rating").GetDouble());
  }

  [Fact]
  public async Task UnknownCompanyCompletesWithEmptyProfile()
  {
    var mesh = new InProcessMesh(new CompanyResearchAgent());

    var output = Output(await mesh.InvokeRootAsync("research_company", """{"companyName":"Nowhere Ltd"}"""));

    Assert.Equal("Nowhere Ltd", output.GetProperty("companyName").GetString());
    Assert.Equal("Unknown", output.GetProperty("industry").GetString());
    Assert.Equal(0.0, output.GetProperty("rating").GetDouble());
    Assert.Empty(mesh.Calls);
  }

  [Fact]
  public async Task MissingCompanyNameFailsWithValidationError()
  {
    var mesh = new InProcessMesh(new CompanyResearchAgent());

    var result = await mesh.InvokeRootAsync("research_company", "{}");

    Assert.Equal("failed", result.Status);
    Assert.Equal("VALIDATION_ERROR", result.Error!.Code);
  }

  [Fact]
  public async Task LoopbackIssuesExactlyOneRecommendationChildAndPropagatesItsFailure()
  {
    var mesh = new InProcessMesh(new CompanyResearchAgent(), new RecommendationAgent())
    {
      Intercept = (capability, _) => Task.FromResult<TaskOutcome?>(capability == "recommend_jobs" ? Failed("CYCLE_DETECTED") : null)
    };

    var result = await mesh.InvokeRootAsync("research_company", """{"companyName":"Loopback Industries"}""");

    Assert.Equal("failed", result.Status);
    Assert.Equal("UPSTREAM_FAILED", result.Error!.Code);
    Assert.False(result.Error.Retryable);
    var details = result.Error.Details!.Value;
    Assert.Equal("research_company", details.GetProperty("capability").GetString());
    Assert.Equal("CYCLE_DETECTED", details.GetProperty("childCode").GetString());
    Assert.Equal(JsonValueKind.Null, details.GetProperty("childTaskId").ValueKind);
    Assert.Equal(1, mesh.Calls.Count(call => call.Capability == "recommend_jobs"));
  }

  [Fact]
  public async Task MissingRecommendationAgentFailsWithCapabilityNotFound()
  {
    var mesh = new InProcessMesh(new CompanyResearchAgent());

    var result = await mesh.InvokeRootAsync("research_company", """{"companyName":"Loopback Industries"}""");

    Assert.Equal("UPSTREAM_FAILED", result.Error!.Code);
    Assert.Equal("CAPABILITY_NOT_FOUND", result.Error.Details!.Value.GetProperty("childCode").GetString());
  }
}

public sealed class CvAnalysisAgentTests
{
  private static readonly InProcessMesh Mesh = new(new CvAnalysisAgent());

  [Fact]
  public async Task ScoreIsTheShareOfRequiredSkillsFoundInTheCv()
  {
    var output = Output(await Mesh.InvokeRootAsync("analyze_cv", new
    {
      cvText = "Backend engineer with C# and PostgreSQL experience.",
      jobDescription = "Build APIs with .NET and PostgreSQL and Docker."
    }.ToJson()));

    Assert.Equal(33, output.GetProperty("score").GetInt32());
    Assert.Equal(new[] { "PostgreSQL" }, Strings(output, "matchedSkills"));
    Assert.Equal(new[] { ".NET", "Docker" }, Strings(output, "missingSkills"));
  }

  [Fact]
  public async Task WithoutJobDescriptionScoreIsCvSkillsOverTen()
  {
    var output = Output(await Mesh.InvokeRootAsync("analyze_cv", new { cvText = "C#, SQL, Docker, Kubernetes, Git" }.ToJson()));

    Assert.Equal(50, output.GetProperty("score").GetInt32());
    Assert.Equal(new[] { "C#", "Docker", "Git", "Kubernetes", "SQL" }, Strings(output, "matchedSkills"));
    Assert.Empty(Strings(output, "missingSkills"));
  }

  [Fact]
  public async Task ScoreIsCappedAtOneHundred()
  {
    var cv = "C# Java Python Go golang Rust Docker Kubernetes AWS Azure Git Linux SQL Redis Kafka";

    var output = Output(await Mesh.InvokeRootAsync("analyze_cv", new { cvText = cv }.ToJson()));

    Assert.Equal(100, output.GetProperty("score").GetInt32());
  }

  [Fact]
  public async Task JobDescriptionWithoutKnownSkillsFallsBackToTheCvOnlyScore()
  {
    var output = Output(await Mesh.InvokeRootAsync(
      "analyze_cv", new { cvText = "C# and SQL", jobDescription = "A friendly team." }.ToJson()));

    Assert.Equal(20, output.GetProperty("score").GetInt32());
    Assert.Empty(Strings(output, "missingSkills"));
  }

  private static string[] Strings(JsonElement output, string property) =>
    output.GetProperty(property).EnumerateArray().Select(item => item.GetString()!).ToArray();
}

public sealed class JobSearchAgentTests
{
  [Fact]
  public async Task MatchingJobsAreSortedByMatchCountThenJobId()
  {
    var mesh = new InProcessMesh(new JobSearchAgent(), new CompanyResearchAgent());

    var output = Output(await mesh.InvokeRootAsync("search_jobs", """{"keywords":["dotnet","backend"],"maxResults":20}"""));

    var ids = JobIds(output, "jobs");
    var dotnetJobs = new[] { "job-001", "job-005", "job-009", "job-018", "job-022", "job-030", "job-032" };
    Assert.Equal(dotnetJobs, ids.Take(7).ToArray());
    Assert.True(ids.Length > 7);
    Assert.Equal(ids.Length, output.GetProperty("total").GetInt32());
  }

  [Fact]
  public async Task ResultsAreTruncatedButTotalCountsAllMatches()
  {
    var mesh = new InProcessMesh(new JobSearchAgent(), new CompanyResearchAgent());

    var output = Output(await mesh.InvokeRootAsync("search_jobs", """{"keywords":["dotnet"],"maxResults":3}"""));

    Assert.Equal(new[] { "job-001", "job-005", "job-009" }, JobIds(output, "jobs"));
    Assert.Equal(7, output.GetProperty("total").GetInt32());
  }

  [Fact]
  public async Task LocationAliasSelectsTheSameJobsAsTheCanonicalName()
  {
    var mesh = new InProcessMesh(new JobSearchAgent(), new CompanyResearchAgent());

    var alias = Output(await mesh.InvokeRootAsync("search_jobs", """{"keywords":["backend"],"location":"HCMC"}"""));
    var canonical = Output(await mesh.InvokeRootAsync("search_jobs", """{"keywords":["backend"],"location":"Ho Chi Minh City"}"""));

    Assert.NotEmpty(JobIds(alias, "jobs"));
    Assert.Equal(JobIds(canonical, "jobs"), JobIds(alias, "jobs"));
    Assert.All(alias.GetProperty("jobs").EnumerateArray(), job => Assert.Equal("Ho Chi Minh City", job.GetProperty("location").GetString()));
  }

  [Fact]
  public async Task NoMatchCompletesEmptyWithoutChildCalls()
  {
    var mesh = new InProcessMesh(new JobSearchAgent(), new CompanyResearchAgent());

    var output = Output(await mesh.InvokeRootAsync("search_jobs", """{"keywords":["zzz-no-such-skill"]}"""));

    Assert.Empty(JobIds(output, "jobs"));
    Assert.Equal(0, output.GetProperty("total").GetInt32());
    Assert.Empty(mesh.Calls);
  }

  [Fact]
  public async Task EnrichmentIsSequentialAndLimitedToThreeDistinctCompanies()
  {
    var gate = new object();
    var active = 0;
    var maxActive = 0;
    var mesh = new InProcessMesh(new JobSearchAgent(), new CompanyResearchAgent());
    mesh.Intercept = async (_, _) =>
    {
      lock (gate)
        maxActive = Math.Max(maxActive, ++active);
      await Task.Delay(5);
      lock (gate)
        active--;
      return null;
    };

    var output = Output(await mesh.InvokeRootAsync("search_jobs", """{"keywords":["dotnet"],"maxResults":20}"""));

    var research = mesh.Calls.Where(call => call.Capability == "research_company").ToList();
    Assert.Equal(3, research.Count);
    Assert.Equal(1, maxActive);
    var summaries = output.GetProperty("jobs").EnumerateArray()
      .ToDictionary(job => job.GetProperty("jobId").GetString()!, job => job.GetProperty("summary").GetString()!);
    Assert.Contains("rated 4.2/5", summaries["job-001"]);
    Assert.DoesNotContain("rated", summaries["job-018"]);
  }

  [Fact]
  public async Task OrdinaryEnrichmentFailureIsSkippedAndTheSearchStillCompletes()
  {
    var mesh = new InProcessMesh(new JobSearchAgent(), new CompanyResearchAgent())
    {
      Intercept = (_, _) => Task.FromResult<TaskOutcome?>(Failed("TASK_TIMEOUT"))
    };

    var output = Output(await mesh.InvokeRootAsync("search_jobs", """{"keywords":["dotnet"],"maxResults":2}"""));

    Assert.Equal(new[] { "job-001", "job-005" }, JobIds(output, "jobs"));
    Assert.Equal("Builds APIs.", output.GetProperty("jobs")[0].GetProperty("summary").GetString());
  }

  [Fact]
  public async Task ThrowingChildCallIsTreatedAsAFailedEnrichment()
  {
    var calls = 0;
    var context = new AgentCallContext(
      (_, _, _, _, _) =>
      {
        calls++;
        throw new InvalidOperationException("boom");
      },
      (_, _) => Task.FromResult<Guid?>(Guid.NewGuid()),
      null);
    var handler = new JobSearchAgent().CreateHandler(context);

    var result = await handler(new TaskInvocation(
      Guid.NewGuid(), Guid.NewGuid(), null, 0, "search_jobs", InProcessMesh.Parse("""{"keywords":["dotnet"],"maxResults":2}"""), null));

    Assert.Equal("completed", result.Status);
    Assert.Equal(2, calls);
  }

  [Theory]
  [InlineData("CYCLE_DETECTED", null, "CYCLE_DETECTED")]
  [InlineData("DEPTH_EXCEEDED", null, "DEPTH_EXCEEDED")]
  [InlineData("UPSTREAM_FAILED", """{"capability":"research_company","childCode":"CYCLE_DETECTED","childTaskId":null}""", "UPSTREAM_FAILED")]
  public async Task ProtectionRejectionsAreNeverSwallowed(string code, string? details, string expectedChildCode)
  {
    var mesh = new InProcessMesh(new JobSearchAgent(), new CompanyResearchAgent())
    {
      Intercept = (_, _) => Task.FromResult<TaskOutcome?>(Failed(code, details))
    };

    var result = await mesh.InvokeRootAsync("search_jobs", """{"keywords":["dotnet"]}""");

    Assert.Equal("failed", result.Status);
    Assert.Equal("UPSTREAM_FAILED", result.Error!.Code);
    var failure = result.Error.Details!.Value;
    Assert.Equal("search_jobs", failure.GetProperty("capability").GetString());
    Assert.Equal(expectedChildCode, failure.GetProperty("childCode").GetString());
    Assert.Equal(1, mesh.Calls.Count);
  }
}

public sealed class RecommendationAgentTests
{
  private const string SearchOutput = """
    {"jobs":[
      {"jobId":"job-011","title":"Java Developer","company":"Initech Vietnam","location":"Hanoi","summary":"x"},
      {"jobId":"job-001","title":"Backend Engineer","company":"Acme","location":"Ho Chi Minh City","summary":"x"},
      {"jobId":"job-009","title":"Backend Developer","company":"Initech Vietnam","location":"Da Nang","summary":"x"}
    ],"total":3}
    """;

  private const string CvOutput = """{"score":80,"matchedSkills":[],"missingSkills":[]}""";

  private static readonly Guid SearchAgent = Guid.NewGuid();
  private static readonly Guid CvAgent = Guid.NewGuid();

  private static Task<Guid?> DefaultLookup(string capability, CancellationToken cancellationToken)
  {
    Guid? id = capability switch
    {
      "search_jobs" => SearchAgent,
      "analyze_cv" => CvAgent,
      _ => null
    };
    return Task.FromResult(id);
  }

  private static AgentCallContext Context(
    Func<Guid, string, JsonElement, Guid, CancellationToken, Task<TaskOutcome>> call,
    Func<string, CancellationToken, Task<Guid?>>? find = null) =>
    new(
      call,
      find ?? DefaultLookup,
      null);

  private static Task<TaskOutcome> Canned(string capability, string? searchOutput = null, string? cvOutput = null) =>
    Task.FromResult(capability == "search_jobs" ? Completed(searchOutput ?? SearchOutput) : Completed(cvOutput ?? CvOutput));

  private static TaskInvocation Invocation(string inputJson) =>
    new(Guid.NewGuid(), Guid.NewGuid(), null, 0, "recommend_jobs", InProcessMesh.Parse(inputJson), null);

  [Fact]
  public async Task JobsAreRankedByTheWeightedFormulaWithTiesBrokenByJobId()
  {
    var handler = new RecommendationAgent().CreateHandler(Context((_, capability, _, _, _) => Canned(capability)));

    var output = Output(await handler(Invocation("""{"cvText":"cv","keywords":["backend","dotnet"]}""")));

    var items = output.GetProperty("recommendations").EnumerateArray().ToList();
    Assert.Equal(new[] { "job-001", "job-009", "job-011" }, items.Select(item => item.GetProperty("jobId").GetString()!).ToArray());
    Assert.Equal(new[] { 88.0, 88.0, 68.0 }, items.Select(item => item.GetProperty("fitScore").GetDouble()).ToArray());
    Assert.Equal(4.2, items[0].GetProperty("companyRating").GetDouble());
    Assert.Equal(3.6, items[1].GetProperty("companyRating").GetDouble());
  }

  [Fact]
  public async Task MaxResultsTruncatesTheRanking()
  {
    var handler = new RecommendationAgent().CreateHandler(Context((_, capability, _, _, _) => Canned(capability)));

    var output = Output(await handler(Invocation("""{"cvText":"cv","keywords":["backend","dotnet"],"maxResults":2}""")));

    Assert.Equal(2, output.GetProperty("recommendations").GetArrayLength());
  }

  [Fact]
  public async Task BothChildTasksAreStartedBeforeEitherCompletes()
  {
    var entered = 0;
    var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var handler = new RecommendationAgent().CreateHandler(Context(async (_, capability, _, _, _) =>
    {
      if (Interlocked.Increment(ref entered) == 2)
        barrier.SetResult();
      await barrier.Task.WaitAsync(TimeSpan.FromSeconds(5));
      return (await Canned(capability));
    }));

    var result = await handler(Invocation("""{"cvText":"cv","keywords":["backend"]}"""));

    Assert.Equal("completed", result.Status);
    Assert.Equal(2, entered);
  }

  [Fact]
  public async Task ChildFailureFailsWithUpstreamFailedDetails()
  {
    var handler = new RecommendationAgent().CreateHandler(Context((_, capability, _, _, _) =>
      Task.FromResult(capability == "search_jobs" ? Failed("TASK_TIMEOUT") : Completed(CvOutput))));

    var result = await handler(Invocation("""{"cvText":"cv","keywords":["backend"]}"""));

    Assert.Equal("failed", result.Status);
    Assert.Equal("UPSTREAM_FAILED", result.Error!.Code);
    Assert.False(result.Error.Retryable);
    var details = result.Error.Details!.Value;
    Assert.Equal("recommend_jobs", details.GetProperty("capability").GetString());
    Assert.Equal("TASK_TIMEOUT", details.GetProperty("childCode").GetString());
    Assert.Equal(JsonValueKind.Null, details.GetProperty("childTaskId").ValueKind);
  }

  [Fact]
  public async Task FirstFailureInCapabilityOrderDeterminesTheChildCode()
  {
    var started = 0;
    var handler = new RecommendationAgent().CreateHandler(Context((_, capability, _, _, _) =>
    {
      Interlocked.Increment(ref started);
      return Task.FromResult(Failed(capability == "search_jobs" ? "B_SEARCH_FAILURE" : "A_CV_FAILURE"));
    }));

    var result = await handler(Invocation("""{"cvText":"cv","keywords":["backend"]}"""));

    Assert.Equal("A_CV_FAILURE", result.Error!.Details!.Value.GetProperty("childCode").GetString());
    Assert.Equal(2, started);
  }

  [Fact]
  public async Task MissingCapabilityFailsWithCapabilityNotFoundWhileTheOtherChildStillRuns()
  {
    var started = new List<string>();
    var handler = new RecommendationAgent().CreateHandler(Context(
      (_, capability, _, _, _) =>
      {
        lock (started)
          started.Add(capability);
        return Canned(capability);
      },
      (capability, _) => Task.FromResult<Guid?>(capability == "analyze_cv" ? CvAgent : null)));

    var result = await handler(Invocation("""{"cvText":"cv","keywords":["backend"]}"""));

    Assert.Equal("UPSTREAM_FAILED", result.Error!.Code);
    var details = result.Error.Details!.Value;
    Assert.Equal("CAPABILITY_NOT_FOUND", details.GetProperty("childCode").GetString());
    Assert.Equal(JsonValueKind.Null, details.GetProperty("childTaskId").ValueKind);
    Assert.Equal(new[] { "analyze_cv" }, started.ToArray());
  }

  [Fact]
  public async Task CapabilityLookupIsCachedAcrossInvocations()
  {
    var lookups = 0;
    var handler = new RecommendationAgent().CreateHandler(Context(
      (_, capability, _, _, _) => Canned(capability),
      (capability, _) =>
      {
        Interlocked.Increment(ref lookups);
        return Task.FromResult<Guid?>(capability == "search_jobs" ? SearchAgent : CvAgent);
      }));

    await handler(Invocation("""{"cvText":"cv","keywords":["backend"]}"""));
    await handler(Invocation("""{"cvText":"cv","keywords":["backend"]}"""));

    Assert.Equal(2, lookups);
  }

  [Fact]
  public async Task StaleTargetTriggersARefreshedLookupAndOneRetry()
  {
    var oldSearchAgent = Guid.NewGuid();
    var lookups = 0;
    var targets = new List<Guid>();
    var handler = new RecommendationAgent().CreateHandler(Context(
      (target, capability, _, _, _) =>
      {
        if (capability != "search_jobs")
          return Canned(capability);
        lock (targets)
          targets.Add(target);
        return Task.FromResult(target == oldSearchAgent ? Failed("TARGET_UNAVAILABLE") : Completed(SearchOutput));
      },
      (capability, _) =>
      {
        if (capability != "search_jobs")
          return Task.FromResult<Guid?>(CvAgent);
        return Task.FromResult<Guid?>(Interlocked.Increment(ref lookups) == 1 ? oldSearchAgent : SearchAgent);
      }));

    var result = await handler(Invocation("""{"cvText":"cv","keywords":["backend"]}"""));

    Assert.Equal("completed", result.Status);
    Assert.Equal(new[] { oldSearchAgent, SearchAgent }, targets.ToArray());
  }

  [Fact]
  public async Task CycleThroughTheDomainSurfacesAsUpstreamFailedAtTheRoot()
  {
    var mesh = AllAgents();

    var result = await mesh.InvokeRootAsync("recommend_jobs", """{"cvText":"Integration engineer","keywords":["loopback"]}""");

    Assert.Equal("failed", result.Status);
    Assert.Equal("UPSTREAM_FAILED", result.Error!.Code);
    var details = result.Error.Details!.Value;
    Assert.Equal("recommend_jobs", details.GetProperty("capability").GetString());
    Assert.Equal("UPSTREAM_FAILED", details.GetProperty("childCode").GetString());
    Assert.NotEqual(JsonValueKind.Null, details.GetProperty("childTaskId").ValueKind);
    var rejected = Assert.Single(mesh.Calls, call => call.Capability == "recommend_jobs");
    Assert.Equal("CYCLE_DETECTED", rejected.Outcome.Error!.Code);
  }
}

internal static class AnonymousJson
{
  public static string ToJson(this object value) => JsonSerializer.Serialize(value);
}
