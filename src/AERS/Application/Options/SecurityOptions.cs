namespace Application.Options;

public sealed class SecurityOptions
{
  public const string SectionName = "Aers:Security";
  public AuthThrottleOptions AuthThrottle { get; set; } = new();
  public List<string> TrustedProxies { get; set; } = ["127.0.0.1/32", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"];
  public int SchemaValidationTimeoutMs { get; set; } = 2000;
  public HubThrottleOptions Hub { get; set; } = new();

  public sealed class AuthThrottleOptions
  {
    public bool Enabled { get; set; } = true;
    public int MaxFailuresPerWindow { get; set; } = 20;
    public int WindowSeconds { get; set; } = 60;
  }

  public sealed class HubThrottleOptions
  {
    public int MaxMessagesPerSecond { get; set; } = 200;
    public int Burst { get; set; } = 400;
  }
}
