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
/// sees a token, a key or the person's private Tuvima id. No email is ever offered to Tuvima ID: one Tuvima ID covers a household and is linked by a
/// local sign-in (spec sign-in-without-email D3).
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
                ProfileName = form["profileName"].ToString(),
            };
            var purpose = form["purpose"].ToString();
            var begun = purpose == ExternalIdentityTransactionPurposes.Link
                ? await identity.BeginTuvimaIdLinkAsync(begin, context.RequestAborted).ConfigureAwait(false)
                : purpose == ExternalIdentityTransactionPurposes.Invitation
                    // From an invitation: the code names the profile, and the Engine looks that profile up itself. The emailed invitation's reference, when
                    // there is one, is only passed on; Tuvima ID and the Engine are what check it.
                    ? await identity.BeginTuvimaIdInvitationAsync(new BeginTuvimaIdInvitationRequest
                    {
                        Code = form["code"].ToString(),
                        CallbackOrigin = begin.CallbackOrigin,
                        ReturnPath = begin.ReturnPath,
                        InviteRef = string.IsNullOrWhiteSpace(form["inviteRef"].ToString()) ? null : form["inviteRef"].ToString().Trim(),
                        OriginalClientIngress = context.ClientIngress(),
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

            AppendBindingCookie(context, binding);
            return Results.Redirect(url);
        }).AllowAnonymous();

        app.MapDashboardChatPassEndpoints();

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

            if (completed is { Outcome: TuvimaIdSignInCompleteOutcomes.RetryWithoutChat, AuthorizationUrl: { } retryUrl, BrowserBinding: { } retryBinding })
            {
                // Tuvima ID would not take the chat request, so the Engine began the same sign-in again without it (once): on to that one, with its own binding.
                AppendBindingCookie(context, retryBinding);
                return Results.Redirect(retryUrl);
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
                return await identity.LinkExternalLoginAsync(new LinkAccountExternalLoginRequest { TransactionTicket = ticket }, context.RequestAborted).ConfigureAwait(false) is null
                    ? Failure("Tuvima ID could not be linked to this household. Nothing was changed.", StatusCodes.Status400BadRequest)
                    : Results.Redirect(returnUrl);
            }

            if (completed.Purpose == ExternalIdentityTransactionPurposes.Invitation)
            {
                // The Engine links this Tuvima ID to the invited profile's household first, uses the invitation up second, and opens the session.
                var invited = await identity.AcceptTuvimaIdInvitationAsync(new ExternalSessionRequest
                {
                    TransactionTicket = ticket,
                    DeviceId = DashboardAuthenticationEndpoints.EnsureDeviceCookie(context),
                    DeviceName = DashboardAuthenticationEndpoints.SanitizeDeviceName(context.Request.Headers.UserAgent.ToString()),
                    Client = "Library Dashboard Tuvima ID",
                    OriginalClientIngress = context.ClientIngress(),
                    OriginalClientIsHttps = context.Request.IsHttps,
                }, context.RequestAborted).ConfigureAwait(false);
                if (invited.Session is not { } accepted)
                {
                    return Failure(invited.RefusalMessage ?? "That invitation could not be used with Tuvima ID. Use the invitation with a password instead.", StatusCodes.Status403Forbidden);
                }

                KeepChatPass(context, completed, accepted.SessionId);
                return await DashboardAuthenticationEndpoints.FinishSignInAsync(context, accepted, returnUrl).ConfigureAwait(false);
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
            if (attempt.Session is not { } issued)
            {
                return Failure(attempt.RefusalMessage ?? "Tuvima ID could not sign you in here. Use your Library sign-in.", StatusCodes.Status403Forbidden);
            }

            KeepChatPass(context, completed, issued.SessionId);
            return await DashboardAuthenticationEndpoints.FinishSignInAsync(context, issued, returnUrl).ConfigureAwait(false);
        }).AllowAnonymous();

        return app;
    }

    private static void AppendBindingCookie(HttpContext context, string binding) =>
        context.Response.Cookies.Append(BindingCookie, binding, new CookieOptions
        {
            HttpOnly = true,
            IsEssential = true,
            SameSite = SameSiteMode.Lax,
            Secure = context.Request.IsHttps,
            Path = "/auth/tuvima",
            MaxAge = TimeSpan.FromMinutes(10),
        });

    /// <summary>
    /// Keeps the chat pass this sign-in brought (spec watch-together-v4 D28) in memory for the session that was just opened, and nowhere else. It is only
    /// read back by <c>GET /api/chat/pass</c> for that session, and forgotten at sign-out or when it ends. It is never logged and never put in an address.
    /// </summary>
    private static void KeepChatPass(HttpContext context, CompleteTuvimaIdSignInResponse completed, Guid sessionId)
    {
        if (!string.IsNullOrWhiteSpace(completed.ChatPass) && completed.ChatPassExpiresAt is { } expiresAt)
        {
            context.RequestServices.GetRequiredService<DashboardChatPassStore>().Put(sessionId, completed.ChatPass, expiresAt);
        }
    }

    private static IResult Failure(string message, int status) =>
        Results.Content(DashboardAuthenticationEndpoints.LoginFailurePage(message), "text/html", Encoding.UTF8, status);
}
