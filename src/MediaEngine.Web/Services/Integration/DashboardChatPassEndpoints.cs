using System.Security.Claims;
using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Web.Services.Integration;

/// <summary>
/// The Dashboard's two small routes for the chat pass (spec watch-together-v4 D28, contract 14.4), read by this browser's own pages only. The pass is a
/// bearer secret from this session's Tuvima ID sign-in: it is served to the signed-in browser session that holds it and nobody else (401 without a
/// session, 403 for a request from another origin), never cached (<c>Cache-Control: no-store</c>), never in an address, and never logged. 204 when there is none.
/// <c>GET /api/chat/pass/status</c> carries no secret: whether a pass is held, and whether "Sign in with Tuvima ID to chat" could be offered.
/// </summary>
internal static class DashboardChatPassEndpoints
{
    internal const string PassPath = "/api/chat/pass";
    internal const string StatusPath = "/api/chat/pass/status";

    /// <summary>The authentication method of a sign-in made through an outside identity provider, Tuvima ID included (never a Library sign-in).</summary>
    private const string OutsideProviderMethod = "Oidc";

    internal static WebApplication MapDashboardChatPassEndpoints(this WebApplication app)
    {
        // Authentication is checked here, not by the challenge pipeline: a script or page asking for JSON gets a plain 401, never a redirect to a sign-in page.
        app.MapGet(PassPath, IResult (HttpContext context) =>
        {
            if (Refuse(context) is { } refusal)
            {
                return refusal;
            }

            NoStore(context);
            if (SessionOf(context.User) is not { } sessionId
                || context.RequestServices.GetService<DashboardChatPassStore>()?.Get(sessionId) is not { } held)
            {
                return Results.NoContent();
            }

            return Results.Json(new ChatPassResponse { Pass = held.Pass, ExpiresAt = held.ExpiresAt });
        }).AllowAnonymous();

        app.MapGet(StatusPath, async Task<IResult> (HttpContext context, DashboardIdentityClient identity) =>
        {
            if (Refuse(context) is { } refusal)
            {
                return refusal;
            }

            NoStore(context);
            var hasPass = SessionOf(context.User) is { } sessionId
                && context.RequestServices.GetService<DashboardChatPassStore>()?.Get(sessionId) is not null;

            // Offered to a person signed in with a Library sign-in (never one signed in through an outside provider, who either has a pass or was not
            // given one) while Tuvima ID sign-in is available on this server. Whether the plan covers chat is the Social client's to say.
            var canOffer = false;
            if (!hasPass
                && !string.Equals(context.User.FindFirstValue("tuvima:authentication_method"), OutsideProviderMethod, StringComparison.OrdinalIgnoreCase))
            {
                canOffer = (await identity.GetSignInMethodsAsync(context.RequestAborted).ConfigureAwait(false))?.TuvimaId is { Available: true };
            }

            return Results.Json(new ChatPassStatusResponse { HasPass = hasPass, CanOffer = canOffer });
        }).AllowAnonymous();

        return app;
    }

    /// <summary>The Engine session id the browser is signed in with, from its own sign-in cookie.</summary>
    internal static Guid? SessionOf(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue("tuvima:session_id"), out var id) && id != Guid.Empty ? id : null;

    private static void NoStore(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
    }

    private static IResult? Refuse(HttpContext context)
    {
        // Same-origin only: a browser says where the request came from, and a request from another site (or typed in the address bar) is refused. A
        // request that says nothing (the page's own script in an older browser, a test) is judged by the sign-in alone.
        var site = context.Request.Headers["Sec-Fetch-Site"].ToString();
        if (site.Length > 0 && !string.Equals(site, "same-origin", StringComparison.OrdinalIgnoreCase))
        {
            NoStore(context);
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        if (context.User.Identity?.IsAuthenticated != true)
        {
            NoStore(context);
            return Results.Unauthorized();
        }

        return null;
    }
}
