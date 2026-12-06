using System.Diagnostics;
using System.Text.Json;

namespace AERS.DummyAgent.Core.Chaos;

/// <summary>
/// Queries PostgreSQL <c>audit_events</c> through <c>docker compose exec -T postgres psql</c> when the compose stack is running.
/// Returns <c>null</c> from <see cref="TryCreateAsync"/> when Docker or the compose Postgres container is unavailable so
/// audit-dependent scenarios (such as <c>orphan-root</c>) report <c>UNVERIFIED</c> instead of falsely passing.
/// </summary>
public static class DockerComposeAuditProbe
{
  public static async Task<Func<Guid, CancellationToken, Task<JsonElement?>>?> TryCreateAsync(
    DockerComposeChaosOptions options,
    CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(options);
    try
    {
      var ps = await RunComposeAsync(options, ["ps", "-q", "postgres"], cancellationToken);
      if (ps.ExitCode != 0 || string.IsNullOrWhiteSpace(ps.Output))
        return null;
    }
    catch (System.ComponentModel.Win32Exception)
    {
      return null;
    }

    return (taskId, ct) => QueryTaskCreatedDetailsAsync(options, taskId, ct);
  }

  private static async Task<JsonElement?> QueryTaskCreatedDetailsAsync(
    DockerComposeChaosOptions options,
    Guid taskId,
    CancellationToken cancellationToken)
  {
    // Guid.ToString("D") contains only hex digits and hyphens, so SQL interpolation is safe.
    var sql = $"select details::text from audit_events where event_type='task.created' and task_id='{taskId:D}' order by id desc limit 1;";
    var result = await RunComposeAsync(
      options,
      ["exec", "-T", "postgres", "psql", "-U", "aers", "-d", "aers", "-At", "-c", sql],
      cancellationToken);
    if (result.ExitCode != 0)
      return null;

    var trimmed = result.Output.Trim();
    if (string.IsNullOrEmpty(trimmed))
      return null;

    try
    {
      using var document = JsonDocument.Parse(trimmed);
      return document.RootElement.Clone();
    }
    catch (JsonException)
    {
      return null;
    }
  }

  private static async Task<(int ExitCode, string Output)> RunComposeAsync(
    DockerComposeChaosOptions options,
    IReadOnlyList<string> arguments,
    CancellationToken cancellationToken)
  {
    var info = new ProcessStartInfo("docker")
    {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
      WorkingDirectory = options.WorkingDirectory ?? Environment.CurrentDirectory
    };
    info.ArgumentList.Add("compose");
    foreach (var file in options.ComposeFiles)
    {
      info.ArgumentList.Add("-f");
      info.ArgumentList.Add(file);
    }

    if (!string.IsNullOrWhiteSpace(options.EnvFile))
    {
      info.ArgumentList.Add("--env-file");
      info.ArgumentList.Add(options.EnvFile);
    }

    foreach (var argument in arguments)
      info.ArgumentList.Add(argument);

    using var process = Process.Start(info) ?? throw new InvalidOperationException("The docker process could not be started.");
    var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
    var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
    await process.WaitForExitAsync(cancellationToken);
    var stdout = await outputTask;
    _ = await errorTask;
    return (process.ExitCode, stdout);
  }
}
