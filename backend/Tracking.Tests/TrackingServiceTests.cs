using Microsoft.Extensions.Time.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Tracking.Api.Domain;
using Tracking.Api.Repositories;
using Tracking.Api.Services;
using Xunit;

namespace Tracking.Tests;

/// <summary>Fake, Redis-free repository capturing writes for assertions.</summary>
internal sealed class FakeTrackingRepository : ITrackingRepository
{
    public TrackingSnapshot? Stored { get; private set; }
    public string? StoredHash { get; private set; }
    public TimeSpan LastTtl { get; private set; }
    public int Updates { get; private set; }
    public int RemainingCreateCollisions { get; set; }
    public List<(string TrackId, string Hash)> CreationAttempts { get; } = [];
    public int TokenReads { get; private set; }
    public bool RemoveOnRevalidation { get; set; }
    public bool Inconsistent { get; set; }

    public Task<bool> TryCreateAsync(TrackingSnapshot snapshot, string tokenHash, TimeSpan ttl, CancellationToken cancellationToken)
    {
        CreationAttempts.Add((snapshot.TrackId, tokenHash));
        if (RemainingCreateCollisions > 0)
        {
            RemainingCreateCollisions--;
            return Task.FromResult(false);
        }

        Stored = snapshot;
        StoredHash = tokenHash;
        LastTtl = ttl;
        return Task.FromResult(true);
    }

    public Task<(TrackingLookupResult Result, TrackingSnapshot? Snapshot, string? TokenHash)> GetByTrackIdAsync(
        string trackId, CancellationToken cancellationToken) =>
        Task.FromResult<(TrackingLookupResult, TrackingSnapshot?, string?)>(Inconsistent
            ? (TrackingLookupResult.Inconsistent, null, null)
            : Stored?.TrackId != trackId
                ? (TrackingLookupResult.NotFound, null, null)
                : (TrackingLookupResult.Found, Stored, StoredHash));

    public Task<(TrackingLookupResult Result, TrackingSnapshot? Snapshot)> GetByTokenHashAsync(
        string trackId, string tokenHash, CancellationToken cancellationToken)
    {
        TokenReads++;
        if (RemoveOnRevalidation && TokenReads == 2)
        {
            Expire();
        }

        return Task.FromResult<(TrackingLookupResult, TrackingSnapshot?)>(Inconsistent
            ? (TrackingLookupResult.Inconsistent, null)
            : Stored?.TrackId == trackId && StoredHash == tokenHash
                ? (TrackingLookupResult.Found, Stored)
                : (TrackingLookupResult.NotFound, null));
    }

    public Task<long?> GetLatestSignalVersionAsync(string trackId, CancellationToken cancellationToken) =>
        Task.FromResult(Stored?.Version);

    public Task<bool> SnapshotExistsAsync(string trackId, string tokenHash, CancellationToken cancellationToken) =>
        Task.FromResult(Stored?.TrackId == trackId && StoredHash == tokenHash);

    public Task UpdateAsync(TrackingSnapshot snapshot, string tokenHash, TimeSpan ttl, CancellationToken cancellationToken)
    {
        Stored = snapshot;
        LastTtl = ttl;
        Updates++;
        return Task.CompletedTask;
    }

    public void Expire()
    {
        Stored = null;
    }
}

