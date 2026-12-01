using Tracking.Api.Domain;
using Tracking.Api.Repositories;

namespace Tracking.Api.Services;

/// <summary>Enforces the state machine, timestamp rules and version discipline.</summary>
public interface ITrackingService
{
    Task<(string TrackId, string TrackToken)> CreateAsync(Guid orderId, GeoCoordinates coordinates, TargetAddress targetAddress, CancellationToken cancellationToken);
    Task<TrackingUpdateOutcome> UpdateAsync(string trackId, GeoCoordinates? coordinates, bool close, CancellationToken cancellationToken);
}

public enum TrackingUpdateOutcome
{
    Updated,
    NoOp,
    TrackNotFound,
    StaleCoordinates,
    CoordinateConflict,
    TrackClosed,
}

public sealed class TrackingService(
    ITrackingRepository repository,
    ITrackingTokenGenerator tokenGenerator,
    TimeProvider timeProvider,
    Microsoft.Extensions.Options.IOptions<TrackingOptions> options,
    ILogger<TrackingService> logger) : ITrackingService
{
    public async Task<(string TrackId, string TrackToken)> CreateAsync(Guid orderId, GeoCoordinates coordinates, TargetAddress targetAddress, CancellationToken cancellationToken)
    {
        var activeTtl = TimeSpan.FromSeconds(options.Value.ActiveTtlSeconds);
        var now = timeProvider.GetUtcNow();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var trackId = Guid.NewGuid().ToString("D");
            var token = tokenGenerator.GenerateToken();
            var tokenHash = TokenHasher.Hash(token);
            var snapshot = new TrackingSnapshot(
                trackId, orderId, TrackingStatus.OnTheWay, coordinates, targetAddress,
                Version: 1, CreatedAt: now, UpdatedAt: now, ClosedAt: null);

            var created = await repository.TryCreateAsync(snapshot, tokenHash, activeTtl, cancellationToken);
            if (created)
            {
                return (trackId, token);
            }

        }

        logger.LogError("Tracking creation failed after repeated identifier collisions");
        throw new TrackingValidationException(TrackingErrorCodes.RedisUnavailable, "Tracking creation failed.", 503);
    }

    public async Task<TrackingUpdateOutcome> UpdateAsync(string trackId, GeoCoordinates? coordinates, bool close, CancellationToken cancellationToken)
    {
        var (result, snapshot, tokenHash) = await repository.GetByTrackIdAsync(trackId, cancellationToken);
        if (result == TrackingLookupResult.NotFound)
        {
            return TrackingUpdateOutcome.TrackNotFound;
        }

        if (result == TrackingLookupResult.Inconsistent || snapshot is null || tokenHash is null)
        {
            throw new TrackingValidationException(TrackingErrorCodes.RedisUnavailable, "Tracking state is inconsistent.", 503);
        }

        var now = timeProvider.GetUtcNow();

        if (snapshot.Status == TrackingStatus.Closed)
        {
            // Repeated closure without coordinates is an idempotent no-op.
            return close && coordinates is null ? TrackingUpdateOutcome.NoOp : TrackingUpdateOutcome.TrackClosed;
        }

        if (coordinates is not null)
        {
            var outcome = ValidateCoordinatesAgainst(snapshot, coordinates);
            if (outcome != TrackingUpdateOutcome.Updated)
            {
                return outcome;
            }
        }
        else if (!close)
        {
            // PUT without coordinates and without closure is a contract violation caught earlier.
            throw new TrackingValidationException(TrackingErrorCodes.ValidationError, "Coordinates are required.", 400);
        }

        if (!close && coordinates is not null && IsNoOp(snapshot, coordinates))
        {
            // Equal timestamp and same position: no-op without TTL renewal.
            return TrackingUpdateOutcome.NoOp;
        }

        var updated = snapshot with
        {
            Coordinates = coordinates ?? snapshot.Coordinates,
            Version = snapshot.Version + 1,
            UpdatedAt = now,
            ClosedAt = close ? now : snapshot.ClosedAt,
            Status = close ? TrackingStatus.Closed : snapshot.Status,
        };

        var ttl = TimeSpan.FromSeconds(close ? options.Value.ClosedTtlSeconds : options.Value.ActiveTtlSeconds);
        await repository.UpdateAsync(updated, tokenHash, ttl, cancellationToken);

        return TrackingUpdateOutcome.Updated;
    }

    private static TrackingUpdateOutcome ValidateCoordinatesAgainst(TrackingSnapshot snapshot, GeoCoordinates incoming)
    {
        if (snapshot.Coordinates is null)
        {
            return TrackingUpdateOutcome.Updated;
        }

        var current = snapshot.Coordinates;
        if (incoming.Time < current.Time)
        {
            return TrackingUpdateOutcome.StaleCoordinates;
        }

        if (incoming.Time == current.Time
            && (incoming.Latitude != current.Latitude || incoming.Longitude != current.Longitude))
        {
            return TrackingUpdateOutcome.CoordinateConflict;
        }

        return TrackingUpdateOutcome.Updated;
    }

    private static bool IsNoOp(TrackingSnapshot snapshot, GeoCoordinates incoming) =>
        snapshot.Coordinates is not null
        && incoming.Time == snapshot.Coordinates.Time
        && incoming.Latitude == snapshot.Coordinates.Latitude
        && incoming.Longitude == snapshot.Coordinates.Longitude;
}
