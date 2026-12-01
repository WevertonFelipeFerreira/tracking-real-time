using Tracking.Api.Domain;

namespace Tracking.Api.Repositories;

public enum TrackingLookupResult
{
    Found,
    NotFound,
    Inconsistent,
}

/// <summary>
/// Persistence abstraction for tracking snapshots. Implemented with native
/// Redis commands only (no Lua, no conditional transactions).
/// </summary>
public interface ITrackingRepository
{
    /// <summary>Creates the initial record. Returns false when any key already exists (collision).</summary>
    Task<bool> TryCreateAsync(TrackingSnapshot snapshot, string tokenHash, TimeSpan ttl, CancellationToken cancellationToken);

    /// <summary>Resolves the index by trackId and reads the composite snapshot.</summary>
    Task<(TrackingLookupResult Result, TrackingSnapshot? Snapshot, string? TokenHash)> GetByTrackIdAsync(string trackId, CancellationToken cancellationToken);

    /// <summary>Reads the composite snapshot directly from the token hash (SSE path; never uses the index).</summary>
    Task<(TrackingLookupResult Result, TrackingSnapshot? Snapshot)> GetByTokenHashAsync(string trackId, string tokenHash, CancellationToken cancellationToken);

    Task<long?> GetLatestSignalVersionAsync(string trackId, CancellationToken cancellationToken);

    Task<bool> SnapshotExistsAsync(string trackId, string tokenHash, CancellationToken cancellationToken);

    /// <summary>Upserts the snapshot with a renewed absolute expiry and publishes a trackId-only wake-up.</summary>
    Task UpdateAsync(TrackingSnapshot snapshot, string tokenHash, TimeSpan ttl, CancellationToken cancellationToken);
}
