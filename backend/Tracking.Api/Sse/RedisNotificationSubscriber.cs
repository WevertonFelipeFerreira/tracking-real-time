using StackExchange.Redis;
using Tracking.Api.Repositories;
using Tracking.Api.Services;

namespace Tracking.Api.Sse;

/// <summary>Forwards one shared Redis subscription into the bounded local dispatch channels.</summary>
public sealed class RedisNotificationSubscriber(
    RedisConnection connection,
    ITrackingBroadcaster broadcaster,
    ILogger<RedisNotificationSubscriber> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var channel = RedisChannel.Literal(RedisTrackingRepository.NotifyChannel);
        while (!stoppingToken.IsCancellationRequested)
        {
            ISubscriber? subscriber = null;
            try
            {
                subscriber = (await connection.GetAsync(stoppingToken)).GetSubscriber();
                await subscriber.SubscribeAsync(channel, Dispatch);

                logger.LogInformation("Subscribed to the shared tracking wake-up channel");

                // The multiplexer restores subscriptions on reconnect and disposes them at shutdown.
                await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error) when (error is RedisException or RedisTimeoutException)
            {
                // The client records the callback before sending SUBSCRIBE.
                // Remove it locally after a failed send so a retry stays singular.
                if (subscriber is not null)
                {
                    await subscriber.UnsubscribeAsync(channel, Dispatch, CommandFlags.FireAndForget);
                }

                logger.LogWarning("Tracking notification subscription is unavailable");
                await Task.Delay(RetryDelay, stoppingToken);
            }
        }
    }

    private void Dispatch(RedisChannel channel, RedisValue message)
    {
        if (Guid.TryParseExact(message.ToString(), "D", out var trackId) && trackId != Guid.Empty)
        {
            broadcaster.Notify(trackId.ToString("D"));
        }
    }
}
