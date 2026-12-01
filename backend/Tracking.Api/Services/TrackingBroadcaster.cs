using System.Threading.Channels;

namespace Tracking.Api.Services;

/// <summary>
/// Local wake-up dispatcher fed by the shared Redis Pub/Sub subscription.
/// Each SSE connection holds one bounded, capacity-one coalescing channel;
/// wake-ups carry only the trackId, never coordinates or tokens.
/// </summary>
public interface ITrackingBroadcaster
{
    ChannelReader<string> Subscribe(string trackId);
    void Unsubscribe(string trackId, ChannelReader<string> reader);
    void Notify(string trackId);
}

public sealed class TrackingBroadcaster : ITrackingBroadcaster
{
    private readonly object _gate = new();
    private readonly Dictionary<string, List<Channel<string>>> _subscriptions = new(StringComparer.Ordinal);

    public ChannelReader<string> Subscribe(string trackId)
    {
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });

        lock (_gate)
        {
            if (!_subscriptions.TryGetValue(trackId, out var readers))
            {
                readers = [];
                _subscriptions[trackId] = readers;
            }

            readers.Add(channel);
        }

        return channel.Reader;
    }

    public void Unsubscribe(string trackId, ChannelReader<string> reader)
    {
        lock (_gate)
        {
            if (!_subscriptions.TryGetValue(trackId, out var readers))
            {
                return;
            }

            readers.RemoveAll(c => ReferenceEquals(c.Reader, reader));

            if (readers.Count == 0)
            {
                _subscriptions.Remove(trackId);
            }
        }
    }

    public void Notify(string trackId)
    {
        Channel<string>[] targets;
        lock (_gate)
        {
            if (!_subscriptions.TryGetValue(trackId, out var readers) || readers.Count == 0)
            {
                return;
            }

            targets = [.. readers];
        }

        foreach (var channel in targets)
        {
            channel.Writer.TryWrite(trackId);
        }
    }
}
