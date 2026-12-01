using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Tracking.Api;
using Tracking.Api.Repositories;
using Tracking.Api.Services;
using Tracking.Api.Sse;

if (args is ["--health-check"])
{
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    try
    {
        using var response = await client.GetAsync("http://127.0.0.1:8080/health/ready");
        Environment.ExitCode = response.IsSuccessStatusCode ? 0 : 1;
    }
    catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
    {
        Environment.ExitCode = 1;
    }

    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.None);
builder.Logging.AddFilter("Microsoft.Extensions.Hosting.Internal", LogLevel.None);

builder.Services.AddOptions<TrackingOptions>()
    .BindConfiguration("Tracking")
    .Validate(TrackingOptions.IsValid, "Tracking configuration is invalid.")
    .ValidateOnStart();
builder.Services.AddOptions<ForwardedHeadersOptions>().Configure<IOptions<TrackingOptions>>((forwarding, tracking) =>
{
    forwarding.KnownIPNetworks.Clear();
    forwarding.KnownProxies.Clear();
    forwarding.ForwardedHeaders = ForwardedHeaders.None;
    if (IPAddress.TryParse(tracking.Value.TrustedProxy, out var proxy))
    {
        forwarding.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
        forwarding.ForwardLimit = 1;
        forwarding.KnownProxies.Add(proxy);
    }
});

builder.Services.AddSingleton(service => service.GetRequiredService<IOptions<TrackingOptions>>().Value);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(_ => new RedisConnection(builder.Configuration["Redis:ConnectionString"] ?? "localhost:6379"));
builder.Services.AddSingleton<ITrackingRepository, RedisTrackingRepository>();
builder.Services.AddSingleton<ITrackingTokenGenerator, TrackingTokenGenerator>();
builder.Services.AddSingleton<ITrackingBroadcaster, TrackingBroadcaster>();
builder.Services.AddSingleton<SseConnectionLimits>();
builder.Services.AddScoped<ITrackingService, TrackingService>();
builder.Services.AddHostedService<RedisNotificationSubscriber>();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, _) =>
    {
        await TrackingProblems.WriteAsync(context.HttpContext, TrackingProblems.RequestLimit());
    };

    options.AddPolicy("post", context => Limit(context, GetOptions(context).PostPerMinute));
    options.AddPolicy("put", context => Limit(context, GetOptions(context).PutPerMinute));
    options.AddPolicy("sse", context => Limit(context, GetOptions(context).SsePerMinute));
});

builder.Services.AddOpenApi();

var app = builder.Build();

app.UseForwardedHeaders();
app.UseRouting();
app.UseMiddleware<TrackingRequestMiddleware>();
app.UseRateLimiter();

app.MapTrackingEndpoints();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.Run();

static TrackingOptions GetOptions(HttpContext context) => context.RequestServices.GetRequiredService<TrackingOptions>();

static RateLimitPartition<string> Limit(HttpContext context, int permits) =>
    RateLimitPartition.GetFixedWindowLimiter(TrackingRequest.ClientPartition(context), _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = permits,
        Window = TimeSpan.FromMinutes(1),
    });

public partial class Program;
