namespace Application.Options;

/// <summary>
/// Identity and liveness settings of this AERS instance (contracts A88, A90 and 1.9). In a multi-instance deployment every
/// instance needs its own FIXED id (<c>aers-1</c>, <c>aers-2</c>): the startup purge and the liveness key depend on it.
/// </summary>
public sealed class InstanceOptions
{
  public const string SectionName = "Aers:Instance";

  /// <summary>Identifier of this AERS instance. An empty value falls back to Environment.MachineName (see DI registration).</summary>
  public string Id { get; set; } = string.Empty;

  /// <summary>When true (default) every HTTP response carries <c>X-Aers-Instance: &lt;Id&gt;</c> (A88).</summary>
  public bool ExposeHeader { get; set; } = true;

  /// <summary>How often this instance refreshes its liveness key (A90).</summary>
  public int LivenessIntervalSeconds { get; set; } = 5;

  /// <summary>TTL of the liveness key. Must be greater than the interval; a mapping of an instance whose key expired is treated as dead (A90).</summary>
  public int LivenessTtlSeconds { get; set; } = 15;

  /// <summary>
  /// When true (default) a graceful stop first marks the instance as not alive and releases its connection mappings (A90).
  /// Setting it to false skips that clean-up and leaves the instance to be detected through the expiry of its liveness key,
  /// exactly like a crash. It exists for crash simulation in tests and drills; production keeps the default.
  /// </summary>
  public bool GracefulShutdownCleanup { get; set; } = true;
}
