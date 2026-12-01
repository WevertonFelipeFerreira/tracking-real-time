using Microsoft.Extensions.Time.Testing;
using Tracking.Api.Services;
using Xunit;

namespace Tracking.Tests;

public class TrackingValidationTests
{
    private static readonly FakeTimeProvider Time = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData(0, true)]
    [InlineData(-90, true)]
    [InlineData(90, true)]
    [InlineData(-90.0001, false)]
    [InlineData(90.0001, false)]
    [InlineData(double.NaN, false)]
    [InlineData(double.PositiveInfinity, false)]
    public void ValidateLatitude_AcceptsFiniteRangeIncludingZero(double latitude, bool valid)
    {
        if (valid)
        {
            TrackingValidation.ValidateLatitude(latitude);
        }
        else
        {
            Assert.Throws<TrackingValidationException>(() => TrackingValidation.ValidateLatitude(latitude));
        }
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(-180, true)]
    [InlineData(180, true)]
    [InlineData(-180.5, false)]
    [InlineData(180.5, false)]
    public void ValidateLongitude_AcceptsFiniteRangeIncludingZero(double longitude, bool valid)
    {
        if (valid)
        {
            TrackingValidation.ValidateLongitude(longitude);
        }
        else
        {
            Assert.Throws<TrackingValidationException>(() => TrackingValidation.ValidateLongitude(longitude));
        }
    }

    [Theory]
    [InlineData("2026-12-01T12:00:00Z", true)]
    [InlineData("2026-12-01T09:00:00-03:00", true)]
    [InlineData("2026-12-01T11:59:59.1234567Z", true)]
    [InlineData("2026-12-01T12:00:00", false)]
    [InlineData("12/01/2026 12:00:00 +00:00", false)]
    [InlineData("2026-12-01 12:00:00Z", false)]
    [InlineData("not-a-timestamp", false)]
    public void ParseTimestamp_RequiresExplicitOffsetOrZ(string value, bool valid)
    {
        if (valid)
        {
            var parsed = TrackingValidation.ParseTimestamp(value, Time);
            Assert.Equal(TimeSpan.Zero, parsed.Offset);
        }
        else
        {
            Assert.Throws<TrackingValidationException>(() => TrackingValidation.ParseTimestamp(value, Time));
        }
    }

    [Fact]
    public void ParseTimestamp_RejectsFutureSkewBeyondFiveMinutes()
    {
        Assert.Throws<TrackingValidationException>(
            () => TrackingValidation.ParseTimestamp("2026-12-01T12:06:00Z", Time));
    }

    [Fact]
    public void ParseTimestamp_AcceptsFutureSkewWithinFiveMinutes()
    {
        var parsed = TrackingValidation.ParseTimestamp("2026-12-01T12:04:00Z", Time);

        Assert.Equal(new DateTimeOffset(2026, 12, 1, 12, 4, 0, TimeSpan.Zero), parsed);
    }
}
