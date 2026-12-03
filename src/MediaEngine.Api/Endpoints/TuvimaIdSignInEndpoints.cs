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
/// ID-WP4 adds the three ways a person's Tuvima ID gets linked to a profile (contract 4.3): from the profile (the Engine sends the email it holds for
/// the signed-in profile), from an invitation (the email the administrator gave for the invited profile), and from the sign-in page (the email the
/// person typed). In every case only Tuvima ID's "match" answer links, never an email the Engine merely holds, and a missing answer means "ask locally".
/// </summary>
internal static class TuvimaIdSignInEndpoints
{
    internal static IEndpointRouteBuilder MapTuvimaIdSignInEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/auth/tuvima").WithTags("Authentication");

        // Sign-in only. Nothing in the request chooses the purpose or the account: this action can never produce a link transaction.
        // The email a person typed names the profile (if any) the answer may link to; the browser's own profile name is never used.
        group.MapPost("/begin", async (
                BeginTuvimaIdSignInRequest request,
                [FromServices] ITuvimaIdSignInService signIn,
                [FromServices] TuvimaIdProfileHints hints,
                CancellationToken ct) =>
            {
                // Only one plain address is used, for the match here and for what Tuvima ID is asked: something like "x <a@b.c>" is not sent at all.
                var email = TuvimaIdProfileHints.PlainAddress(request.EmailCheck);
                var named = email is null ? null : await hints.ForEmailAsync(email, ct).ConfigureAwait(false);
                // The profile name is not sent here: Tuvima ID would show it to whoever typed an email, before anything was confirmed.
                // It is sent with the next name update, once the person has been linked or signed in (see TuvimaIdNameSync).
                return Results.Ok(await signIn.BeginAsync(
                    new TuvimaIdSignInStart(
                        ExternalIdentityTransactionPurposes.SignIn, request.CallbackOrigin, request.ReturnPath, email, null, null, null, named?.AccountId),
                    ct).ConfigureAwait(false));
            })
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
                [FromServices] TuvimaIdProfileHints hints,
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

