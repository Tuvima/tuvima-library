using System.Threading.RateLimiting;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Domain.Configuration;
using Microsoft.AspNetCore.RateLimiting;

namespace MediaEngine.Api.DependencyInjection;

/// <summary>
/// The Engine's request rate limits: one named limit for each kind of traffic and a global default for every other route.
/// Called from <c>Program.cs</c> once the configuration is loaded. The limiter runs before sign-in in the pipeline
/// (<see cref="EnginePipelineExtensions"/>), so credential floods are rejected before any identity store is consulted.
/// </summary>
public static class EngineRateLimitingServiceCollectionExtensions
{
    public static IServiceCollection AddEngineRateLimiting(this IServiceCollection services, RateLimitingSettings rateLimits)
    {
        // The light status checks the Dashboard repeats every few seconds are exempt, so a busy page can never turn the
        // whole app into "Engine unavailable".
        string[] globalLimiterExemptPaths =
        [
            "/system/status", "/health", "/health/live",
            "/auth/bootstrap/status", "/ingestion/queue-progress", "/api/v1/companion/devices",
        ];
        string[] globalLimiterExemptPrefixes =
        [
            "/swagger",
            "/stream",
            "/read",
            "/playback",
        ];

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (rejectedContext, ct) =>
            {
                var context = rejectedContext.HttpContext;
                var seconds = 5;
                if (rejectedContext.Lease.TryGetMetadata(
                        MetadataName.RetryAfter,
                        out var retryAfter))
                {
                    seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
                    context.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                // The apps already handle slow_down while waiting for approval. An empty 429 ends pairing.
                // Do not inspect a token or change the limit to tell the device when it can try again.
                if (context.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == "oauth-token")
                {
                    context.Response.Headers.CacheControl = "no-store";
                    await context.Response.WriteAsJsonAsync(new OAuthErrorResponse
                    {
                        Error = "slow_down",
                        ErrorDescription = "Wait before asking again.",
                        Interval = seconds,
                    }, ct);
                }
            };
            options.AddPolicy("key_generation", context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = rateLimits.KeyGeneration.PermitLimit,
                        Window = TimeSpan.FromMinutes(rateLimits.KeyGeneration.WindowMinutes),
                    }));
            options.AddPolicy("authentication", context => AuthenticationRateLimitPartition.For(context));
            options.AddPolicy("authentication-session", context => AuthenticationRateLimitPartition.ForSession(context));
            options.AddPolicy("oauth-token", context => AuthenticationRateLimitPartition.ForToken(context));
            // Live updates: the token mint and each hub keep separate budgets (see LiveUpdatesRateLimitPolicies).
            options.AddPolicy(LiveUpdatesRateLimitPolicies.TokenMint, LiveUpdatesRateLimitPolicies.ForTokenMint);
            options.AddPolicy(LiveUpdatesRateLimitPolicies.IntercomHub, LiveUpdatesRateLimitPolicies.ForHub);
            options.AddPolicy(LiveUpdatesRateLimitPolicies.ApplicationEventsHub, LiveUpdatesRateLimitPolicies.ForHub);
            // Starting a cast session mints a secret link, so it is limited per paired device (else per address).
            options.AddPolicy("cast_grants", context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.User.FindFirst(MediaEngine.Api.Security.TuvimaClaimTypes.DeviceId)?.Value
                        ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 20,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    }));
            options.AddPolicy("streaming", context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = rateLimits.Streaming.PermitLimit,
                        Window = TimeSpan.FromMinutes(rateLimits.Streaming.WindowMinutes),
                    }));
            // A reader fetches many byte ranges per book; count them per signed-in session, not per shared Dashboard address.
            options.AddPolicy("reader_files", context =>
                ReaderFileRateLimitPartition.For(context, rateLimits.ReaderFiles, rateLimits.Streaming));
            // HLS uses many short segment/playlist requests. Bound simultaneous work
            // instead of exhausting the ordinary file-stream start quota mid-film.
            options.AddPolicy("adaptive_streaming", context =>
                RateLimitPartition.GetConcurrencyLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new ConcurrencyLimiterOptions
                    {
                        PermitLimit = 8,
                        QueueLimit = 64,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                    }));
            // Thumbnails are a bounded image-grid workload, not long-lived media streams.
            options.AddPolicy("view_images", context =>
                RateLimitPartition.GetConcurrencyLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new ConcurrencyLimiterOptions
                    {
                        PermitLimit = 8,
                        QueueLimit = 128,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                    }));
            options.AddPolicy("general", context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    ReaderFileRateLimitPartition.SessionKey(context) ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = rateLimits.General.PermitLimit,
                        Window = TimeSpan.FromMinutes(rateLimits.General.WindowMinutes),
                    }));
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                var path = context.Request.Path.Value ?? string.Empty;
                var isExempt =
                    globalLimiterExemptPaths.Any(exempt =>
                        path.Equals(exempt, StringComparison.OrdinalIgnoreCase))
                    || globalLimiterExemptPrefixes.Any(prefix =>
                        path.Equals(prefix, StringComparison.OrdinalIgnoreCase)
                        || path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
                    // One piece of a resumable upload into the Import folder: a big file is hundreds of these, and the sender is already an
                    // administrator (the other upload actions stay under the general limit).
                    || ImportUploadEndpoints.IsPieceRoute(context);
                if (isExempt)
                {
                    return RateLimitPartition.GetNoLimiter("exempt");
                }

                return RateLimitPartition.GetFixedWindowLimiter(
                    ViewImageRateLimitPartition.Key(context),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = rateLimits.General.PermitLimit,
                        Window = TimeSpan.FromMinutes(rateLimits.General.WindowMinutes),
                    });
            });
        });
        return services;
    }
}
