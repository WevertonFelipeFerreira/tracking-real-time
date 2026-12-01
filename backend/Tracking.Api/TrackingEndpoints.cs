using Tracking.Api.Domain;
using Tracking.Api.Repositories;
using Tracking.Api.Services;
using Tracking.Api.Sse;

namespace Tracking.Api;

internal static class TrackingEndpoints
{
    internal static void MapTrackingEndpoints(this WebApplication app)
    {
        app.MapGet("/health/live", () => Results.Ok(new { status = "healthy" }));
        app.MapGet("/health/ready", CheckReadinessAsync);

        app.MapPost("/track", CreateTrackingAsync)
            .Accepts<CreateTrackingRequest>("application/json")
            .Produces<CreateTrackingResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireRateLimiting("post");

        app.MapPut("/track/{trackId}", UpdateTrackingAsync)
            .Accepts<UpdateTrackingRequest>("application/json")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireRateLimiting("put");

        app.MapGet("/track/{trackId}/events", StreamTrackingEvents)
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireRateLimiting("sse");
    }

    private static async Task<IResult> CheckReadinessAsync(RedisConnection connection, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var multiplexer = await connection.GetAsync(timeout.Token);
            await multiplexer.GetDatabase().PingAsync().WaitAsync(timeout.Token);
            return Results.Ok(new { status = "healthy" });
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw TrackingProblems.StoreUnavailable();
        }
    }

    private static async Task<IResult> CreateTrackingAsync(HttpContext context, TimeProvider timeProvider, TrackingOptions options)
    {
        var request = await TrackingRequest.ReadJsonAsync<CreateTrackingRequest>(context);
        var orderId = TrackingRequest.ParseIdentifier(request.OrderId);
        var coordinates = ParseCoordinates(request.Coordinates, timeProvider, options);
        TrackingValidation.ValidateLatitude(request.TargetAddress.Latitude);
        TrackingValidation.ValidateLongitude(request.TargetAddress.Longitude);
        var destination = new TargetAddress(request.TargetAddress.Latitude, request.TargetAddress.Longitude);

        var service = context.RequestServices.GetRequiredService<ITrackingService>();
        var (trackId, token) = await service.CreateAsync(orderId, coordinates, destination, context.RequestAborted);
        return Results.Created($"/track/{trackId}", new CreateTrackingResponse(trackId, token, TrackingStatus.OnTheWay));
    }

    private static async Task<IResult> UpdateTrackingAsync(string trackId, HttpContext context, TimeProvider timeProvider, TrackingOptions options)
    {
        var normalizedTrackId = TrackingRequest.ParseIdentifier(trackId).ToString("D");
        var request = await TrackingRequest.ReadJsonAsync<UpdateTrackingRequest>(context);
        var close = request.Status == TrackingStatus.Closed;
        if ((request.Status is not null && !close) || (request.Coordinates is null && !close))
        {
            throw TrackingProblems.Validation("Coordinates or the closed status are required.");
        }

        var coordinates = request.Coordinates is null ? null : ParseCoordinates(request.Coordinates, timeProvider, options);
        var service = context.RequestServices.GetRequiredService<ITrackingService>();
        var outcome = await service.UpdateAsync(normalizedTrackId, coordinates, close, context.RequestAborted);
        return outcome switch
        {
            TrackingUpdateOutcome.Updated or TrackingUpdateOutcome.NoOp => Results.NoContent(),
            TrackingUpdateOutcome.TrackNotFound => throw TrackingProblems.TrackNotFound(),
            TrackingUpdateOutcome.StaleCoordinates => throw new TrackingValidationException(TrackingErrorCodes.StaleCoordinates, "Coordinates are older than the current position.", 409),
            TrackingUpdateOutcome.CoordinateConflict => throw new TrackingValidationException(TrackingErrorCodes.CoordinateConflict, "Coordinates conflict with the current position.", 409),
            TrackingUpdateOutcome.TrackClosed => throw new TrackingValidationException(TrackingErrorCodes.TrackClosed, "Tracking is closed.", 409),
            _ => throw TrackingProblems.StoreUnavailable(),
        };
    }

    private static IResult StreamTrackingEvents(
        string trackId, string? trackToken, HttpContext context, TrackingOptions options, TimeProvider timeProvider)
    {
        var normalizedTrackId = TrackingRequest.ParseIdentifier(trackId).ToString("D");
        if (context.Request.Query["trackToken"].Count != 1 || !TokenHasher.IsValidFormat(trackToken))
        {
            throw TrackingProblems.Validation("Invalid tracking token.");
        }

        return new TrackingEventStream(
            normalizedTrackId, TokenHasher.Hash(trackToken!),
            context.RequestServices.GetRequiredService<ITrackingRepository>(),
            context.RequestServices.GetRequiredService<ITrackingBroadcaster>(),
            context.RequestServices.GetRequiredService<SseConnectionLimits>(),
            options,
            timeProvider,
            context.RequestServices.GetRequiredService<IHostApplicationLifetime>());
    }

    private static GeoCoordinates ParseCoordinates(CoordinateDto coordinates, TimeProvider timeProvider, TrackingOptions options)
    {
        var time = TrackingValidation.ParseTimestamp(coordinates.Time, timeProvider, options.MaxFutureSkewSeconds);
        TrackingValidation.ValidateLatitude(coordinates.Latitude);
        TrackingValidation.ValidateLongitude(coordinates.Longitude);
        return new GeoCoordinates(time, coordinates.Latitude, coordinates.Longitude);
    }
}
