using System.Net;

public sealed class TrackingOptions
{
    public int ActiveTtlSeconds { get; set; } = 604800;
    public int ClosedTtlSeconds { get; set; } = 604800;
    public int ReconcileSeconds { get; set; } = 5;
    public int HeartbeatSeconds { get; set; } = 15;
    public int WriteTimeoutSeconds { get; set; } = 10;
    public int MaxFutureSkewSeconds { get; set; } = 300;
    public int MaxSseGlobal { get; set; } = 200;
    public int MaxSsePerIp { get; set; } = 10;
    public int MaxSsePerTrack { get; set; } = 20;
    public int PostPerMinute { get; set; } = 30;
    public int PutPerMinute { get; set; } = 120;
    public int SsePerMinute { get; set; } = 30;
    public string? TrustedProxy { get; set; }

    internal static bool IsValid(TrackingOptions options) =>
        options.ActiveTtlSeconds > 0
        && options.ClosedTtlSeconds > 0
        && options.ReconcileSeconds is > 0 and <= 4_294_967
        && options.HeartbeatSeconds is > 0 and < 45
        && options.WriteTimeoutSeconds is > 0 and <= 4_294_967
        && options.MaxFutureSkewSeconds > 0
        && options.MaxSseGlobal > 0
        && options.MaxSsePerIp > 0
        && options.MaxSsePerTrack > 0
        && options.PostPerMinute > 0
        && options.PutPerMinute > 0
        && options.SsePerMinute > 0
        && (string.IsNullOrEmpty(options.TrustedProxy) || IPAddress.TryParse(options.TrustedProxy, out _));
}
