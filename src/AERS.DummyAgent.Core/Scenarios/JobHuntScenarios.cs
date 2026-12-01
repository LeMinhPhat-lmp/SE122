using System.Text.Json;
using System.Text.Json.Nodes;
using AERS.AgentClient;
using AERS.AgentClient.Hosting;
using AERS.ReferenceAgents;

namespace AERS.DummyAgent.Core.Scenarios;

/// <summary>Scenarios with the real JobHunt reference agents, hosted in-process in a unique domain.</summary>
internal static class JobHuntScenarios
{
  private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
  private static readonly string[] AllKeys = ["company-research", "cv-analysis", "job-search", "recommendation"];

  public static IEnumerable<IScenario> All()
  {
    yield return new DelegateScenario("jobhunt-register", "The four JobHunt cards register and are discovered by domain with their schemas.", [], Register);
    yield return new DelegateScenario("jobhunt-search", "search_jobs returns schema-valid, deterministic results enriched by Company Research.", [], Search);
    yield return new DelegateScenario("jobhunt-recommend", "recommend_jobs runs two parallel child tasks and returns schema-valid, deterministic results.", [], Recommend);
    yield return new DelegateScenario("jobhunt-loopback", "Researching Loopback Industries closes a cycle that reaches the root as UPSTREAM_FAILED.",
      ["MaxRecursionDepth >= 3 (demo profile: 3)"], Loopback);
  }

  private static async Task<List<ScenarioAgent>> StartAsync(ScenarioRun run, TraceCollector? trace, params string[] keys)
  {
    var started = new List<ScenarioAgent>();
    foreach (var key in keys)
      started.Add(await run.StartReferenceAgentAsync(ReferenceAgentCatalog.All[key](), trace));
    return started;
  }

  private static async Task<string> Register(ScenarioRun run, CancellationToken ct)
  {
    var agents = await StartAsync(run, null, AllKeys);
    var expected = AllKeys.Select(key => ReferenceAgentCatalog.All[key]().Card).ToList();

    var found = new List<AgentCard>();
    await foreach (var card in agents[0].Client.ListAllAgentsAsync(new AgentQuery(run.Domain, null, false, null), ct))
      found.Add(card);
    run.Step($"discovery by domain {run.Domain} returned {found.Count} agents");
    run.Expect(found.Count == 4, $"discovery returns 4 agents (was {found.Count})");

    foreach (var card in expected)
    {
      var match = found.SingleOrDefault(item => item.Name == card.Name)
        ?? throw new ScenarioFailedException($"Expectation failed: discovery lists '{card.Name}'.");
      var capability = card.Capabilities[0];
      run.Expect(match.Capabilities.Count == 1 && match.Capabilities[0].Name == capability.Name, $"{card.Name} offers {capability.Name}");
      run.Expect(Same(match.Capabilities[0].InputSchema, capability.InputSchema), $"{capability.Name} inputSchema equals the card");
      run.Expect(Same(match.Capabilities[0].OutputSchema, capability.OutputSchema), $"{capability.Name} outputSchema equals the card");
      run.Step($"{card.Name}: {capability.Name}");
    }

    foreach (var agent in agents)
    {
      var detail = await agents[0].Client.GetAgentAsync(agent.Id, ct);
      run.Expect(detail.RuntimeStatus.Status == "online", $"{agent.Name} is online (was {detail.RuntimeStatus.Status})");
    }

    return "4 reference agents registered and discovered: " + string.Join(", ", expected.Select(card => $"{card.Name} ({card.Capabilities[0].Name})"));
  }

