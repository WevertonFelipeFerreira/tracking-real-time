using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using StackExchange.Redis;
using Tracking.Api.Services;

namespace Tracking.Api;

internal sealed class TrackingRequestMiddleware(RequestDelegate next, ILogger<TrackingRequestMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var started = Stopwatch.GetTimestamp();
        var correlationId = Guid.NewGuid();
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            await next(context);

            // A route can be rejected by ASP.NET before the request handler sees it.
            if (context.Response.StatusCode == StatusCodes.Status415UnsupportedMediaType && !context.Response.HasStarted)
            {
                await TrackingProblems.WriteAsync(context, TrackingProblems.UnsupportedContentType());
            }
        }
        catch (Exception error) when (context.RequestAborted.IsCancellationRequested
            && error is OperationCanceledException or IOException)
        {
            context.Items[TrackingProblems.LogCode] = "client_disconnected";
        }
        catch (Exception error)
        {
            var problem = error switch
            {
                TrackingValidationException trackingProblem => trackingProblem,
                BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => TrackingProblems.BodyTooLarge(),
                BadHttpRequestException or JsonException => TrackingProblems.Validation("Invalid JSON request."),
                RedisException or RedisTimeoutException => TrackingProblems.StoreUnavailable(),
                _ => new TrackingValidationException("internal_error", "An unexpected error occurred.", 500),
            };

            context.Items[TrackingProblems.LogCode] = problem.Code;
            if (context.Response.HasStarted)
            {
                context.Abort();
            }
            else
            {
                context.Response.Clear();
                context.Response.Headers.CacheControl = "no-store";
                await TrackingProblems.WriteAsync(context, problem);
            }
        }
        finally
        {
            var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched";
            var method = context.Request.Method is "GET" or "POST" or "PUT" ? context.Request.Method : "OTHER";
            var code = context.Items.TryGetValue(TrackingProblems.LogCode, out var problemCode) ? problemCode : "none";
            logger.LogInformation(
                "Request {Method} {RouteTemplate} finished with {Status} and {Code} in {DurationMs} ms. Correlation ID: {CorrelationId}",
                method, route, context.Response.StatusCode, code, Stopwatch.GetElapsedTime(started).TotalMilliseconds, correlationId);
        }
    }
}

internal static class TrackingProblems
{
    internal static readonly object LogCode = new();

    internal static TrackingValidationException Validation(string title) =>
        new(TrackingErrorCodes.ValidationError, title, StatusCodes.Status400BadRequest);

    internal static TrackingValidationException TrackNotFound() =>
        new(TrackingErrorCodes.TrackNotFound, "Tracking not found.", StatusCodes.Status404NotFound);

    internal static TrackingValidationException StoreUnavailable() =>
        new(TrackingErrorCodes.RedisUnavailable, "Tracking storage is unavailable.", StatusCodes.Status503ServiceUnavailable);

    internal static TrackingValidationException BodyTooLarge() =>
        new("payload_too_large", "Request body exceeds 16 KiB.", StatusCodes.Status413PayloadTooLarge);

    internal static TrackingValidationException UnsupportedContentType() =>
        new("unsupported_media_type", "Content type must be UTF-8 application/json.", StatusCodes.Status415UnsupportedMediaType);

    internal static TrackingValidationException RequestLimit() =>
        new("rate_limit_exceeded", "Request rate limit exceeded.", StatusCodes.Status429TooManyRequests);

    internal static TrackingValidationException ConnectionLimit() =>
        new("sse_connection_limit", "Tracking connection limit exceeded.", StatusCodes.Status429TooManyRequests);

    internal static async Task WriteAsync(HttpContext context, TrackingValidationException problem)
    {
        context.Items[LogCode] = problem.Code;
        if (problem.Status == StatusCodes.Status429TooManyRequests)
        {
            context.Response.Headers.RetryAfter = "60";
        }

        var extensions = new Dictionary<string, object?> { ["code"] = problem.Code };
        if (problem.Status == StatusCodes.Status400BadRequest)
        {
            extensions["errors"] = new Dictionary<string, string[]> { ["request"] = [problem.Title] };
        }

        await Results.Problem(
            type: "about:blank",
            statusCode: problem.Status,
            title: problem.Title,
            detail: problem.Title,
            extensions: extensions).ExecuteAsync(context);
    }
}
