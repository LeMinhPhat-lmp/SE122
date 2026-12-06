using Microsoft.Extensions.Configuration;

namespace AERS.AgentConsole;

/// <summary>Configuration: appsettings.json, then environment (AERS__BaseUrl, AERS__RegistrationKey, AERS__ApiKey), then flags.</summary>
internal sealed record ConsoleSettings(Uri BaseUrl, string? RegistrationKey, string? ApiKey, string Domain)
{
  public static ConsoleSettings Load(ConsoleArguments arguments)
  {
    var configuration = new ConfigurationBuilder()
      .SetBasePath(AppContext.BaseDirectory)
      .AddJsonFile("appsettings.json", optional: true)
      .AddEnvironmentVariables()
      .Build();

    var url = arguments.Get("url") ?? configuration["AERS:BaseUrl"];
    if (!Uri.TryCreate(url, UriKind.Absolute, out var baseUrl))
      throw new ArgumentException("A valid server URL is required (AERS__BaseUrl or --url).");

    return new ConsoleSettings(
      new Uri(baseUrl.AbsoluteUri.TrimEnd('/') + "/"),
      NullIfBlank(arguments.Get("registration-key") ?? configuration["AERS:RegistrationKey"]),
      NullIfBlank(arguments.Get("api-key") ?? configuration["AERS:ApiKey"]),
      NullIfBlank(arguments.Get("domain") ?? configuration["AERS:Domain"]) ?? "jobhunt");
  }

  public string RequireRegistrationKey() =>
    RegistrationKey ?? throw new ArgumentException("A registration key is required (AERS__RegistrationKey or --registration-key).");

  private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
