using Application.Options;
using Microsoft.Extensions.Configuration;
using Serilog;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Formatting.Compact;
using Serilog.Formatting.Display;

namespace API.Logging;

public static class ApiLoggingConfiguration
{
  public static ITextFormatter Configure(
    LoggerConfiguration loggerConfiguration,
    IConfiguration configuration,
    InstanceOptions instanceOptions,
    string version,
    bool isDevelopment)
  {
    var defaultLevel = Enum.Parse<LogEventLevel>(configuration["Serilog:MinimumLevel:Default"] ?? "Information", true);
    loggerConfiguration
      .MinimumLevel.Is(defaultLevel)
      .Enrich.FromLogContext()
      .Enrich.WithProperty("InstanceId", instanceOptions.Id)
      .Enrich.WithProperty("Version", version);

    foreach (var levelOverride in configuration.GetSection("Serilog:MinimumLevel:Override").GetChildren())
      loggerConfiguration.MinimumLevel.Override(levelOverride.Key, Enum.Parse<LogEventLevel>(levelOverride.Value!, true));

    var format = configuration["Aers:Observability:Logging:Format"]
      ?? (isDevelopment ? "text" : "json");
    if (string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
      return new RenderedCompactJsonFormatter();
    else if (string.Equals(format, "text", StringComparison.OrdinalIgnoreCase))
      return new MessageTemplateTextFormatter(
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj} {Properties:j}{NewLine}",
        null);

    throw new InvalidOperationException("Aers:Observability:Logging:Format must be 'json' or 'text'.");
  }
}
