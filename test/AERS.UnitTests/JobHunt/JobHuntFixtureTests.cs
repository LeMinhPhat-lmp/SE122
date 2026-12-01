using AERS.ReferenceAgents;
using Xunit;

namespace AERS.UnitTests.JobHunt;

public sealed class JobHuntFixtureTests
{
  private static readonly JobHuntFixtures Fixtures = JobHuntFixtures.Instance;

  [Fact]
  public void FixturesHaveTheContractedSizes()
  {
    Assert.Equal(40, Fixtures.Jobs.Count);
    Assert.Equal(12, Fixtures.Companies.Count);
    Assert.InRange(Fixtures.Skills.Count, 55, 70);
    Assert.True(Fixtures.Jobs.Select(job => job.Company).Distinct(StringComparer.Ordinal).Count() >= 8);
    Assert.True(Fixtures.Jobs.Select(job => job.Location).Distinct(StringComparer.Ordinal).Count() >= 5);
    Assert.Equal(Fixtures.Jobs.Count, Fixtures.Jobs.Select(job => job.JobId).Distinct(StringComparer.Ordinal).Count());
  }

  [Fact]
  public void EveryJobBelongsToAKnownCompany()
  {
    foreach (var job in Fixtures.Jobs)
      Assert.NotNull(Fixtures.FindCompany(job.Company));
  }

  [Fact]
  public void AcmeAndLoopbackIndustriesExist()
  {
    Assert.NotNull(Fixtures.FindCompany("Acme"));
    Assert.NotNull(Fixtures.FindCompany(CompanyResearchAgent.LoopbackCompany));
  }

  [Fact]
  public void DotnetMatchesAtLeastFiveJobsAtThreeOrMoreCompanies()
  {
    var matches = Fixtures.Jobs.Where(job => JobHuntFixtures.MatchCount(job, ["dotnet"]) > 0).ToList();
    Assert.True(matches.Count >= 5);
    Assert.True(matches.Select(job => job.Company).Distinct(StringComparer.Ordinal).Count() >= 3);
  }

  [Fact]
  public void LoopbackMatchesOnlyJobsOfLoopbackIndustries()
  {
    var matches = Fixtures.Jobs.Where(job => JobHuntFixtures.MatchCount(job, ["loopback"]) > 0).ToList();
    Assert.NotEmpty(matches);
    Assert.All(matches, job => Assert.Equal(CompanyResearchAgent.LoopbackCompany, job.Company));
  }

  [Fact]
  public void SkillMatchingRespectsWordBoundaries()
  {
    Assert.Equal(new[] { "Java" }, Fixtures.FindSkills("Senior Java developer").ToArray());
    Assert.Equal(new[] { "JavaScript" }, Fixtures.FindSkills("JavaScript only").ToArray());
    Assert.Equal(new[] { "PostgreSQL" }, Fixtures.FindSkills("PostgreSQL admin").ToArray());
    Assert.Equal(new[] { ".NET", "ASP.NET Core" }, Fixtures.FindSkills("ASP.NET Core and .NET").ToArray());
  }
}
