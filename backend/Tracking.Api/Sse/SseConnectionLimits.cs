namespace Tracking.Api.Sse;

/// <summary>Tracks active SSE sessions by client, tracking identifier and process.</summary>
public sealed class SseConnectionLimits(TrackingOptions options)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _byIp = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _byTrack = new(StringComparer.Ordinal);
    private int _active;

    public IDisposable? TryAcquire(string ip, string trackId)
    {
        lock (_gate)
        {
            var ipCount = _byIp.GetValueOrDefault(ip);
            var trackCount = _byTrack.GetValueOrDefault(trackId);
            if (_active >= options.MaxSseGlobal
                || ipCount >= options.MaxSsePerIp
                || trackCount >= options.MaxSsePerTrack)
            {
                return null;
            }

            _active++;
            _byIp[ip] = ipCount + 1;
            _byTrack[trackId] = trackCount + 1;
            return new Lease(this, ip, trackId);
        }
    }

    private void Release(string ip, string trackId)
    {
        lock (_gate)
        {
            _active--;
            Decrement(_byIp, ip);
            Decrement(_byTrack, trackId);
        }
    }

    private static void Decrement(Dictionary<string, int> counts, string key)
    {
        if (counts[key] == 1)
        {
            counts.Remove(key);
        }
        else
        {
            counts[key]--;
        }
    }

    private sealed class Lease(SseConnectionLimits owner, string ip, string trackId) : IDisposable
    {
        private SseConnectionLimits? _owner = owner;

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release(ip, trackId);
    }
}
