using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Security;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Identity.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Signing in with Tuvima ID (spec tuvima-id-sign-in, ID-WP2). Two thin actions for the Dashboard, which serves the browser's callback address:
/// begin (the Engine pushes the signed request and returns where to send the browser) and complete (the Engine checks everything Tuvima ID
/// sent back). The Engine is the only holder of the server's key, so the Engine does all the checking; a person it vouches for is handed to the
/// existing external sign-in pipeline as a one-time ticket, consumed by <c>/auth/external-session</c> or <c>/auth/external-link</c> exactly like
/// any other provider's. Same rate limit and Dashboard-service-only access as the other sign-in actions. Nothing here creates an account.
/// </summary>
internal static class TuvimaIdSignInEndpoints
{
    internal static IEndpointRouteBuilder MapTuvimaIdSignInEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/auth/tuvima").WithTags("Authentication");

        // Sign-in only. Nothing in the request chooses the purpose or the account: this action can never produce a link transaction.
        group.MapPost("/begin", async (
                BeginTuvimaIdSignInRequest request,
                [FromServices] ITuvimaIdSignInService signIn,
                CancellationToken ct) =>
                Results.Ok(await signIn.BeginAsync(
                    new TuvimaIdSignInStart(
                        ExternalIdentityTransactionPurposes.SignIn, request.CallbackOrigin, request.ReturnPath, request.EmailCheck, request.ProfileName, null, null),
                    ct).ConfigureAwait(false)))
            .WithName("BeginTuvimaIdSignIn")
            .WithSummary("Starts a Tuvima ID sign-in: pushes the signed request and returns the address to send the browser to.")
            .Produces<BeginTuvimaIdSignInResponse>()
            .RequireRateLimiting("authentication")
            .RequireAuthorization(AuthPolicies.DashboardService);

        // Link only. The authority is always resolved and the recent sign-in always checked, before anything else, whatever the request holds.
        group.MapPost("/link/begin", async (
                BeginTuvimaIdSignInRequest request,
                HttpContext http,
                IRequestAuthorityResolver authorities,
                [FromServices] RecentSignInGuard recentSignIn,
                [FromServices] ITuvimaIdSignInService signIn,
                CancellationToken ct) =>
            {
                // Linking is a sensitive change: it needs a live account session and a recent sign-in, as every other external link does.
                var authority = await authorities.ResolveAsync(http, ct).ConfigureAwait(false);
                if (!authority.HasHumanContext)
                {
                    return Results.Unauthorized();
                }

                if (await recentSignIn.RefuseIfStaleAsync(http.User, ct).ConfigureAwait(false) is { } stale)
                {
                    return stale;
                }

                return Results.Ok(await signIn.BeginAsync(
                    new TuvimaIdSignInStart(
                        ExternalIdentityTransactionPurposes.Link, request.CallbackOrigin, request.ReturnPath, request.EmailCheck, request.ProfileName,
                        authority.AccountId, authority.SessionId),
                    ct).ConfigureAwait(false));
            })
            .WithName("BeginTuvimaIdLink")
            .WithSummary("Starts linking Tuvima ID to the signed-in profile: needs a live account session and a recent sign-in.")
            .Produces<BeginTuvimaIdSignInResponse>()
            .RequireRateLimiting("authentication")
            .RequireAuthorization(AuthPolicies.DashboardService);

        group.MapPost("/complete", async (
                CompleteTuvimaIdSignInRequest request,
                [FromServices] ITuvimaIdSignInService signIn,
                [FromServices] IAccountExternalLoginService externalLogins,
                [FromServices] ExternalIdentityTransactionService transactions,
                ILogger<TuvimaIdSignInService> logger,
                CancellationToken ct) =>
            {
                var completion = await signIn.CompleteAsync(request.State, request.Code, request.Error, request.BrowserBinding, ct).ConfigureAwait(false);
                if (completion.Verified is not { } verified)
                {
                    return Results.Ok(new CompleteTuvimaIdSignInResponse { Outcome = completion.Outcome, Message = completion.Message });
                }

                try
                {
                    var person = await externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, verified.Issuer, verified.Subject, ct).ConfigureAwait(false) is null
                        ? TuvimaIdPersonStates.Unknown
                        : TuvimaIdPersonStates.Known;
                    var ticket = transactions.BeginVerified(
                        verified.Purpose, TuvimaIdSignInRoutes.Provider, verified.Issuer, verified.Subject, verified.DisplayName,
                        verified.EmailMatch, verified.Mfa, verified.AccountId, verified.SessionId);
                    return Results.Ok(new CompleteTuvimaIdSignInResponse
                    {
                        Outcome = TuvimaIdSignInCompleteOutcomes.Verified,
                        TransactionTicket = ticket.Ticket,
                        ExpiresAt = ticket.ExpiresAt,
                        Purpose = verified.Purpose,
                        Person = person,
                        EmailMatch = verified.EmailMatch switch
                        {
                            true => TuvimaIdEmailMatches.Match,
                            false => TuvimaIdEmailMatches.NoMatch,
                            _ => TuvimaIdEmailMatches.Unknown,
                        },
                        Mfa = verified.Mfa,
                        ReturnPath = verified.ReturnPath,
                    });
                }
                catch (ArgumentException)
                {
                    // The existing sign-in pipeline records only https issuers; one that is not (Tuvima ID run on this computer over http) cannot
                    // be used, and the person is told so in a typed answer rather than an error page. Logged without the person's id or email.
                    logger.LogWarning("A verified Tuvima ID sign-in could not be recorded: the pipeline refused the identity's shape (for example an issuer that is not https).");
                    return Results.Ok(new CompleteTuvimaIdSignInResponse
                    {
                        Outcome = TuvimaIdSignInCompleteOutcomes.InvalidToken,
                        Message = "Tuvima ID's answer could not be used, so nobody was signed in.",
                    });
                }
                catch (UnauthorizedAccessException)
                {
                    // A link that no longer has its signed-in session. A typed answer (not a bare 401) so the Dashboard says what happened
                    // instead of "could not reach its Engine".
                    logger.LogWarning("A Tuvima ID link sign-in came back without the live account session that started it.");
                    return Results.Ok(new CompleteTuvimaIdSignInResponse
                    {
                        Outcome = TuvimaIdSignInCompleteOutcomes.StateInvalid,
                        Message = "Your sign-in expired. Start again.",
                    });
                }
            })
            .WithName("CompleteTuvimaIdSignIn")
            .WithSummary("Finishes a Tuvima ID sign-in: checks state, the code exchange and the ID token, then hands the person to the external sign-in pipeline as a one-time ticket.")
            .Produces<CompleteTuvimaIdSignInResponse>()
            .RequireRateLimiting("authentication")
            .RequireAuthorization(AuthPolicies.DashboardService);

        return routes;
    }
}