  private static async Task<string> Search(ScenarioRun run, CancellationToken ct)
  {
    await StartAsync(run, null, "company-research", "job-search");
    var caller = await run.StartAgentAsync("caller", ScenarioHandlers.Only("probe", ScenarioHandlers.Echo()));
    var target = await FindAsync(run, caller, "search_jobs");
    var card = new JobSearchAgent().Card.Capabilities[0];
    var input = new { keywords = new[] { "dotnet", "backend" }, location = "Ho Chi Minh City", maxResults = 5 };

    var first = await CallAsync(run, caller, target, "search_jobs", input);
    var second = await CallAsync(run, caller, target, "search_jobs", input);
    run.Expect(first.GetRawText() == second.GetRawText(), "two identical calls give identical output (determinism)");
    Conform(run, card, first);

    var jobs = first.GetProperty("jobs");
    run.Expect(jobs.GetArrayLength() is > 0 and <= 5, $"1 to 5 jobs (was {jobs.GetArrayLength()})");
    run.Expect(first.GetProperty("total").GetInt32() >= jobs.GetArrayLength(), "total counts at least the returned jobs");
    run.Expect(jobs.EnumerateArray().Any(job => job.GetProperty("summary").GetString()!.Contains("Company:", StringComparison.Ordinal)),
      "at least one summary carries the Company Research note");
    run.Step($"{jobs.GetArrayLength()} jobs, total {first.GetProperty("total").GetInt32()}, output valid and identical on the second call");
    return $"search_jobs returned {jobs.GetArrayLength()} schema-valid jobs enriched by Company Research; the second call was identical.";
  }

  private static async Task<string> Recommend(ScenarioRun run, CancellationToken ct)
  {
    var trace = new TraceCollector();
    await StartAsync(run, trace, AllKeys);
    var caller = await run.StartAgentAsync("caller", ScenarioHandlers.Only("probe", ScenarioHandlers.Echo()));
    var target = await FindAsync(run, caller, "recommend_jobs");
    var card = new RecommendationAgent().Card.Capabilities[0];
    var input = new { cvText = "Backend engineer with C# and PostgreSQL experience.", keywords = new[] { "backend" }, location = "HCMC", maxResults = 3 };

    var first = await CallAsync(run, caller, target, "recommend_jobs", input);
    var children = trace.ChildCalls.Where(item => item.Capability is "search_jobs" or "analyze_cv").ToList();
    var second = await CallAsync(run, caller, target, "recommend_jobs", input);
    run.Expect(first.GetRawText() == second.GetRawText(), "two identical calls give identical output (determinism)");
    Conform(run, card, first);

    var recommendations = first.GetProperty("recommendations");
    run.Expect(recommendations.GetArrayLength() is > 0 and <= 3, $"1 to 3 recommendations (was {recommendations.GetArrayLength()})");
    var scores = recommendations.EnumerateArray().Select(item => item.GetProperty("fitScore").GetDouble()).ToList();
    run.Expect(scores.SequenceEqual(scores.OrderByDescending(score => score)), "recommendations are ordered by fitScore");

    var parents = trace.Invocations.Where(item => item.Capability == "recommend_jobs").Select(item => item.TaskId).ToList();
    var firstRun = children.Where(item => item.ParentTaskId == parents[0]).ToList();
    run.Expect(firstRun.Select(item => item.Capability).Order().SequenceEqual(["analyze_cv", "search_jobs"]),
      "Recommendation created one child for Job Search and one for CV Analysis");
    run.Expect(firstRun.All(item => item.ChildTaskId is not null && item.ErrorCode is null), "both children were created and succeeded");
    var depths = trace.Invocations.Where(item => item.ParentTaskId == parents[0]).Select(item => item.Depth).Distinct().ToList();
    run.Expect(depths.SequenceEqual([1]), "both children ran at depth 1 as siblings of the same parent");
    run.Step($"{recommendations.GetArrayLength()} recommendations; two sibling children at depth 1");
    return $"recommend_jobs returned {recommendations.GetArrayLength()} ordered, schema-valid recommendations through two parallel child tasks; the second call was identical.";
  }

