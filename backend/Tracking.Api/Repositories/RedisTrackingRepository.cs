using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using StackExchange.Redis;
using Tracking.Api.Domain;

namespace Tracking.Api.Repositories;

/// <summary>Uses native Redis commands against one standalone Redis instance.</summary>
public sealed class RedisTrackingRepository(RedisConnection connection) : ITrackingRepository
{
    internal const string NotifyChannel = "track:notify";
    private static readonly JsonSerializerOptions SnapshotSerializerOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public async Task<bool> TryCreateAsync(
        TrackingSnapshot snapshot, string tokenHash, TimeSpan ttl, CancellationToken cancellationToken)
    {
        var database = (await connection.GetAsync(cancellationToken)).GetDatabase();
        var expiry = await GetExpiryAsync(database, ttl, cancellationToken);
        var snapshotKey = SnapshotKey(snapshot.TrackId, tokenHash);
        var indexKey = IndexKey(snapshot.TrackId);
        var eventsKey = EventsKey(snapshot.TrackId);
        var snapshotJson = JsonSerializer.Serialize(snapshot, SnapshotSerializerOptions);

        // Finish the write sequence once it starts, even when the requester disconnects.
        cancellationToken.ThrowIfCancellationRequested();
        var created = await database.ExecuteAsync("SET", snapshotKey, snapshotJson, "PXAT", expiry, "NX");
        if (created.IsNull)
        {
            return false;
        }

        var indexCreated = await database.ExecuteAsync("SET", indexKey, tokenHash, "PXAT", expiry, "NX");
        if (indexCreated.IsNull)
        {
            await database.KeyDeleteAsync(snapshotKey);
            return false;
        }

        if (await database.KeyExistsAsync(eventsKey))
        {
            await database.KeyDeleteAsync(snapshotKey);
            await database.KeyDeleteAsync(indexKey);
            return false;
        }

        await WriteSignalAsync(database, eventsKey, snapshot.Version, expiry);
        return true;
    }

    public async Task<(TrackingLookupResult Result, TrackingSnapshot? Snapshot, string? TokenHash)> GetByTrackIdAsync(
        string trackId, CancellationToken cancellationToken)
    {
        var database = (await connection.GetAsync(cancellationToken)).GetDatabase();
        var indexKey = IndexKey(trackId);
        var storedHash = await database.StringGetAsync(indexKey).WaitAsync(cancellationToken);
        if (storedHash.IsNull)
        {
            return (TrackingLookupResult.NotFound, null, null);
        }

        var tokenHash = storedHash.ToString();
        if (!IsHexHash(tokenHash))
        {
            return (TrackingLookupResult.Inconsistent, null, null);
        }

        var (result, snapshot) = await ReadSnapshotAsync(database, trackId, tokenHash, cancellationToken);
        if (result == TrackingLookupResult.NotFound && await database.KeyExistsAsync(indexKey).WaitAsync(cancellationToken))
        {
            return (TrackingLookupResult.Inconsistent, null, null);
        }

        return (result, snapshot, tokenHash);
    }

    public async Task<(TrackingLookupResult Result, TrackingSnapshot? Snapshot)> GetByTokenHashAsync(
        string trackId, string tokenHash, CancellationToken cancellationToken)
    {
        var database = (await connection.GetAsync(cancellationToken)).GetDatabase();
        return await ReadSnapshotAsync(database, trackId, tokenHash, cancellationToken);
    }

