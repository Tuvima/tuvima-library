using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Security;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Identity;
using MediaEngine.Identity.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Signing in with Tuvima ID (spec tuvima-id-sign-in, ID-WP2). Two thin actions for the Dashboard, which serves the browser's callback address:
/// begin (the Engine pushes the signed request and returns where to send the browser) and complete (the Engine checks everything Tuvima ID
/// sent back). The Engine is the only holder of the server's key, so the Engine does all the checking; a person it vouches for is handed to the
/// existing external sign-in pipeline as a one-time ticket, consumed by <c>/auth/external-session</c> or <c>/auth/external-link</c> exactly like
/// any other provider's. Same rate limit and Dashboard-service-only access as the other sign-in actions. Nothing here creates an account.
/// ID-WP4 adds the invitation route (contract 4.3, route 1): the invited profile's invitation code is Library's own proof, the person signs in to Tuvima ID,
/// and the Engine then links that Tuvima ID to the invited profile's household and uses the code up, in that order. No email is sent anywhere
/// (spec sign-in-without-email D3).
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
                [FromServices] ITuvimaIdPlan plan,
                CancellationToken ct) =>
                Results.Ok(await signIn.BeginAsync(
                    new TuvimaIdSignInStart(
                        ExternalIdentityTransactionPurposes.SignIn, request.CallbackOrigin, request.ReturnPath, request.ProfileName, null, null,
                        RequestChatPass: await ChatPassAllowedAsync(plan, ct).ConfigureAwait(false)),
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
                        ExternalIdentityTransactionPurposes.Link, request.CallbackOrigin, request.ReturnPath, request.ProfileName,
                        authority.AccountId, authority.SessionId),
                    ct).ConfigureAwait(false));
            })
            .WithName("BeginTuvimaIdLink")
            .WithSummary("Starts linking Tuvima ID to the signed-in person's household: needs a live account session and a recent sign-in.")
            .Produces<BeginTuvimaIdSignInResponse>()
            .RequireRateLimiting("authentication")
            .RequireAuthorization(AuthPolicies.DashboardService);

        // From an invitation: the code names the profile (nothing is looked up about the person) and nothing is used up here.
        group.MapPost("/invitation/begin", async (
                BeginTuvimaIdInvitationRequest request,
                [FromServices] IExternalInvitationAcceptance invitations,
                [FromServices] TuvimaIdProfileHints hints,
                [FromServices] ITuvimaIdSignInService signIn,
                [FromServices] ITuvimaIdPlan plan,
                [FromServices] IConfigurationLoader configuration,
                CancellationToken ct) =>
            {
                // Away from home with away-from-home access off, an invitation is turned away at the start, as the preview and the accept step do.
                if (!AuthenticationEndpoints.AllowsInvitationFrom(configuration.LoadNetwork(), request.OriginalClientIngress))
                {
                    return Results.Unauthorized();
                }

                if (await invitations.FindInvitationAsync(request.Code, ct).ConfigureAwait(false) is not { } target
                    || InvitationCode.Normalize(request.Code) is not { } code)
                {
                    return Results.Ok(new BeginTuvimaIdSignInResponse
                    {
                        Outcome = TuvimaIdSignInBeginOutcomes.InvitationInvalid,
                        Message = "That invitation code is not valid, has expired, or was already used.",
                    });
                }

                // The profile name is the invited profile's own, looked up here: nothing the browser sends can change what Tuvima ID shows.
                var name = await hints.NameForAccountAsync(target.AccountId, ct).ConfigureAwait(false);
                return Results.Ok(await signIn.BeginAsync(
                    new TuvimaIdSignInStart(
                        ExternalIdentityTransactionPurposes.Invitation, request.CallbackOrigin, request.ReturnPath, name, null, null, code, request.InviteRef,
                        RequestChatPass: await ChatPassAllowedAsync(plan, ct).ConfigureAwait(false)),
                    ct).ConfigureAwait(false));
            })
            .WithName("BeginTuvimaIdInvitation")
            .WithSummary("Starts a Tuvima ID sign-in from an invitation: the invitation names the profile, and nothing is used up.")
            .Produces<BeginTuvimaIdSignInResponse>()
            .RequireRateLimiting("authentication")
            .RequireAuthorization(AuthPolicies.DashboardService);

        group.MapPost("/complete", async (
                CompleteTuvimaIdSignInRequest request,
                [FromServices] ITuvimaIdSignInService signIn,
                [FromServices] IAccountExternalLoginService externalLogins,
                [FromServices] ExternalIdentityTransactionService transactions,
                [FromServices] ITuvimaIdNameSync? names,
                [FromServices] ITuvimaIdSync? sync,
                ILogger<TuvimaIdSignInService> logger,
                CancellationToken ct) =>
            {
                var completion = await signIn.CompleteAsync(request.State, request.Code, request.Error, request.BrowserBinding, ct).ConfigureAwait(false);
                if (completion is { Outcome: TuvimaIdSignInCompleteOutcomes.RetryWithoutChat, Retry: { } retry })
                {
                    // Tuvima ID would not take `rooms`: the same sign-in was begun again without it, so the browser is sent on to that one.
                    return Results.Ok(new CompleteTuvimaIdSignInResponse
                    {
                        Outcome = TuvimaIdSignInCompleteOutcomes.RetryWithoutChat,
                        AuthorizationUrl = retry.AuthorizationUrl,
                        BrowserBinding = retry.BrowserBinding,
                        ExpiresAt = retry.ExpiresAt,
                    });
                }

                if (completion.Verified is not { } verified)
                {
                    return Results.Ok(new CompleteTuvimaIdSignInResponse { Outcome = completion.Outcome, Message = completion.Message });
                }

                try
                {
                    var held = await externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, verified.Issuer, verified.Subject, ct).ConfigureAwait(false);
                    var person = held is null ? TuvimaIdPersonStates.Unknown : TuvimaIdPersonStates.Known;
                    if (held is not null && verified.Purpose == ExternalIdentityTransactionPurposes.SignIn && names is not null)
                    {
                        // Heals a rename made while Tuvima ID could not be reached: when Tuvima ID's name for the linked profile differs from the
                        // profile's name now, the current one is sent. A failure never stops the sign-in; the next one tries again.
                        try
                        {
                            await names.SyncIfDifferentAsync(held.AccountId, verified.Issuer, verified.Subject, verified.DisplayName, ct).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            logger.LogWarning(ex, "Telling Tuvima ID a profile's current name failed during a sign-in; the next sign-in will try again.");
                        }
                    }

                    // A look at the changes feed after every Tuvima ID sign-in (amendment A9); it happens later, in the background loop.
                    sync?.RequestChangesCheck();

                    var ticket = transactions.BeginVerified(
                        verified.Purpose, TuvimaIdSignInRoutes.Provider, verified.Issuer, verified.Subject, verified.DisplayName,
                        verified.Mfa, verified.AccountId, verified.SessionId, verified.InvitationCode);
                    return Results.Ok(new CompleteTuvimaIdSignInResponse
                    {
                        Outcome = TuvimaIdSignInCompleteOutcomes.Verified,
                        TransactionTicket = ticket.Ticket,
                        ExpiresAt = ticket.ExpiresAt,
                        Purpose = verified.Purpose,
                        Person = person,
                        Mfa = verified.Mfa,
                        ReturnPath = verified.ReturnPath,
                        // The chat pass goes to the Dashboard in this one answer and nowhere else: it is not stored here and never logged.
                        ChatPass = completion.ChatPass?.Pass,
                        ChatPassExpiresAt = completion.ChatPass?.ExpiresAt,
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

        // From an invitation, second half: the ticket of an invitation sign-in. Links the person's Tuvima ID to the invited profile's household first, uses the
        // invitation up second, and opens their session. Everything that could refuse is checked before anything changes. It never creates an account
        // (the administrator made it) and never an administrator.
        group.MapPost("/invitation/accept", async (
                ExternalSessionRequest request,
                [FromServices] ITuvimaIdSignInService signIn,
                [FromServices] IExternalInvitationAcceptance invitations,
                [FromServices] IAccountExternalLoginService externalLogins,
                [FromServices] ExternalIdentityTransactionService transactions,
                [FromServices] IAccountRepository accounts,
                [FromServices] IConfigurationLoader configuration,
                [FromServices] ITuvimaIdNameSync? names,
                [FromServices] DashboardAuthorityProjector projector,
                ILogger<TuvimaIdSignInService> logger,
                CancellationToken ct) =>
            {
                if (!AuthenticationEndpoints.AllowsInvitationFrom(configuration.LoadNetwork(), request.OriginalClientIngress))
                {
                    return Results.Unauthorized();
                }

                var verified = transactions.Consume(request.TransactionTicket, ExternalIdentityTransactionPurposes.Invitation);
                if (verified is null
                    || verified.Provider != TuvimaIdSignInRoutes.Provider
                    || string.IsNullOrWhiteSpace(verified.InvitationCode)
                    || !await signIn.AcceptsIdentityAsync(verified.Provider, verified.Issuer, verified.EngineVerified, ct).ConfigureAwait(false))
                {
                    return Results.Unauthorized();
                }

                if (await externalLogins.ResolveAsync(verified.Provider, verified.Issuer, verified.Subject, ct).ConfigureAwait(false) is not null)
                {
                    // This Tuvima ID already belongs to a household here, and an invitation never moves it.
                    return ApiErrors.Conflict("This Tuvima ID is already linked on this server. Sign in with it instead.");
                }

                if (await invitations.FindInvitationAsync(verified.InvitationCode, ct).ConfigureAwait(false) is not { } target)
                {
                    return Results.Unauthorized();
                }

                if (!verified.TuvimaMfa && await TuvimaIdAdministratorGate.CanActAsAdministratorAsync(accounts, target.AccountId, ct).ConfigureAwait(false))
                {
                    return ApiErrors.Forbidden(TuvimaIdAdministratorGate.Code, TuvimaIdAdministratorGate.Message);
                }

                try
                {
                    var issued = await invitations.AcceptInvitationExternallyAsync(
                        verified.InvitationCode,
                        verified.Provider,
                        // Only a link this request newly makes counts: an identity the household already holds (this account's or another's) is refused
                        // without moving it, so the undo below can only ever remove the link made here.
                        async (accountId, token) => (await externalLogins.LinkAsync(
                            accountId, verified.Provider, verified.Issuer, verified.Subject, null, verified.DisplayName, token, requireNewLink: true).ConfigureAwait(false)).Id,
                        (linkId, token) => externalLogins.UnlinkAsync(linkId, token),
                        request.DeviceId,
                        request.DeviceName,
                        request.Client,
                        ct,
                        ClientIngress.ParseCurrentKeepingEvidence(request.OriginalClientIngress)).ConfigureAwait(false);
                    if (names is not null)
                    {
                        try
                        {
                            await names.SyncIfDifferentAsync(issued.Account.Id, verified.Issuer, verified.Subject, verified.DisplayName, ct).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            logger.LogWarning(ex, "Telling Tuvima ID a profile's name failed after an invitation; the next sign-in will try again.");
                        }
                    }

                    return Results.Ok(await AuthenticationEndpoints.ToResponseAsync(issued, projector, ct).ConfigureAwait(false));
                }
                catch (OutsideSignInRefusedException refused) { return ApiErrors.Forbidden(refused.ReasonCode, refused.Message); }
                catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
                catch (KeyNotFoundException) { return ApiErrors.NotFound("That invitation can no longer be used."); }
                catch (ArgumentException ex) { return ApiErrors.BadRequest(ex.Message); }
                catch (InvalidOperationException ex) { return ApiErrors.Conflict(ex.Message); }
            })
            .WithName("AcceptTuvimaIdInvitation")
            .WithSummary("Links the person's Tuvima ID to the invited profile's household, uses the invitation up and opens their session.")
            .Produces<AuthSessionResponse>()
            .RequireRateLimiting("authentication")
            .RequireAuthorization(AuthPolicies.DashboardService);

        return routes;
    }

    /// <summary>Whether a sign-in should ask for the chat pass: the plan this server last proved names <c>watch_chat</c> (contract 14.4). Reads what the server already holds.</summary>
    private static Task<bool> ChatPassAllowedAsync(ITuvimaIdPlan plan, CancellationToken ct) =>
        plan.IsFeatureAvailableAsync(TuvimaIdPlanFeatures.WatchChat, ct);
}
