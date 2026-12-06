using AERS.AgentConsole.Cli;

namespace AERS.AgentConsole;

internal static class Program
{
  public static Task<int> Main(string[] args) => ConsoleApp.RunAsync(args);
}
