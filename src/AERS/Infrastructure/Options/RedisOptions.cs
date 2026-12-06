namespace Infrastructure.Options;

public sealed class RedisOptions
{
  public const string SectionName = "Aers:Redis";
  public string ConnectionString { get; set; } = "localhost:6379";
  public string KeyPrefix { get; set; } = "aers:";

  /// <summary>
  /// Scale-out of SignalR through the Redis backplane (contract A89). Default true. With false, a message to a connection that
  /// is held by ANOTHER instance is silently dropped by SignalR; the setting exists for single-instance runs and to document that.
  /// </summary>
  public bool UseBackplane { get; set; } = true;
}