    public async Task<long?> GetLatestSignalVersionAsync(string trackId, CancellationToken cancellationToken)
    {
        var database = (await connection.GetAsync(cancellationToken)).GetDatabase();
        var entries = await database.StreamRangeAsync(EventsKey(trackId), count: 1, messageOrder: Order.Descending)
            .WaitAsync(cancellationToken);
        if (entries.Length == 0)
        {
            return null;
        }

        return long.TryParse(entries[0]["version"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            ? version : null;
    }

    public async Task<bool> SnapshotExistsAsync(string trackId, string tokenHash, CancellationToken cancellationToken)
    {
        var database = (await connection.GetAsync(cancellationToken)).GetDatabase();
        return await database.KeyExistsAsync(SnapshotKey(trackId, tokenHash)).WaitAsync(cancellationToken);
    }

    public async Task UpdateAsync(
        TrackingSnapshot snapshot, string tokenHash, TimeSpan ttl, CancellationToken cancellationToken)
    {
        var database = (await connection.GetAsync(cancellationToken)).GetDatabase();
        var expiry = await GetExpiryAsync(database, ttl, cancellationToken);
        var snapshotJson = JsonSerializer.Serialize(snapshot, SnapshotSerializerOptions);

        cancellationToken.ThrowIfCancellationRequested();
        // The documented single-producer demo uses sequential, last-write-wins updates.
        await database.ExecuteAsync("SET", SnapshotKey(snapshot.TrackId, tokenHash), snapshotJson, "PXAT", expiry);
        await database.ExecuteAsync("SET", IndexKey(snapshot.TrackId), tokenHash, "PXAT", expiry);
        await WriteSignalAsync(database, EventsKey(snapshot.TrackId), snapshot.Version, expiry);
        await database.PublishAsync(RedisChannel.Literal(NotifyChannel), snapshot.TrackId);
    }

    private static async Task<long> GetExpiryAsync(IDatabase database, TimeSpan ttl, CancellationToken cancellationToken)
    {
        var time = (RedisResult[])(await database.ExecuteAsync("TIME").WaitAsync(cancellationToken))!;
        var seconds = (long)time[0];
        var microseconds = (long)time[1];
        return seconds * 1000 + microseconds / 1000 + (long)ttl.TotalMilliseconds;
    }

    private static async Task WriteSignalAsync(IDatabase database, RedisKey eventsKey, long version, long expiry)
    {
        await database.StreamAddAsync(eventsKey, "version", version, maxLength: 1, useApproximateMaxLength: false);
        var expirationSet = (bool)await database.ExecuteAsync("PEXPIREAT", eventsKey, expiry);
        if (!expirationSet)
        {
            throw new RedisException("The tracking signal expiry could not be set.");
        }
    }

    private static async Task<(TrackingLookupResult Result, TrackingSnapshot? Snapshot)> ReadSnapshotAsync(
        IDatabase database, string trackId, string tokenHash, CancellationToken cancellationToken)
    {
        var snapshotJson = await database.StringGetAsync(SnapshotKey(trackId, tokenHash)).WaitAsync(cancellationToken);
        if (snapshotJson.IsNull)
        {
            return (TrackingLookupResult.NotFound, null);
        }

        try
        {
            var snapshot = JsonSerializer.Deserialize<TrackingSnapshot>(snapshotJson.ToString(), SnapshotSerializerOptions);
            return IsValidSnapshot(snapshot, trackId)
                ? (TrackingLookupResult.Found, snapshot)
                : (TrackingLookupResult.Inconsistent, null);
        }
        catch (JsonException)
        {
            return (TrackingLookupResult.Inconsistent, null);
        }
    }

    private static bool IsValidSnapshot(TrackingSnapshot? snapshot, string trackId) =>
        snapshot is
        {
            OrderId: var orderId,
            CreatedAt: var createdAt,
            UpdatedAt: { } updatedAt,
            ClosedAt: var closedAt,
            Version: > 0,
            Status: TrackingStatus.OnTheWay or TrackingStatus.Closed,
            Coordinates: { Time: var coordinateTime, Latitude: >= -90 and <= 90, Longitude: >= -180 and <= 180 },
            TargetAddress: { Latitude: >= -90 and <= 90, Longitude: >= -180 and <= 180 }
        }
        && orderId != Guid.Empty
        && createdAt != default && createdAt.Offset == TimeSpan.Zero
        && updatedAt != default && updatedAt.Offset == TimeSpan.Zero
        && coordinateTime.Offset == TimeSpan.Zero
        && (snapshot.Status == TrackingStatus.Closed
            ? closedAt is { } closure && closure != default && closure.Offset == TimeSpan.Zero
            : closedAt is null)
        && snapshot.TrackId == trackId;

    private static bool IsHexHash(string value) =>
        value.Length == 64 && value.All(character => character is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    private static RedisKey SnapshotKey(string trackId, string tokenHash) => $"track:{trackId}:{tokenHash}";
    private static RedisKey IndexKey(string trackId) => $"track:index:{trackId}";
    private static RedisKey EventsKey(string trackId) => $"track:events:{trackId}";
}
