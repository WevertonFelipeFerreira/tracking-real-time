using System.Globalization;
using System.Text.Json;
using Tracking.Api.Domain;
using Tracking.Api.Repositories;
using Tracking.Api.Services;

namespace Tracking.Api.Sse;

/// <summary>Authorizes and streams the latest public tracking snapshot.</summary>
public sealed class TrackingEventStream(
    string trackId,
    string tokenHash,
    ITrackingRepository repository,
    ITrackingBroadcaster broadcaster,
    SseConnectionLimits limits,
    TrackingOptions options,
    TimeProvider timeProvider,
    IHostApplicationLifetime applicationLifetime) : IResult
{
    private static readonly JsonSerializerOptions ProjectionSerializerOptions = new(JsonSerializerDefaults.Web);

    public async Task ExecuteAsync(HttpContext context)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted, applicationLifetime.ApplicationStopping);
        var cancellationToken = lifetime.Token;
        try
        {
            await ReadAuthorizedSnapshotAsync(cancellationToken);

            using var slot = limits.TryAcquire(TrackingRequest.ClientPartition(context), trackId);
            if (slot is null)
            {
                throw TrackingProblems.ConnectionLimit();
            }

            var listener = broadcaster.Subscribe(trackId);
            try
            {
                var snapshot = await ReadAuthorizedSnapshotAsync(cancellationToken);
                var response = context.Response;
                response.ContentType = "text/event-stream";
                response.Headers.CacheControl = "no-store, no-transform";
                response.Headers["X-Accel-Buffering"] = "no";

                await WriteAsync(context, "retry: 3000\n\n" + FormatSnapshot(snapshot), cancellationToken);
                if (snapshot.Status == TrackingStatus.Closed)
                {
                    return;
                }

                var reconcileInterval = TimeSpan.FromSeconds(options.ReconcileSeconds);
                var heartbeatInterval = TimeSpan.FromSeconds(options.HeartbeatSeconds);
                var lastReconciliation = timeProvider.GetTimestamp();
                var lastWrite = lastReconciliation;
                var lastVersion = snapshot.Version;

                while (!cancellationToken.IsCancellationRequested)
                {
                    var timeUntilReconcile = reconcileInterval - timeProvider.GetElapsedTime(lastReconciliation);
                    var timeUntilHeartbeat = heartbeatInterval - timeProvider.GetElapsedTime(lastWrite);
                    var wait = timeUntilReconcile < timeUntilHeartbeat ? timeUntilReconcile : timeUntilHeartbeat;
                    var notified = await WaitForNotificationAsync(listener, wait, cancellationToken);
                    var reconcile = timeProvider.GetElapsedTime(lastReconciliation) >= reconcileInterval;

                    if (notified || reconcile)
                    {
                        if (reconcile)
                        {
                            lastReconciliation = timeProvider.GetTimestamp();
                        }

                        var signalVersion = await repository.GetLatestSignalVersionAsync(trackId, cancellationToken);
                        // A periodic snapshot read recovers a write that did not reach the signal command.
                        if (reconcile || signalVersion is null || signalVersion > lastVersion)
                        {
                            var current = await repository.GetByTokenHashAsync(trackId, tokenHash, cancellationToken);
                            if (current.Result == TrackingLookupResult.NotFound)
                            {
                                await WriteNotFoundAsync(context, cancellationToken);
                                return;
                            }

                            if (current.Result != TrackingLookupResult.Found || current.Snapshot is null)
                            {
                                throw TrackingProblems.StoreUnavailable();
                            }

                            if (current.Snapshot.Version > lastVersion)
                            {
                                snapshot = current.Snapshot;
                                lastVersion = snapshot.Version;
                                await WriteAsync(context, FormatSnapshot(snapshot), cancellationToken);
                                lastWrite = timeProvider.GetTimestamp();
                                if (snapshot.Status == TrackingStatus.Closed)
                                {
                                    return;
                                }
                            }
                        }
                        else if (!await repository.SnapshotExistsAsync(trackId, tokenHash, cancellationToken))
                        {
                            await WriteNotFoundAsync(context, cancellationToken);
                            return;
                        }
                    }

                    if (timeProvider.GetElapsedTime(lastWrite) >= heartbeatInterval)
                    {
                        await WriteAsync(context, ": heartbeat\n\n", cancellationToken);
                        lastWrite = timeProvider.GetTimestamp();
                    }
                }
            }
            finally
            {
                broadcaster.Unsubscribe(trackId, listener);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Disconnect or application shutdown releases the listener and slot.
        }
    }

    private async Task<TrackingSnapshot> ReadAuthorizedSnapshotAsync(CancellationToken cancellationToken)
    {
        var (result, snapshot) = await repository.GetByTokenHashAsync(trackId, tokenHash, cancellationToken);
        return result switch
        {
            TrackingLookupResult.NotFound => throw TrackingProblems.TrackNotFound(),
            TrackingLookupResult.Found when snapshot is not null => snapshot,
            _ => throw TrackingProblems.StoreUnavailable(),
        };
    }

    private async Task<bool> WaitForNotificationAsync(
        System.Threading.Channels.ChannelReader<string> listener, TimeSpan wait, CancellationToken cancellationToken)
    {
        if (wait <= TimeSpan.Zero)
        {
            return listener.TryRead(out _);
        }

        using var timer = new CancellationTokenSource(wait, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
        try
        {
            await listener.ReadAsync(linked.Token);
            return true;
        }
        catch (OperationCanceledException) when (timer.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private Task WriteNotFoundAsync(HttpContext context, CancellationToken cancellationToken) =>
        WriteAsync(context, "event: tracking-not-found\ndata: {\"code\":\"track_not_found\"}\n\n", cancellationToken);

    private async Task WriteAsync(HttpContext context, string payload, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(options.WriteTimeoutSeconds), timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            await context.Response.WriteAsync(payload, linked.Token);
            await context.Response.Body.FlushAsync(linked.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            context.Abort();
            throw;
        }
    }

    private static string FormatSnapshot(TrackingSnapshot snapshot) =>
        $"id: {snapshot.Version.ToString(CultureInfo.InvariantCulture)}\nevent: tracking\ndata: {JsonSerializer.Serialize(Project(snapshot), ProjectionSerializerOptions)}\n\n";

    public static TrackingProjection Project(TrackingSnapshot snapshot) =>
        snapshot.Status == TrackingStatus.Closed
            ? new TrackingProjection(
                snapshot.TrackId, snapshot.Status, snapshot.Version,
                new ProjectionCoordinates(null, null, null),
                new ProjectionTargetAddress(null, null))
            : new TrackingProjection(
                snapshot.TrackId, snapshot.Status, snapshot.Version,
                new ProjectionCoordinates(
                    snapshot.Coordinates?.Time.ToString("O", CultureInfo.InvariantCulture),
                    snapshot.Coordinates?.Latitude,
                    snapshot.Coordinates?.Longitude),
                new ProjectionTargetAddress(
                    snapshot.TargetAddress?.Latitude,
                    snapshot.TargetAddress?.Longitude));
}
