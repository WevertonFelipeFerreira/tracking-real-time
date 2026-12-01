using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Tracking.Api.Repositories;
using Tracking.Api.Services;
using Tracking.Api.Sse;
using Xunit;

namespace Tracking.Tests;

public sealed class TrackingEndpointTests : IClassFixture<WebApplicationFactory<Program>>, IDisposable
{
    private const string SyntheticCoordinates = """{"time":"2000-01-01T12:00:00.1234567Z","latitude":0,"longitude":0}""";
    private const string SyntheticCreate = """{"orderId":"123e4567-e89b-42d3-a456-426614174000","coordinates":""" + SyntheticCoordinates
        + ""","targetAddress":{"latitude":0,"longitude":0}}""";
    private const string SyntheticWrongToken = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private readonly WebApplicationFactory<Program> _factory;

    public TrackingEndpointTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                var subscriber = services.Single(service => service.ServiceType == typeof(IHostedService)
                    && service.ImplementationType == typeof(RedisNotificationSubscriber));
                services.Remove(subscriber);
                services.AddSingleton<FakeTrackingRepository>();
                services.AddSingleton<ITrackingRepository>(provider => provider.GetRequiredService<FakeTrackingRepository>());
            });
        });
    }

    private FakeTrackingRepository Repository => _factory.Services.GetRequiredService<FakeTrackingRepository>();

    [Fact]
    public async Task Post_ValidTracking_ReturnsServerAssignedInitialStatus()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync("/track", Json(SyntheticCreate));
        using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("onTheWay", body.RootElement.GetProperty("status").GetString());
        Assert.Equal(3, body.RootElement.EnumerateObject().Count());
    }

    [Theory]
    [InlineData("")]
    [InlineData("?trackToken=short")]
    [InlineData("?trackToken=" + SyntheticWrongToken + "&trackToken=" + SyntheticWrongToken)]
    public async Task SseHandshake_InvalidToken_Returns400WithoutRepositoryRead(string query)
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync($"/track/{Guid.NewGuid()}/events{query}");

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "validation_error");
        Assert.Equal(0, Repository.TokenReads);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task SseHandshake_InvalidTrackId_Returns400WithoutRepositoryRead(string trackId)
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync($"/track/{trackId}/events?trackToken={SyntheticWrongToken}");

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "validation_error");
        Assert.Equal(0, Repository.TokenReads);
    }

    [Fact]
    public async Task SseHandshake_UnknownTrackAndWrongToken_ReturnIdenticalProblem()
    {
        using var client = _factory.CreateClient();
        var tracking = await CreateTrackingAsync(client);

        using var unknown = await client.GetAsync($"/track/{Guid.NewGuid()}/events?trackToken={tracking.TrackToken}");
        using var wrongToken = await client.GetAsync($"/track/{tracking.TrackId}/events?trackToken={SyntheticWrongToken}");

        await AssertProblemAsync(unknown, HttpStatusCode.NotFound, "track_not_found");
        await AssertProblemAsync(wrongToken, HttpStatusCode.NotFound, "track_not_found");
        Assert.Equal(await unknown.Content.ReadAsStringAsync(), await wrongToken.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SseHandshake_ExpiredDuringRevalidation_Returns404BeforeStreaming()
    {
        using var client = _factory.CreateClient();
        var tracking = await CreateTrackingAsync(client);
        Repository.RemoveOnRevalidation = true;

        using var response = await client.GetAsync(tracking.EventsPath);

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "track_not_found");
        Assert.Equal(2, Repository.TokenReads);
    }

    [Fact]
    public async Task SseHandshake_ClosedTrack_EmitsRetryAndExactlyOneSanitizedSnapshot()
    {
        using var client = _factory.CreateClient();
        var tracking = await CreateTrackingAsync(client);
        using var closure = await client.PutAsync($"/track/{tracking.TrackId}", Json("""{"status":"closed","coordinates":""" + SyntheticCoordinates + "}"));
        Assert.Equal(HttpStatusCode.NoContent, closure.StatusCode);

        using var response = await client.GetAsync(tracking.EventsPath);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-store, no-transform", response.Headers.CacheControl?.ToString());
        Assert.Equal("no", Assert.Single(response.Headers.GetValues("X-Accel-Buffering")));
        Assert.StartsWith("retry: 3000\n\nid: 2\nevent: tracking\ndata: ", body);
        Assert.Contains("\"coordinates\":{\"time\":null,\"latitude\":null,\"longitude\":null}", body);
        Assert.Contains("\"targetAddress\":{\"latitude\":null,\"longitude\":null}", body);
        Assert.DoesNotContain("orderId", body);
        Assert.EndsWith("\n\n", body);
        Assert.Equal(1, body.Split("event: tracking", StringSplitOptions.None).Length - 1);
        Assert.Equal(1, Repository.Updates);
    }

    [Fact]
    public async Task SseStream_WakeUpsEmitLatestVersionAndThenEndOnExpiry()
    {
        using var client = _factory.CreateClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var tracking = await CreateTrackingAsync(client);
        var broadcaster = _factory.Services.GetRequiredService<ITrackingBroadcaster>();
        using var request = new HttpRequestMessage(HttpMethod.Get, tracking.EventsPath);
        request.Headers.Add("Last-Event-ID", "50");

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var reader = new StreamReader(stream);
        Assert.Equal("retry: 3000", await reader.ReadLineAsync(timeout.Token));
        Assert.Equal("", await reader.ReadLineAsync(timeout.Token));
        Assert.Equal("id: 1", await reader.ReadLineAsync(timeout.Token));
        Assert.Equal("event: tracking", await reader.ReadLineAsync(timeout.Token));
        Assert.Contains("1234567", await reader.ReadLineAsync(timeout.Token));
        Assert.Equal("", await reader.ReadLineAsync(timeout.Token));

        using var update = await client.PutAsync($"/track/{tracking.TrackId}",
            Json("""{"coordinates":{"time":"2000-01-01T12:01:00Z","latitude":10,"longitude":20}}"""), timeout.Token);
        Assert.Equal(HttpStatusCode.NoContent, update.StatusCode);
        broadcaster.Notify(tracking.TrackId);
        Assert.Equal("id: 2", await reader.ReadLineAsync(timeout.Token));
        Assert.Equal("event: tracking", await reader.ReadLineAsync(timeout.Token));
        Assert.Contains("\"latitude\":10", await reader.ReadLineAsync(timeout.Token));
        Assert.Equal("", await reader.ReadLineAsync(timeout.Token));

        Repository.Expire();
        broadcaster.Notify(tracking.TrackId);
        Assert.Equal("event: tracking-not-found", await reader.ReadLineAsync(timeout.Token));
        Assert.Equal("data: {\"code\":\"track_not_found\"}", await reader.ReadLineAsync(timeout.Token));
        Assert.Equal("", await reader.ReadLineAsync(timeout.Token));
        Assert.Null(await reader.ReadLineAsync(timeout.Token));
    }

    [Theory]
    [InlineData("""{"status":"Closed"}""")]
    [InlineData("""{"status":"onTheWay"}""")]
    [InlineData("""{"status":null,"coordinates":""" + SyntheticCoordinates + "}")]
    [InlineData("""{"status":"closed","coordinates":null}""")]
    [InlineData("""{"status":"closed","status":"closed"}""")]
    [InlineData("""{"coordinates":{"time":"2000-01-01T12:00:00Z","latitude":"0","longitude":0}}""")]
    [InlineData("""{"coordinates":{"time":"2000-01-01T12:00:00Z","latitude":0}}""")]
    [InlineData("""{"coordinates":{"time":"2000-01-01T12:00:00Z","latitude":0,"latitude":1,"longitude":0}}""")]
    [InlineData("""{"coordinates":{"time":null,"latitude":0,"longitude":0}}""")]
    [InlineData("""{"status":"closed","trackToken":"short"}""")]
    public async Task Put_InvalidBody_Returns400WithoutMutatingTrack(string body)
    {
        using var client = _factory.CreateClient();
        var tracking = await CreateTrackingAsync(client);

        using var response = await client.PutAsync($"/track/{tracking.TrackId}", Json(body));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "validation_error");
        Assert.Equal(0, Repository.Updates);
    }

    [Fact]
    public async Task Put_UnknownTrack_Returns404()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PutAsync($"/track/{Guid.NewGuid()}", Json("""{"coordinates":""" + SyntheticCoordinates + "}"));

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "track_not_found");
    }

    [Fact]
    public async Task Put_UpdatesWithoutTokenAndRejectsConflict()
    {
        using var client = _factory.CreateClient();
        var tracking = await CreateTrackingAsync(client);
        var path = $"/track/{tracking.TrackId.ToUpperInvariant()}";

        using var update = await client.PutAsync(path,
            Json("""{"coordinates":{"time":"2000-01-01T12:01:00Z","latitude":10,"longitude":20}}"""));
        using var conflict = await client.PutAsync(path,
            Json("""{"coordinates":{"time":"2000-01-01T12:01:00Z","latitude":11,"longitude":20}}"""));

        Assert.Equal(HttpStatusCode.NoContent, update.StatusCode);
        await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "coordinate_conflict");
        Assert.Equal(1, Repository.Updates);
    }

    [Fact]
    public async Task Put_InconsistentRepository_Returns503WithoutMutation()
    {
        using var client = _factory.CreateClient();
        Repository.Inconsistent = true;

        using var response = await client.PutAsync($"/track/{Guid.NewGuid()}", Json("""{"status":"closed"}"""));

        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "redis_unavailable");
        Assert.Equal(0, Repository.Updates);
    }

    [Theory]
    [InlineData("""{"orderId":"00000000-0000-0000-0000-000000000000","coordinates":""" + SyntheticCoordinates
        + ""","targetAddress":{"latitude":0,"longitude":0}}""")]
    [InlineData("""{"orderId":"123e4567e89b42d3a456426614174000","coordinates":""" + SyntheticCoordinates
        + ""","targetAddress":{"latitude":0,"longitude":0}}""")]
    [InlineData("""{"orderId":"123e4567-e89b-42d3-a456-426614174000","coordinates":null,"targetAddress":{"latitude":0,"longitude":0}}""")]
    [InlineData("""{"orderId":"123e4567-e89b-42d3-a456-426614174000","coordinates":""" + SyntheticCoordinates
        + ""","targetAddress":{"latitude":0,"longitude":0},"status":"closed"}""")]
    public async Task Post_InvalidIdentifierOrShape_Returns400WithoutCreation(string body)
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync("/track", Json(body));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "validation_error");
        Assert.Empty(Repository.CreationAttempts);
    }

    [Fact]
    public async Task Post_BodyOverLimit_Returns413EvenWithoutContentLength()
    {
        using var client = _factory.CreateClient();
        var oversized = SyntheticCreate.PadRight(16 * 1024 + 1);

        using var lengthKnown = await client.PostAsync("/track", Json(oversized));
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(oversized));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/track") { Content = new StreamContent(stream) };
        request.Headers.TransferEncodingChunked = true;
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using var lengthUnknown = await client.SendAsync(request);

        await AssertProblemAsync(lengthKnown, HttpStatusCode.RequestEntityTooLarge, "payload_too_large");
        await AssertProblemAsync(lengthUnknown, HttpStatusCode.RequestEntityTooLarge, "payload_too_large");
        Assert.Empty(Repository.CreationAttempts);

        using var exactlyLimit = await client.PostAsync("/track", Json(SyntheticCreate.PadRight(16 * 1024)));
        Assert.Equal(HttpStatusCode.Created, exactlyLimit.StatusCode);
    }

    [Fact]
    public async Task Post_UnsupportedContentType_Returns415()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync("/track", new StringContent(SyntheticCreate, Encoding.UTF8, "text/plain"));

        await AssertProblemAsync(response, HttpStatusCode.UnsupportedMediaType, "unsupported_media_type");
    }

    [Fact]
    public async Task Post_WhenRateLimitIsExceeded_Returns429WithRetryAfter()
    {
        using var limited = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.PostConfigure<TrackingOptions>(options => options.PostPerMinute = 1)));
        using var client = limited.CreateClient();
        await CreateTrackingAsync(client);

        using var response = await client.PostAsync("/track", Json(SyntheticCreate));

        await AssertProblemAsync(response, HttpStatusCode.TooManyRequests, "rate_limit_exceeded");
        Assert.Equal(TimeSpan.FromSeconds(60), response.Headers.RetryAfter?.Delta);
    }

    [Fact]
    public async Task NoRestSnapshotGetEndpointExists()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync($"/track/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    public void Dispose() => _factory.Dispose();

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static async Task<CreatedTracking> CreateTrackingAsync(HttpClient client)
    {
        using var response = await client.PostAsync("/track", Json(SyntheticCreate));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var tracking = await response.Content.ReadFromJsonAsync<CreatedTracking>();
        Assert.NotNull(tracking);
        Assert.Equal($"/track/{tracking.TrackId}", response.Headers.Location?.OriginalString);
        Assert.Equal(43, tracking.TrackToken.Length);
        return tracking;
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, body.RootElement.GetProperty("code").GetString());
        Assert.Equal((int)status, body.RootElement.GetProperty("status").GetInt32());
        Assert.True(body.RootElement.TryGetProperty("type", out _));
        Assert.True(body.RootElement.TryGetProperty("title", out _));
        Assert.True(body.RootElement.TryGetProperty("detail", out _));
    }

    private sealed record CreatedTracking(string TrackId, string TrackToken)
    {
        public string EventsPath => $"/track/{TrackId}/events?trackToken={TrackToken}";
    }
}
