using System.Net;
using System.Text;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Web.Services.Configuration;
using Microsoft.AspNetCore.Antiforgery;

namespace MediaEngine.Web.Services.Integration;

/// <summary>
/// The Dashboard's two routes for signing in with Tuvima ID (spec tuvima-id-sign-in, ID-WP2). <c>POST /auth/tuvima/start</c> asks the Engine to
/// begin and sends the browser to Tuvima ID; <c>GET /auth/tuvima/callback</c> is the fixed return address every self-hosted app uses (contract
/// 3.2), which hands what Tuvima ID sent to the Engine and acts on the typed answer. The Engine alone holds the server's key and does all the
/// checking; this side only keeps a per-browser secret in an HTTP-only cookie so a sign-in cannot be finished in another browser, and never
/// sees a token, a key or the person's private Tuvima id. The email offered for matching travels in the form body to the Engine, never in an address.
/// </summary>
internal static class DashboardTuvimaIdSignInEndpoints
{
    internal const string BindingCookie = "Tuvima.TuvimaIdSignIn";

    internal static WebApplication MapDashboardTuvimaIdSignInEndpoints(this WebApplication app)
    {
        app.MapPost("/auth/tuvima/start", async Task<IResult> (HttpContext context, DashboardIdentityClient identity, IAntiforgery antiforgery) =>
        {
            if (DashboardAuthenticationEndpoints.RejectIfTooManyAttempts(context) is { } limited)
            {
                return limited;
            }

            await antiforgery.ValidateRequestAsync(context).ConfigureAwait(false);
            var form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
            var purpose = form["purpose"].ToString() == ExternalIdentityTransactionPurposes.Link
                ? ExternalIdentityTransactionPurposes.Link
                : ExternalIdentityTransactionPurposes.SignIn;
            var begun = await identity.BeginTuvimaIdSignInAsync(new BeginTuvimaIdSignInRequest
            {
                Purpose = purpose,
                CallbackOrigin = $"{context.Request.Scheme}://{context.Request.Host}",
                ReturnPath = DashboardAuthenticationEndpoints.SafeReturnUrl(form["returnUrl"].ToString()),
                EmailCheck = form["email"].ToString(),
                ProfileName = form["profileName"].ToString(),
            }, context.RequestAborted).ConfigureAwait(false);

            if (begun is not { Outcome: TuvimaIdSignInBeginOutcomes.Started, AuthorizationUrl: { } url, BrowserBinding: { } binding })
            {
                if (begun?.RetryAfterSeconds is { } wait)
                {
                    context.Response.Headers.RetryAfter = wait.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                return Failure(begun?.Message ?? "Tuvima ID can't be reached right now. Your Library sign-in still works.", begun?.Outcome == TuvimaIdSignInBeginOutcomes.Unreachable || begun is null
                    ? StatusCodes.Status503ServiceUnavailable
                    : StatusCodes.Status400BadRequest);
            }

            context.Response.Cookies.Append(BindingCookie, binding, new CookieOptions
            {
                HttpOnly = true,
                IsEssential = true,
                SameSite = SameSiteMode.Lax,
                Secure = context.Request.IsHttps,
                Path = "/auth/tuvima",
                MaxAge = TimeSpan.FromMinutes(10),
            });
            return Results.Redirect(url);
        }).AllowAnonymous();

        app.MapGet(TuvimaIdSignInRoutes.CallbackPath, async Task<IResult> (HttpContext context, DashboardIdentityClient identity) =>
        {
            if (DashboardAuthenticationEndpoints.RejectIfTooManyAttempts(context) is { } limited)
            {
                return limited;
            }

            var binding = context.Request.Cookies[BindingCookie] ?? string.Empty;
            context.Response.Cookies.Delete(BindingCookie, new CookieOptions { Path = "/auth/tuvima" });
            var completed = await identity.CompleteTuvimaIdSignInAsync(new CompleteTuvimaIdSignInRequest
            {
                State = context.Request.Query["state"].ToString(),
                Code = context.Request.Query["code"].ToString(),
                Error = context.Request.Query["error"].ToString(),
                BrowserBinding = binding,
            }, context.RequestAborted).ConfigureAwait(false);

            if (completed is null)
            {
                return Failure("Library could not reach its Engine just now. Try again in a moment.", StatusCodes.Status503ServiceUnavailable);
            }

            if (completed is not { Outcome: TuvimaIdSignInCompleteOutcomes.Verified, TransactionTicket: { } ticket })
            {
                return Failure(
                    completed.Message ?? "Tuvima ID sign-in did not finish.",
                    completed.Outcome == TuvimaIdSignInCompleteOutcomes.Unreachable ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status400BadRequest);
            }

            var returnUrl = DashboardAuthenticationEndpoints.SafeReturnUrl(completed.ReturnPath);
            if (completed.Purpose == ExternalIdentityTransactionPurposes.Link)
            {
                return await identity.LinkExternalLoginAsync(new LinkAccountExternalLoginRequest { TransactionTicket = ticket }, context.RequestAborted).ConfigureAwait(false) is null
                    ? Failure("Tuvima ID could not be linked to this profile. Nothing was changed.", StatusCodes.Status400BadRequest)
                    : Results.Redirect(returnUrl);
            }

            if (completed.Person != TuvimaIdPersonStates.Known)
            {
                // First sign-in with a private id Library has not seen: nothing is created (contract 4.5). An invitation or a local confirmation
                // links it (spec ID-WP4); until then the person is told to ask the owner.
                return Failure("Ask the owner for an invitation.", StatusCodes.Status403Forbidden);
            }

            var attempt = await identity.CreateTuvimaIdSessionAsync(new ExternalSessionRequest
            {
                TransactionTicket = ticket,
                DeviceId = DashboardAuthenticationEndpoints.EnsureDeviceCookie(context),
                DeviceName = DashboardAuthenticationEndpoints.SanitizeDeviceName(context.Request.Headers.UserAgent.ToString()),
                Client = "Library Dashboard Tuvima ID",
                OriginalClientIngress = context.ClientIngress(),
                OriginalClientIsHttps = context.Request.IsHttps,
            }, context.RequestAborted).ConfigureAwait(false);
            return attempt.Session is not { } issued
                ? Failure(attempt.RefusalMessage ?? "Tuvima ID could not sign you in here. Use your Library sign-in.", StatusCodes.Status403Forbidden)
                : await DashboardAuthenticationEndpoints.FinishSignInAsync(context, issued, returnUrl).ConfigureAwait(false);
        }).AllowAnonymous();

        return app;
    }

    private static IResult Failure(string message, int status) =>
        Results.Content(DashboardAuthenticationEndpoints.LoginFailurePage(message), "text/html", Encoding.UTF8, status);
}