public class TrackingServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    // A fresh fake clock per test instance keeps tests order-independent.
    private readonly FakeTimeProvider Time = new(Now);

    private static TrackingService CreateService(FakeTrackingRepository repository, FakeTimeProvider? time = null)
    {
        return new TrackingService(
            repository,
            new TrackingTokenGenerator(),
            time ?? new FakeTimeProvider(Now),
            Options.Create(new TrackingOptions { ActiveTtlSeconds = 3600, ClosedTtlSeconds = 60 }),
            NullLogger<TrackingService>.Instance);
    }

    private static GeoCoordinates Coordinates(int minute = 0, double latitude = -23.58828, double longitude = -46.64164) =>
        new(Now.AddMinutes(minute), latitude, longitude);

    [Fact]
    public async Task CreateAsync_GeneratesIdentifiersAndSeedsInitialSnapshot()
    {
        var repository = new FakeTrackingRepository();
        var service = CreateService(repository);

        var (trackId, token) = await service.CreateAsync(
            Guid.NewGuid(), Coordinates(), new TargetAddress(-23.59, -46.65), CancellationToken.None);

        Assert.Equal(43, token.Length);
        Assert.NotEqual(Guid.Empty, Guid.Parse(trackId));
        Assert.NotNull(repository.Stored);
        Assert.Equal(TrackingStatus.OnTheWay, repository.Stored!.Status);
        Assert.Equal(1, repository.Stored.Version);
        Assert.Equal(TimeSpan.FromHours(1), repository.LastTtl);
    }

    [Fact]
    public async Task CreateAsync_RetriesWithNewIdentifiersOnCollision()
    {
        var repository = new FakeTrackingRepository { RemainingCreateCollisions = 1 };
        var service = CreateService(repository);
        var created = await service.CreateAsync(Guid.NewGuid(), Coordinates(), new TargetAddress(-23.59, -46.65), CancellationToken.None);

        Assert.Equal(2, repository.CreationAttempts.Count);
        Assert.NotEqual(repository.CreationAttempts[0].TrackId, created.TrackId);
        Assert.NotEqual(repository.CreationAttempts[0].Hash, TokenHasher.Hash(created.TrackToken));
        Assert.Equal(repository.CreationAttempts[1].TrackId, created.TrackId);
    }

    [Fact]
    public async Task UpdateAsync_UnknownTrack_ReturnsNotFound()
    {
        var repository = new FakeTrackingRepository();
        var service = CreateService(repository);

        var outcome = await service.UpdateAsync(Guid.NewGuid().ToString("D"), Coordinates(), false, CancellationToken.None);

        Assert.Equal(TrackingUpdateOutcome.TrackNotFound, outcome);
    }

    [Fact]
    public async Task UpdateAsync_StaleTimestamp_ReturnsStaleCoordinates()
    {
        var repository = new FakeTrackingRepository();
        var service = CreateService(repository);
        await service.CreateAsync(Guid.NewGuid(), Coordinates(), new TargetAddress(-23.59, -46.65), CancellationToken.None);

        var outcome = await service.UpdateAsync(repository.Stored!.TrackId, Coordinates(minute: -1), false, CancellationToken.None);

        Assert.Equal(TrackingUpdateOutcome.StaleCoordinates, outcome);
    }

    [Fact]
    public async Task UpdateAsync_EqualTimestampSamePosition_ReturnsNoOpWithoutRenewal()
    {
        var repository = new FakeTrackingRepository();
        var service = CreateService(repository);
        await service.CreateAsync(Guid.NewGuid(), Coordinates(), new TargetAddress(-23.59, -46.65), CancellationToken.None);

        var outcome = await service.UpdateAsync(repository.Stored!.TrackId, Coordinates(), false, CancellationToken.None);

        Assert.Equal(TrackingUpdateOutcome.NoOp, outcome);
        Assert.Equal(0, repository.Updates);
        Assert.Equal(1, repository.Stored!.Version);
    }

    [Fact]
    public async Task UpdateAsync_EqualTimestampDifferentPosition_ReturnsConflict()
    {
        var repository = new FakeTrackingRepository();
        var service = CreateService(repository);
        await service.CreateAsync(Guid.NewGuid(), Coordinates(), new TargetAddress(-23.59, -46.65), CancellationToken.None);

        var outcome = await service.UpdateAsync(
            repository.Stored!.TrackId, Coordinates(latitude: -23.9), false, CancellationToken.None);

        Assert.Equal(TrackingUpdateOutcome.CoordinateConflict, outcome);
    }

    [Fact]
    public async Task UpdateAsync_NewerCoordinates_IncrementsVersionAndRenewsTtl()
    {
        var repository = new FakeTrackingRepository();
        var service = CreateService(repository, Time);
        await service.CreateAsync(Guid.NewGuid(), Coordinates(), new TargetAddress(-23.59, -46.65), CancellationToken.None);
        Time.Advance(TimeSpan.FromSeconds(10));
        var outcome = await service.UpdateAsync(repository.Stored!.TrackId, Coordinates(minute: 1), false, CancellationToken.None);
        Assert.Equal(TrackingUpdateOutcome.Updated, outcome);
        Assert.Equal(2, repository.Stored!.Version);
        Assert.Equal(1, repository.Updates);
        Assert.Equal(TimeSpan.FromHours(1), repository.LastTtl);
        Assert.Equal(Time.GetUtcNow(), repository.Stored.UpdatedAt);
    }

    [Fact]
    public async Task UpdateAsync_CloseWithoutCoordinates_SetsClosedStatus()
    {
        var repository = new FakeTrackingRepository();
        var service = CreateService(repository);
        await service.CreateAsync(Guid.NewGuid(), Coordinates(), new TargetAddress(-23.59, -46.65), CancellationToken.None);

        var outcome = await service.UpdateAsync(repository.Stored!.TrackId, null, true, CancellationToken.None);

        Assert.Equal(TrackingUpdateOutcome.Updated, outcome);
        Assert.Equal(TrackingStatus.Closed, repository.Stored!.Status);
        Assert.Equal(2, repository.Stored.Version);
        Assert.NotNull(repository.Stored.ClosedAt);
        Assert.Equal(TimeSpan.FromMinutes(1), repository.LastTtl);
    }

    [Fact]
    public async Task UpdateAsync_RepeatedClosureWithoutCoordinates_IsIdempotentNoOp()
    {
        var repository = new FakeTrackingRepository();
        var service = CreateService(repository);
        await service.CreateAsync(Guid.NewGuid(), Coordinates(), new TargetAddress(-23.59, -46.65), CancellationToken.None);
        await service.UpdateAsync(repository.Stored!.TrackId, null, true, CancellationToken.None);

        var outcome = await service.UpdateAsync(repository.Stored!.TrackId, null, true, CancellationToken.None);

        Assert.Equal(TrackingUpdateOutcome.NoOp, outcome);
        Assert.Equal(1, repository.Updates);
    }

    [Fact]
    public async Task UpdateAsync_AnyUpdateAfterClosure_ReturnsTrackClosed()
    {
        var repository = new FakeTrackingRepository();
        var service = CreateService(repository);
        await service.CreateAsync(Guid.NewGuid(), Coordinates(), new TargetAddress(-23.59, -46.65), CancellationToken.None);
        await service.UpdateAsync(repository.Stored!.TrackId, null, true, CancellationToken.None);

        var withCoordinates = await service.UpdateAsync(repository.Stored!.TrackId, Coordinates(minute: 5), false, CancellationToken.None);
        var withClosure = await service.UpdateAsync(repository.Stored!.TrackId, Coordinates(minute: 5), true, CancellationToken.None);

        Assert.Equal(TrackingUpdateOutcome.TrackClosed, withCoordinates);
        Assert.Equal(TrackingUpdateOutcome.TrackClosed, withClosure);
    }

    [Fact]
    public async Task UpdateAsync_CloseWithSameCoordinates_StillClosesAndRenewsTtl()
    {
        var repository = new FakeTrackingRepository();
        var service = CreateService(repository);
        await service.CreateAsync(Guid.NewGuid(), Coordinates(), new TargetAddress(-23.59, -46.65), CancellationToken.None);

        var outcome = await service.UpdateAsync(repository.Stored!.TrackId, Coordinates(), true, CancellationToken.None);

        Assert.Equal(TrackingUpdateOutcome.Updated, outcome);
        Assert.Equal(TrackingStatus.Closed, repository.Stored.Status);
        Assert.Equal(2, repository.Stored.Version);
        Assert.Equal(1, repository.Updates);
        Assert.Equal(TimeSpan.FromMinutes(1), repository.LastTtl);
    }
}
