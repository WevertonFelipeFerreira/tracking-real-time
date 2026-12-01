namespace Tracking.Api.Domain;

/// <summary>Case-sensitive tracking status values exposed by the public contract.</summary>
public static class TrackingStatus
{
    public const string OnTheWay = "onTheWay";
    public const string Closed = "closed";
}

/// <summary>A geographic position. Latitude and longitude only, never altitude.</summary>
public sealed record GeoCoordinates(DateTimeOffset Time, double Latitude, double Longitude);

/// <summary>Delivery destination, latitude and longitude only.</summary>
public sealed record TargetAddress(double Latitude, double Longitude);

/// <summary>
/// Complete private snapshot persisted in Redis. Retains the latest location
/// and destination only; no history is ever stored.
/// </summary>
public sealed record TrackingSnapshot(
    string TrackId,
    Guid OrderId,
    string Status,
    GeoCoordinates? Coordinates,
    TargetAddress? TargetAddress,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    DateTimeOffset? ClosedAt);

/// <summary>
/// Public SSE projection. When closed, coordinates remain an object with all
/// fields null and targetAddress remains an object with nulls; null fields are
/// serialized explicitly.
/// </summary>
public sealed record TrackingProjection(
    string TrackId,
    string Status,
    long Version,
    ProjectionCoordinates? Coordinates,
    ProjectionTargetAddress? TargetAddress);

public sealed record ProjectionCoordinates(string? Time, double? Latitude, double? Longitude);

public sealed record ProjectionTargetAddress(double? Latitude, double? Longitude);
