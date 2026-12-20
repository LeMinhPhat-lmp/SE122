using Microsoft.Extensions.Options;

namespace Application.Options;

public sealed class SecurityOptionsValidator : IValidateOptions<SecurityOptions>
{
  public ValidateOptionsResult Validate(string? name, SecurityOptions options)
  {
    if (options.AuthThrottle is null
      || options.AuthThrottle.MaxFailuresPerWindow < 1
      || options.AuthThrottle.WindowSeconds < 1)
      return ValidateOptionsResult.Fail("Aers:Security:AuthThrottle limits must be positive.");

    if (options.SchemaValidationTimeoutMs is < 1 or > 2000)
      return ValidateOptionsResult.Fail("Aers:Security:SchemaValidationTimeoutMs must be between 1 and 2000.");

    if (options.Hub is null
      || options.Hub.MaxMessagesPerSecond < 1
      || options.Hub.Burst < options.Hub.MaxMessagesPerSecond)
      return ValidateOptionsResult.Fail("Aers:Security:Hub.Burst must be at least MaxMessagesPerSecond, and both must be positive.");

    foreach (var value in options.TrustedProxies ?? [])
      if (!TryParseNetwork(value, out _))
        return ValidateOptionsResult.Fail($"Aers:Security:TrustedProxies contains an invalid CIDR: {value}");

    return ValidateOptionsResult.Success;
  }

  public static bool TryParseNetwork(string value, out System.Net.IPNetwork network)
  {
    if (string.IsNullOrWhiteSpace(value))
    {
      network = default;
      return false;
    }

    try
    {
      network = System.Net.IPNetwork.Parse(value);
      return true;
    }
    catch (FormatException)
    {
      network = default;
      return false;
    }
  }
}
