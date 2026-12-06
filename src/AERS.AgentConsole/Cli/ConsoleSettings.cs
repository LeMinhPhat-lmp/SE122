using Microsoft.Extensions.Configuration;

namespace AERS.AgentConsole.Cli;

/// <summary>
/// Connection settings resolved in the order appsettings.json, environment
/// (<c>AERS__BaseUrl</c>, <c>AERS__RegistrationKey</c>, <c>AERS__ApiKey</c>, <c>AERS__Domain</c>), flags.
/// </summary>
internal sealed record ConsoleSettings(Uri BaseUrl, string? RegistrationKey, string? ApiKey, string Domain)
{
  public static ConsoleSettings Resolve(ConsoleArguments arguments, IConfiguration? configuration = null)
  {
    configuration ??= new ConfigurationBuilder()
      .SetBasePath(AppContext.BaseDirectory)
      .AddJsonFile("appsettings.json", optional: true)
      .AddEnvironmentVariables()
      .Build();

    var baseUrl = arguments.Get("base-url") ?? arguments.Get("url") ?? configuration["AERS:BaseUrl"];
    if (string.IsNullOrWhiteSpace(baseUrl))
      throw new ArgumentException("A base URL is required (--base-url or AERS__BaseUrl).");
    if (!Uri.TryCreate(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/", UriKind.Absolute, out var uri))
      throw new ArgumentException("The base URL must be an absolute URI.");

    var registrationKey = NullIfBlank(arguments.Get("registration-key") ?? configuration["AERS:RegistrationKey"]);
    var apiKey = NullIfBlank(arguments.Get("api-key") ?? configuration["AERS:ApiKey"]);
    var domain = NullIfBlank(arguments.Get("domain") ?? configuration["AERS:Domain"]) ?? "jobhunt";

    return new ConsoleSettings(uri, registrationKey, apiKey, domain);
  }

  public string RequireRegistrationKey() =>
    RegistrationKey ?? throw new ArgumentException("A registration key is required (--registration-key or AERS__RegistrationKey).");

  public string RequireApiKey() =>
    ApiKey ?? throw new ArgumentException("An API key is required (--api-key or AERS__ApiKey).");

  private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