                // The email and the name come from what Library holds for the signed-in profile, whatever the request says (contract 4.3, A3).
                var own = authority.AccountId is { } accountId ? await hints.ForAccountAsync(accountId, ct).ConfigureAwait(false) : null;
                return Results.Ok(await signIn.BeginAsync(
                    new TuvimaIdSignInStart(
                        ExternalIdentityTransactionPurposes.Link, request.CallbackOrigin, request.ReturnPath, own?.Email, own?.ProfileName,
                        authority.AccountId, authority.SessionId),
                    ct).ConfigureAwait(false));
            })
            .WithName("BeginTuvimaIdLink")
            .WithSummary("Starts linking Tuvima ID to the signed-in profile: needs a live account session and a recent sign-in.")
            .Produces<BeginTuvimaIdSignInResponse>()
            .RequireRateLimiting("authentication")
            .RequireAuthorization(AuthPolicies.DashboardService);

        // From an invitation: the Engine sends the email the administrator gave for the invited profile, and nothing is used up here.
        group.MapPost("/invitation/begin", async (
                BeginTuvimaIdInvitationRequest request,
                [FromServices] IExternalInvitationAcceptance invitations,
                [FromServices] TuvimaIdProfileHints hints,
                [FromServices] ITuvimaIdSignInService signIn,
                CancellationToken ct) =>
            {
                if (await invitations.FindInvitationAsync(request.Code, ct).ConfigureAwait(false) is not { } target)
                {
                    return Results.Ok(new BeginTuvimaIdSignInResponse
                    {
                        Outcome = TuvimaIdSignInBeginOutcomes.InvitationInvalid,
                        Message = "That invitation code is not valid, has expired, or was already used.",
                    });
                }

                var invited = await hints.ForAccountAsync(target.AccountId, ct).ConfigureAwait(false);
                return Results.Ok(await signIn.BeginAsync(
                    new TuvimaIdSignInStart(
                        ExternalIdentityTransactionPurposes.Invitation, request.CallbackOrigin, request.ReturnPath, target.Email, invited?.ProfileName,
                        null, null, target.AccountId, request.Code.Trim()),
                    ct).ConfigureAwait(false));
            })
            .WithName("BeginTuvimaIdInvitation")
            .WithSummary("Starts a Tuvima ID sign-in from an invitation: sends the invited profile's email, uses nothing up.")
            .Produces<BeginTuvimaIdSignInResponse>()
            .RequireRateLimiting("authentication")
            .RequireAuthorization(AuthPolicies.DashboardService);

        group.MapPost("/complete", async (
                CompleteTuvimaIdSignInRequest request,
                [FromServices] ITuvimaIdSignInService signIn,
                [FromServices] IAccountExternalLoginService externalLogins,
                [FromServices] ExternalIdentityTransactionService transactions,
                [FromServices] IAccountRepository accounts,
                [FromServices] ITuvimaIdPeopleRepository people,
                [FromServices] ITuvimaIdNameSync? names,
                [FromServices] ITuvimaIdSync? sync,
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
                    var held = await externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, verified.Issuer, verified.Subject, ct).ConfigureAwait(false);
                    var linkedNow = false;
                    if (verified.Purpose == ExternalIdentityTransactionPurposes.SignIn)
                    {
                        if (held is not null)
                        {
                            // Tuvima ID said this person's verified email changed (email_match_changed): they are trusted again only after a fresh
                            // match on the email of their own profile (contract 5). A local confirmation is the other way, from their profile.
                            var flagged = (await people.GetForAccountAsync(held.AccountId, ct).ConfigureAwait(false))
                                .Any(person => person.ExternalLoginId == held.Id && person.EmailCheckNeededAt is not null);
                            if (flagged)
                            {
                                if (verified.EmailMatch != true || verified.EmailAccountId != held.AccountId)
                                {
                                    return Results.Ok(new CompleteTuvimaIdSignInResponse
                                    {
                                        Outcome = TuvimaIdSignInCompleteOutcomes.EmailCheckNeeded,
                                        Message = "Tuvima ID needs to check your email again. Enter your email on this server, or sign in with your Library password and link Tuvima ID again from your profile.",
                                    });
                                }

                                await people.ClearEmailCheckNeededAsync(held.Id, ct).ConfigureAwait(false);
                            }
                        }
                        else if (verified.EmailMatch == true && verified.EmailAccountId is { } target
                            && await accounts.IsUserSecuredAsync(target, ct).ConfigureAwait(false))
                        {
                            // Only a profile that already has a password or passkey can be linked this way. A profile still waiting on an invitation
                            // is linked from its invitation (which uses the code up), never from the sign-in page: the person is told to use the invitation.
                            // The person typed the email of a profile and Tuvima ID says it is their own verified email: that, and only that, links
                            // them (contract 4.5 rule 2). Nothing is created, and an administrator's profile needs two-step first (A2).
                            if (!verified.Mfa && await TuvimaIdAdministratorGate.CanActAsAdministratorAsync(accounts, target, ct).ConfigureAwait(false))
                            {
                                return Results.Ok(new CompleteTuvimaIdSignInResponse
                                {
                                    Outcome = TuvimaIdSignInCompleteOutcomes.AdministratorNeedsTwoStep,
                                    Message = TuvimaIdAdministratorGate.Message,
                                });
                            }

                            held = await externalLogins.LinkAsync(
                                target, TuvimaIdSignInRoutes.Provider, verified.Issuer, verified.Subject, null, verified.DisplayName, ct).ConfigureAwait(false);
                            linkedNow = true;
                        }
                    }
                    else if (verified.Purpose == ExternalIdentityTransactionPurposes.Invitation
                        && (verified.EmailMatch != true || verified.EmailAccountId is null || string.IsNullOrWhiteSpace(verified.InvitationCode)))
                    {
                        // The invitation was made for one email; without Tuvima ID's "match" for it nothing is linked and the invitation is not used up.
                        return Results.Ok(new CompleteTuvimaIdSignInResponse
                        {
                            Outcome = TuvimaIdSignInCompleteOutcomes.EmailNotConfirmed,
                            Message = "Tuvima ID could not confirm that this is the email address the invitation was made for. Use the invitation with a password instead, then link Tuvima ID from your profile.",
                        });
                    }

                    if (held is not null && names is not null)
                    {
                        await names.SyncIfDifferentAsync(held.AccountId, verified.Issuer, verified.Subject, verified.DisplayName, ct).ConfigureAwait(false);
                    }

                    // A look at the changes feed after every Tuvima ID sign-in (amendment A9); it happens later, in the background loop.
                    sync?.RequestChangesCheck();

                    var ticket = transactions.BeginVerified(
                        verified.Purpose, TuvimaIdSignInRoutes.Provider, verified.Issuer, verified.Subject, verified.DisplayName,
                        verified.EmailMatch, verified.Mfa, verified.AccountId, verified.SessionId, verified.InvitationCode);
                    return Results.Ok(new CompleteTuvimaIdSignInResponse
                    {
                        Outcome = TuvimaIdSignInCompleteOutcomes.Verified,
                        TransactionTicket = ticket.Ticket,
                        ExpiresAt = ticket.ExpiresAt,
                        Purpose = verified.Purpose,
                        Person = held is null ? TuvimaIdPersonStates.Unknown : TuvimaIdPersonStates.Known,
                        Linked = linkedNow,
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
                catch (InvalidOperationException)
                {
                    // The profile could not take the link (for example it was linked to this Tuvima ID by another sign-in a moment ago).
                    logger.LogWarning("A Tuvima ID sign-in could not be linked to the profile the email named.");
                    return Results.Ok(new CompleteTuvimaIdSignInResponse
                    {
                        Outcome = TuvimaIdSignInCompleteOutcomes.StateInvalid,
                        Message = "That sign-in could not be linked. Start again.",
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
            .WithSummary("Finishes a Tuvima ID sign-in: checks state, the code exchange and the ID token, links a person whose typed email Tuvima ID confirmed, then hands the person to the external sign-in pipeline as a one-time ticket.")
            .Produces<CompleteTuvimaIdSignInResponse>()
            .RequireRateLimiting("authentication")
            .RequireAuthorization(AuthPolicies.DashboardService);

        // From an invitation, second half: the ticket of an invitation sign-in whose email Tuvima ID confirmed. Uses the invitation up, links the
        // person to the invited profile and opens their session. It never creates an account (the administrator made it) and never an administrator.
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
                CancellationToken ct) =>
            {
                if (!AuthenticationEndpoints.AllowsInvitationFrom(configuration.LoadNetwork(), request.OriginalClientIngress))
                {
                    return Results.Unauthorized();
                }

                var verified = transactions.Consume(request.TransactionTicket, ExternalIdentityTransactionPurposes.Invitation);
                if (verified is null
                    || verified.Provider != TuvimaIdSignInRoutes.Provider
                    || verified.TuvimaEmailMatch != true
                    || string.IsNullOrWhiteSpace(verified.InvitationCode)
                    || !await signIn.AcceptsIdentityAsync(verified.Provider, verified.Issuer, verified.EngineVerified, ct).ConfigureAwait(false))
                {
                    return Results.Unauthorized();
                }

                if (await externalLogins.ResolveAsync(verified.Provider, verified.Issuer, verified.Subject, ct).ConfigureAwait(false) is not null)
                {
                    // This Tuvima ID already belongs to a profile here, and an invitation never moves it.
                    return ApiErrors.Conflict("This Tuvima ID is already linked to a profile on this server. Sign in with it instead.");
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
                        async (accountId, token) => (await externalLogins.LinkAsync(
                            accountId, verified.Provider, verified.Issuer, verified.Subject, null, verified.DisplayName, token).ConfigureAwait(false)).Id,
                        async (loginId, token) => await externalLogins.UnlinkAsync(loginId, token).ConfigureAwait(false),
                        request.DeviceId,
                        request.DeviceName,
                        request.Client,
                        ct,
                        ClientIngress.ParseCurrentKeepingEvidence(request.OriginalClientIngress)).ConfigureAwait(false);
                    if (names is not null)
                    {
                        await names.SyncIfDifferentAsync(issued.Account.Id, verified.Issuer, verified.Subject, verified.DisplayName, ct).ConfigureAwait(false);
                    }

                    return Results.Ok(await AuthenticationEndpoints.ToResponseAsync(issued, projector, ct).ConfigureAwait(false));
                }
                catch (OutsideSignInRefusedException refused) { return ApiErrors.Forbidden(refused.ReasonCode, refused.Message); }
                catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
                catch (ArgumentException ex) { return ApiErrors.BadRequest(ex.Message); }
                catch (InvalidOperationException ex) { return ApiErrors.Conflict(ex.Message); }
            })
            .WithName("AcceptTuvimaIdInvitation")
            .WithSummary("Uses an invitation up from a Tuvima ID sign-in whose email Tuvima ID confirmed: links the person to the invited profile and opens their session.")
            .Produces<AuthSessionResponse>()
            .RequireRateLimiting("authentication")
            .RequireAuthorization(AuthPolicies.DashboardService);

        return routes;
    }
}
