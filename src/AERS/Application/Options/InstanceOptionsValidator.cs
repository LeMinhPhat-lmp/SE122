using Microsoft.Extensions.Options;

namespace Application.Options;

/// <summary>Validates Aers:Instance on start (contract 1.9): both liveness values are at least 1 and the TTL exceeds the interval.</summary>
public sealed class InstanceOptionsValidator : IValidateOptions<InstanceOptions>
{
  public ValidateOptionsResult Validate(string? name, InstanceOptions options)
  {
    var failures = new List<string>();

    if (options.LivenessIntervalSeconds < 1)
      failures.Add("Aers:Instance:LivenessIntervalSeconds must be at least 1.");
    if (options.LivenessTtlSeconds < 1)
      failures.Add("Aers:Instance:LivenessTtlSeconds must be at least 1.");
    if (options.LivenessTtlSeconds <= options.LivenessIntervalSeconds)
      failures.Add("Aers:Instance:LivenessTtlSeconds must be greater than Aers:Instance:LivenessIntervalSeconds.");

    return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
  }
}
