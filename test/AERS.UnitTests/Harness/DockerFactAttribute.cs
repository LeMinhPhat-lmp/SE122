using Xunit;

namespace AERS.UnitTests;

/// <summary>
/// The single switch for Docker-backed tests (decision A71). A test marked with this attribute runs only when the environment
/// variable AERS_RUN_INTEGRATION_TESTS is "1"; otherwise it is skipped with <see cref="IntegrationSwitch.SkipReason"/> and for
/// no other reason. Every other skip in this project is forbidden.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class DockerFactAttribute : FactAttribute
{
  public DockerFactAttribute()
  {
    if (!IntegrationSwitch.Enabled)
      Skip = IntegrationSwitch.SkipReason;
  }
}

public static class IntegrationSwitch
{
  public const string VariableName = "AERS_RUN_INTEGRATION_TESTS";
  public const string SkipReason = "Set AERS_RUN_INTEGRATION_TESTS=1 to run Docker-backed tests.";

  public static bool Enabled =>
    string.Equals(Environment.GetEnvironmentVariable(VariableName), "1", StringComparison.Ordinal);
}
