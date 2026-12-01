using System.Globalization;

namespace Tracking.Api.Services;

/// <summary>Stable error codes exposed through ProblemDetails payloads.</summary>
public static class TrackingErrorCodes
{
    public const string ValidationError = "validation_error";
    public const string TrackNotFound = "track_not_found";
    public const string StaleCoordinates = "stale_coordinates";
    public const string CoordinateConflict = "coordinate_conflict";
    public const string TrackClosed = "track_closed";
    public const string RedisUnavailable = "redis_unavailable";
}

public sealed class TrackingValidationException(string code, string title, int status) : Exception(title)
{
    public string Code { get; } = code;
    public string Title { get; } = title;
    public int Status { get; } = status;
}

public static class TrackingValidation
{
    private static readonly string[] TimestampFormats =
    [
        "yyyy-MM-dd'T'HH:mmK",
        "yyyy-MM-dd'T'HH:mm:ssK",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
    ];

    public static void ValidateLatitude(double latitude)
    {
        if (!double.IsFinite(latitude) || latitude < -90 || latitude > 90)
        {
            throw TrackingProblems.Validation("Invalid latitude.");
        }
    }

    public static void ValidateLongitude(double longitude)
    {
        if (!double.IsFinite(longitude) || longitude < -180 || longitude > 180)
        {
            throw TrackingProblems.Validation("Invalid longitude.");
        }
    }

    public static DateTimeOffset ParseTimestamp(string value, TimeProvider timeProvider, int maxFutureSkewSeconds = 300)
    {
        var hasOffset = value.EndsWith('Z') || (value.Length >= 6 && value[^6] is '+' or '-');
        if (!hasOffset || !DateTimeOffset.TryParseExact(
            value, TimestampFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            throw TrackingProblems.Validation("Invalid timestamp.");
        }

        if (parsed - timeProvider.GetUtcNow() > TimeSpan.FromSeconds(maxFutureSkewSeconds))
        {
            throw TrackingProblems.Validation("Timestamp is too far in the future.");
        }

        return parsed.ToUniversalTime();
    }
}
