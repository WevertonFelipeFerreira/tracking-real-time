using Tracking.Api.Domain;
using Tracking.Api.Sse;
using Xunit;

namespace Tracking.Tests;

public class TrackingProjectionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Project_ActiveTracking_KeepsCoordinatesAndTarget()
    {
        var snapshot = new TrackingSnapshot(
            "6ea7f759-1fba-4d9b-b3b8-a1935191b902", Guid.NewGuid(), TrackingStatus.OnTheWay,
            new GeoCoordinates(Now, -23.58828, -46.64164), new TargetAddress(-23.59, -46.65),
            3, Now, Now, null);

        var projection = TrackingEventStream.Project(snapshot);

        Assert.Equal(3, projection.Version);
        Assert.Equal(TrackingStatus.OnTheWay, projection.Status);
        Assert.NotNull(projection.Coordinates);
        Assert.Equal(-23.58828, projection.Coordinates!.Latitude);
        Assert.Equal(-46.64164, projection.Coordinates.Longitude);
        Assert.Equal(-23.59, projection.TargetAddress!.Latitude);
        Assert.Equal(-46.65, projection.TargetAddress.Longitude);
        Assert.DoesNotContain("orderId", System.Text.Json.JsonSerializer.Serialize(projection));
    }

    [Fact]
    public void Project_ClosedTracking_SerializesExplicitNulls()
    {
        var snapshot = new TrackingSnapshot(
            "6ea7f759-1fba-4d9b-b3b8-a1935191b902", Guid.NewGuid(), TrackingStatus.Closed,
            new GeoCoordinates(Now, -23.58828, -46.64164), new TargetAddress(-23.59, -46.65),
            4, Now, Now, Now);

        var projection = TrackingEventStream.Project(snapshot);
        var json = System.Text.Json.JsonSerializer.Serialize(
            projection, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        Assert.Equal(TrackingStatus.Closed, projection.Status);
        Assert.Null(projection.Coordinates!.Time);
        Assert.Null(projection.Coordinates.Latitude);
        Assert.Null(projection.Coordinates.Longitude);
        Assert.Null(projection.TargetAddress!.Latitude);
        Assert.Null(projection.TargetAddress.Longitude);
        // Explicit null fields must be present in the wire payload.
        Assert.Contains("\"coordinates\":{\"time\":null,\"latitude\":null,\"longitude\":null}", json);
        Assert.Contains("\"targetAddress\":{\"latitude\":null,\"longitude\":null}", json);
    }
}