  private static async Task<string> Loopback(ScenarioRun run, CancellationToken ct)
  {
    var trace = new TraceCollector();
    var agents = await StartAsync(run, trace, AllKeys);
    var caller = await run.StartAgentAsync("caller", ScenarioHandlers.Only("probe", ScenarioHandlers.Echo()));
    var target = await FindAsync(run, caller, "recommend_jobs");

    var handle = await run.SubmitAsync(caller, target, "recommend_jobs",
      new { cvText = "Integration engineer with loopback experience.", keywords = new[] { "loopback" }, maxResults = 2 });
    run.Step($"caller submitted recommend_jobs {ScenarioRun.Short(handle.TaskId)} with keyword loopback");
    var outcome = await run.AwaitAsync(handle, Wait, "the loopback chain");
    run.Expect(outcome.Status == "failed" && outcome.Error?.Code == "UPSTREAM_FAILED",
      $"the root task failed with UPSTREAM_FAILED (was {outcome.Status} {outcome.Error?.Code})");

    var readers = agents.Append(caller).ToList();
    var levels = new List<TaskQueryResult>();
    var current = handle.TaskId;
    string? childCode;
    while (true)
    {
      var query = await run.ReadTaskAsync(readers, current);
      levels.Add(query);
      run.Expect(query.Status == "failed" && query.Error?.Code == "UPSTREAM_FAILED", $"level {levels.Count} ({query.Capability}) failed UPSTREAM_FAILED (was {query.Status} {query.Error?.Code})");
      run.Expect(levels.Count <= 6, "the chain of failures ends");
      childCode = run.Detail(query.Error!.Details, "childCode", $"level {levels.Count}").GetString();
      var child = run.Detail(query.Error.Details, "childTaskId", $"level {levels.Count}");
      run.Step($"level {levels.Count}: {query.Capability} failed, childCode {childCode}, childTaskId {(child.ValueKind == JsonValueKind.Null ? "null" : ScenarioRun.Short(Guid.Parse(child.GetString()!)))}");
      if (child.ValueKind == JsonValueKind.Null)
        break;
      current = Guid.Parse(child.GetString()!);
    }

    run.Expect(childCode == "CYCLE_DETECTED", $"the root cause is CYCLE_DETECTED (was {childCode}; MaxRecursionDepth must be at least 3)");
    run.Expect(levels.Select(item => item.Capability).SequenceEqual(["recommend_jobs", "search_jobs", "research_company"]),
      "the failure chain is recommend_jobs, search_jobs, research_company");
    run.Expect(trace.ChildCalls.Any(item => item.Capability == "recommend_jobs" && item.ChildTaskId is null && item.ErrorCode == "CYCLE_DETECTED"),
      "the rejected child has no task id (no task row exists for it)");
    return "loopback: recommend_jobs -> search_jobs -> research_company(Loopback Industries) -> recommend_jobs rejected with CYCLE_DETECTED; the root failed with UPSTREAM_FAILED.";
  }

  private static async Task<Guid> FindAsync(ScenarioRun run, ScenarioAgent caller, string capability)
  {
    var found = await AERS.ReferenceAgents.Hosting.ReferenceAgentHost.FindAgentAsync(
      caller.Client, run.Domain, caller.Id, capability, run.Cancellation);
    run.Expect(found is not null, $"discovery finds an online agent offering {capability}");
    return found!.Value;
  }

  private static async Task<JsonElement> CallAsync(ScenarioRun run, ScenarioAgent caller, Guid target, string capability, object input)
  {
    var handle = await run.SubmitAsync(caller, target, capability, input);
    var outcome = await run.AwaitAsync(handle, Wait, capability);
    run.Expect(outcome.Status == "completed" && outcome.Output is not null, $"{capability} completed (was {outcome.Status} {outcome.Error?.Code})");
    return outcome.Output!.Value;
  }

  private static void Conform(ScenarioRun run, Capability card, JsonElement output)
  {
    var violations = new InputSchemaValidator(card.OutputSchema).Validate(output);
    run.Expect(violations.Count == 0, $"{card.Name} output is valid against the card outputSchema ({string.Join("; ", violations.Select(item => item.Path + " " + item.Message))})");
  }

  private static bool Same(JsonElement left, JsonElement right) =>
    JsonNode.DeepEquals(JsonNode.Parse(left.GetRawText()), JsonNode.Parse(right.GetRawText()));
}
