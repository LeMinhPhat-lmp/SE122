using System.Diagnostics;

namespace AERS.DummyAgent.Core.Chaos;

/// <summary>Where the compose stack is and how to address it.</summary>
public sealed record DockerComposeChaosOptions(
  IReadOnlyList<string> ComposeFiles,
  string? EnvFile = null,
  string? WorkingDirectory = null,
  TimeSpan? HealthTimeout = null)
{
  /// <summary>
  /// Reads <c>AERS_COMPOSE_FILES</c> (separated by ';', default the base file and the demo override), <c>AERS_COMPOSE_ENV_FILE</c>
  /// and <c>AERS_COMPOSE_DIR</c> (default: current directory).
  /// </summary>
  public static DockerComposeChaosOptions FromEnvironment()
  {
    var files = (Environment.GetEnvironmentVariable("AERS_COMPOSE_FILES") ?? "deploy/docker-compose.yml;deploy/docker-compose.demo.yml")
      .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    return new DockerComposeChaosOptions(
      files,
      Environment.GetEnvironmentVariable("AERS_COMPOSE_ENV_FILE"),
      Environment.GetEnvironmentVariable("AERS_COMPOSE_DIR"));
  }
}

/// <summary><see cref="IChaos"/> over the <c>docker compose</c> command line.</summary>
public sealed class DockerComposeChaos(DockerComposeChaosOptions options) : IChaos
{
  private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

  public async Task<string?> CheckAvailableAsync(CancellationToken cancellationToken)
  {
    try
    {
      var version = await RunAsync(["compose", "version"], cancellationToken);
      if (version.ExitCode != 0)
        return "the 'docker compose' command failed";

      var ps = await RunComposeAsync(["ps", "-q", "aers-1"], cancellationToken);
      return ps.ExitCode == 0 && !string.IsNullOrWhiteSpace(ps.Output) ? null : "the compose stack is not running (no aers-1 container)";
    }
    catch (System.ComponentModel.Win32Exception)
    {
      return "the 'docker' command was not found";
    }
  }

  public async Task KillInstanceAsync(string service, CancellationToken cancellationToken) =>
    await EnsureAsync(["kill", service], $"kill {service}", cancellationToken);

  public async Task StartInstanceAsync(string service, CancellationToken cancellationToken)
  {
    await EnsureAsync(["start", service], $"start {service}", cancellationToken);
    await WaitHealthyAsync(service, cancellationToken);
  }

  public async Task RestartRedisAsync(CancellationToken cancellationToken)
  {
    await EnsureAsync(["restart", "redis"], "restart redis", cancellationToken);
    await WaitHealthyAsync("redis", cancellationToken);
  }

  private async Task WaitHealthyAsync(string service, CancellationToken cancellationToken)
  {
    var deadline = DateTimeOffset.UtcNow + (options.HealthTimeout ?? TimeSpan.FromSeconds(90));
    while (true)
    {
      var id = (await RunComposeAsync(["ps", "-q", service], cancellationToken)).Output.Trim();
      if (id.Length > 0)
      {
        var health = await RunAsync(["inspect", "-f", "{{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}", id], cancellationToken);
        if (health.Output.Trim() is "healthy" or "none")
          return;
      }

      if (DateTimeOffset.UtcNow >= deadline)
        throw new TimeoutException($"{service} did not become healthy within the time limit.");
      await Task.Delay(PollInterval, cancellationToken);
    }
  }

  private async Task EnsureAsync(IReadOnlyList<string> arguments, string what, CancellationToken cancellationToken)
  {
    var result = await RunComposeAsync(arguments, cancellationToken);
    if (result.ExitCode != 0)
      throw new InvalidOperationException($"'docker compose {what}' failed with exit code {result.ExitCode}: {result.Output.Trim()}");
  }

  private Task<(int ExitCode, string Output)> RunComposeAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
  {
    var all = new List<string> { "compose" };
    foreach (var file in options.ComposeFiles)
    {
      all.Add("-f");
      all.Add(file);
    }

    if (!string.IsNullOrWhiteSpace(options.EnvFile))
    {
      all.Add("--env-file");
      all.Add(options.EnvFile);
    }

    all.AddRange(arguments);
    return RunAsync(all, cancellationToken);
  }

  private async Task<(int ExitCode, string Output)> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
  {
    var info = new ProcessStartInfo("docker")
    {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
      WorkingDirectory = options.WorkingDirectory ?? Environment.CurrentDirectory
    };
    foreach (var argument in arguments)
      info.ArgumentList.Add(argument);

    using var process = Process.Start(info) ?? throw new InvalidOperationException("The docker process could not be started.");
    var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
    var error = process.StandardError.ReadToEndAsync(cancellationToken);
    await process.WaitForExitAsync(cancellationToken);
    return (process.ExitCode, await output + await error);
  }
}
