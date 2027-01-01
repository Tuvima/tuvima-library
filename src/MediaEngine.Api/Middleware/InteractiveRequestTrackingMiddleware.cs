using MediaEngine.Api.Services;
using MediaEngine.Application.Diagnostics;

namespace MediaEngine.Api.Middleware;

public sealed class InteractiveRequestTrackingMiddleware(
    RequestDelegate next,
    InteractiveRequestTracker tracker)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!ShouldTrack(context.Request.Path))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var http = context.Request;
        var statusPoll = HttpMethods.IsGet(http.Method) &&
            (http.Path == "/playback/playing-now" || http.Path == "/api/v1/watch-together/invites")
            || HttpMethods.IsPost(http.Method) && http.Path == "/auth/session/validate";
        using var request = tracker.Begin(statusPoll);
        await next(context).ConfigureAwait(false);
    }

    private static bool ShouldTrack(PathString path) =>
        !path.StartsWithSegments("/health")
        && !path.StartsWithSegments("/swagger")
        && !path.StartsWithSegments("/intercom");
}
