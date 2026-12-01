using Microsoft.Extensions.Logging;

namespace AERS.AgentClient.Hosting;

/// <summary>
/// A minimal logger factory that writes one plain line per event to a text writer (no extra packages). Agents put their own
/// <c>[name]</c> prefix into the message; the factory adds nothing but the exception type of a warning.
/// </summary>
public sealed class ConsoleLoggerFactory(LogLevel minimumLevel = LogLevel.Information, TextWriter? output = null) : ILoggerFactory
{
  private readonly TextWriter writer = output ?? Console.Out;

  public ILogger CreateLogger(string categoryName) => new LineLogger(writer, minimumLevel);

  public void AddProvider(ILoggerProvider provider)
  {
  }

  public void Dispose()
  {
  }

  private sealed class LineLogger(TextWriter writer, LogLevel minimumLevel) : ILogger
  {
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= minimumLevel;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
      if (!IsEnabled(logLevel))
        return;
      var line = formatter(state, exception);
      if (exception is not null)
        line += $" ({exception.GetType().Name})";
      lock (writer)
        writer.WriteLine(line);
    }
  }
}
