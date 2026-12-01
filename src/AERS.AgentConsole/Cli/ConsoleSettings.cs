using Microsoft.Extensions.Configuration;

namespace AERS.AgentConsole.Cli;

/// <summary>Connection settings resolved in the order appsettings.json, environment (<c>AERS__BaseUrl</c>, <c>AERS__RegistrationKey</c>), flags.</summary>
internal sealed record ConsoleSettings(Uri BaseUrl, string RegistrationKey)
{
  public static ConsoleSettings Resolve(ConsoleArguments arguments)
  {
    var configuration = new ConfigurationBuilder()
      .SetBasePath(AppContext.BaseDirectory)
      .AddJsonFile("appsettings.json", optional: true)
      .AddEnvironmentVariables()
      .Build();

    var baseUrl = arguments.Get("base-url") ?? configuration["Aers:BaseUrl"];
    if (string.IsNullOrWhiteSpace(baseUrl))
      throw new ArgumentException("A base URL is required (--base-url or AERS__BaseUrl).");
    if (!Uri.TryCreate(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/", UriKind.Absolute, out var uri))
      throw new ArgumentException("The base URL must be an absolute URI.");

    var registrationKey = arguments.Get("registration-key") ?? configuration["Aers:RegistrationKey"];
    if (string.IsNullOrWhiteSpace(registrationKey))
      throw new ArgumentException("A registration key is required (--registration-key or AERS__RegistrationKey).");

    return new ConsoleSettings(uri, registrationKey);
  }
}
