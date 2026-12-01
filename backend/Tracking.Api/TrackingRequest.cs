using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Net.Http.Headers;
using Tracking.Api.Services;

namespace Tracking.Api;

internal static class TrackingRequest
{
    private const int MaxBodyBytes = 16 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
    };

    internal static string ClientPartition(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        return (address?.IsIPv4MappedToIPv6 == true ? address.MapToIPv4() : address)?.ToString() ?? "unknown";
    }

    internal static Guid ParseIdentifier(string value)
    {
        if (value.Length != 36 || !Guid.TryParseExact(value, "D", out var identifier) || identifier == Guid.Empty)
        {
            throw TrackingProblems.Validation("Invalid identifier.");
        }

        return identifier;
    }

    internal static async Task<T> ReadJsonAsync<T>(HttpContext context) where T : class
    {
        var request = context.Request;
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var contentType)
            || !contentType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || (contentType.Charset.HasValue && !HeaderUtilities.RemoveQuotes(contentType.Charset).Equals("utf-8", StringComparison.OrdinalIgnoreCase)))
        {
            throw TrackingProblems.UnsupportedContentType();
        }

        if (request.ContentLength > MaxBodyBytes)
        {
            throw TrackingProblems.BodyTooLarge();
        }

        // Reading one byte past the limit also handles an unknown or chunked body size.
        var buffer = new byte[MaxBodyBytes + 1];
        var bytesRead = await request.Body.ReadAtLeastAsync(
            buffer, buffer.Length, false, context.RequestAborted);
        if (bytesRead > MaxBodyBytes)
        {
            throw TrackingProblems.BodyTooLarge();
        }

        return JsonSerializer.Deserialize<T>(buffer.AsSpan(0, bytesRead), JsonOptions)
            ?? throw TrackingProblems.Validation("A JSON request object is required.");
    }
}

internal sealed record CreateTrackingRequest(
    [property: JsonRequired] string OrderId,
    [property: JsonRequired] CoordinateDto Coordinates,
    [property: JsonRequired] TargetAddressDto TargetAddress);

internal sealed record UpdateTrackingRequest
{
    public CoordinateDto? Coordinates
    {
        get;
        init => field = value ?? throw new JsonException();
    }

    public string? Status
    {
        get;
        init => field = value ?? throw new JsonException();
    }
}

internal sealed record CoordinateDto(
    [property: JsonRequired] string Time,
    [property: JsonRequired] double Latitude,
    [property: JsonRequired] double Longitude);

internal sealed record TargetAddressDto(
    [property: JsonRequired] double Latitude,
    [property: JsonRequired] double Longitude);

internal sealed record CreateTrackingResponse(string TrackId, string TrackToken, string Status);
