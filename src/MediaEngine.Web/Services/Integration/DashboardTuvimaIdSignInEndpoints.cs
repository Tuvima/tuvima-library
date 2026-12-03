using System.Net;
using System.Text;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Web.Services.Configuration;
using Microsoft.AspNetCore.Antiforgery;

namespace MediaEngine.Web.Services.Integration;

/// <summary>
/// The Dashboard's routes for signing in with Tuvima ID (spec tuvima-id-sign-in, ID-WP2). <c>POST /auth/tuvima/start</c> asks the Engine to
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
            var begin = new BeginTuvimaIdSignInRequest
            {
                CallbackOrigin = $"{context.Request.Scheme}://{context.Request.Host}",
                ReturnPath = DashboardAuthenticationEndpoints.SafeReturnUrl(form["returnUrl"].ToString()),
                EmailCheck = form["email"].ToString(),
            };
            var purpose = form["purpose"].ToString();
            var begun = purpose == ExternalIdentityTransactionPurposes.Link
                ? await identity.BeginTuvimaIdLinkAsync(begin, context.RequestAborted).ConfigureAwait(false)
                : purpose == ExternalIdentityTransactionPurposes.Invitation
                    ? await identity.BeginTuvimaIdInvitationAsync(new BeginTuvimaIdInvitationRequest
                    {
                        Code = form["code"].ToString(),
                        CallbackOrigin = begin.CallbackOrigin,
                        ReturnPath = begin.ReturnPath,
                    }, context.RequestAborted).ConfigureAwait(false)
                    : await identity.BeginTuvimaIdSignInAsync(begin, context.RequestAborted).ConfigureAwait(false);

            if (begun is not { Outcome: TuvimaIdSignInBeginOutcomes.Started, AuthorizationUrl: { } url, BrowserBinding: { } binding })
            {
                if (begun?.RetryAfterSeconds is { } wait)
                {
                    context.Response.Headers.RetryAfter = wait.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                return Failure(TuvimaIdMessages.ForBegin(begun), begun?.Outcome == TuvimaIdSignInBeginOutcomes.Unreachable || begun is null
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

        // The consent page for linking from a profile (spec ID-WP6). Only for someone who is signed in (the default rule for every page without AllowAnonymous).
        app.MapGet("/auth/tuvima/link", (HttpContext context, IAntiforgery antiforgery, string? returnUrl) =>
            Results.Content(
                DashboardAuthenticationEndpoints.TuvimaIdLinkPage(
                    antiforgery.GetAndStoreTokens(context).RequestToken ?? string.Empty,
                    DashboardAuthenticationEndpoints.SafeReturnUrl(returnUrl)),
                "text/html",
                Encoding.UTF8));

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
                    TuvimaIdMessages.ForComplete(completed),
                    completed.Outcome == TuvimaIdSignInCompleteOutcomes.Unreachable ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status400BadRequest);
            }

            var returnUrl = DashboardAuthenticationEndpoints.SafeReturnUrl(completed.ReturnPath);
            if (completed.Purpose == ExternalIdentityTransactionPurposes.Link)
            {
                var linkAttempt = await identity.LinkTuvimaIdAsync(new LinkAccountExternalLoginRequest { TransactionTicket = ticket }, context.RequestAborted).ConfigureAwait(false);
                return linkAttempt.Linked
                    ? Results.Redirect(returnUrl)
                    : Failure(linkAttempt.RefusalMessage ?? "Tuvima ID could not be linked to this profile. Nothing was changed.", StatusCodes.Status400BadRequest);
            }

            if (completed.Purpose == ExternalIdentityTransactionPurposes.Invitation)
            {
                // The Engine already checked that Tuvima ID confirmed the invited profile's own email; it uses the invitation up and links here.
                var invited = await identity.AcceptTuvimaIdInvitationAsync(new ExternalSessionRequest
                {
                    TransactionTicket = ticket,
                    DeviceId = DashboardAuthenticationEndpoints.EnsureDeviceCookie(context),
                    DeviceName = DashboardAuthenticationEndpoints.SanitizeDeviceName(context.Request.Headers.UserAgent.ToString()),
                    Client = "Library Dashboard Tuvima ID",
                    OriginalClientIngress = context.ClientIngress(),
                    OriginalClientIsHttps = context.Request.IsHttps,
                }, context.RequestAborted).ConfigureAwait(false);
                return invited.Session is not { } accepted
                    ? Failure(invited.RefusalMessage ?? "That invitation could not be used with Tuvima ID. Use the invitation with a password instead.", StatusCodes.Status403Forbidden)
                    : await DashboardAuthenticationEndpoints.FinishSignInAsync(context, accepted, returnUrl).ConfigureAwait(false);
            }

            if (completed.Person != TuvimaIdPersonStates.Known)
            {
                // First sign-in with a private id Library has not seen, and no email Tuvima ID confirmed for a profile: nothing is created
                // (contract 4.5). Invitations link from the invitation; otherwise one local sign-in with a password links from the profile.
                return Failure(
                    "Tuvima ID couldn't confirm which profile on this server is yours. Sign in with your Library password, then link Tuvima ID from your profile. If you were invited, open your invitation link instead.",
                    StatusCodes.Status403Forbidden);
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
