using System.Net.Mail;
using System.Security.Claims;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Security;
using MediaEngine.Application.Notifications;
using MediaEngine.Application.ReadServices;
using MediaEngine.Application.Security;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Identity;
using MediaEngine.Identity.Contracts;
using MediaEngine.Storage.Configuration;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

public static class AuthenticationEndpoints
{
    public static IEndpointRouteBuilder MapAuthenticationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/auth").WithTags("Authentication");

        group.MapGet("/bootstrap/status", async (IFirstPartyIdentityService identity, CancellationToken ct) =>
            Results.Ok(new AuthBootstrapStatusResponse(await identity.IsAdministratorConfiguredAsync(ct).ConfigureAwait(false))))
            .Produces<AuthBootstrapStatusResponse>()
            .RequireAuthorization(AuthPolicies.DashboardService);

        // One call per sign-in page load; nothing is cached. The Dashboard says where the visitor is (header) and
        // whether they came over HTTPS (query); every answer uses the same rules the sign-in actions enforce.
        group.MapGet("/sign-in-methods", async (HttpRequest request, bool? https, IConfigurationLoader configuration,
            AuthenticationProviderConfigurationService providerConfiguration, IAccountRepository accounts,
            [FromServices] ITuvimaIdAvailability? tuvimaId, CancellationToken ct) =>
            Results.Ok(WithPasswordAvailability(
                BuildSignInMethods(
                    providerConfiguration.LoadWithSecrets(),
                    configuration.LoadNetwork(),
                    request.Headers[ClientIngressValues.ValidateHeader].ToString(),
                    https == true),
                await accounts.GetAllAsync(ct).ConfigureAwait(false)) with
            {
                // The one question the sign-in page asks about Tuvima ID (spec ID-WP6): answered from what the server holds, never by calling Tuvima.
                TuvimaId = tuvimaId is null ? null : await tuvimaId.GetSignInAsync(ct).ConfigureAwait(false),
            }))
            .WithName("GetSignInMethods")
            .Produces<SignInMethodsResponse>()
            .RequireAuthorization(AuthPolicies.DashboardService);

        // Sign in again on the computer that runs Tuvima, without a password, for an account that was started with
        // just a name and email. Only a visitor on this computer (the Dashboard says so in the ingress header) is
        // ever told the account exists; everyone else gets the same plain 404 as when there is no such account.
        group.MapGet("/this-computer", async (HttpRequest request, IFirstPartyIdentityService identity, CancellationToken ct) =>
        {
            var name = ComesFromLocalNetwork(request)
                ? await identity.GetThisComputerAccountNameAsync(ct).ConfigureAwait(false)
                : null;
            return name is null
                ? ApiErrors.NotFound("Not found.")
                : Results.Ok(new ThisComputerAccountResponse(name));
        })
        .WithName("GetThisComputerAccount")
        .Produces<ThisComputerAccountResponse>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAuthorization(AuthPolicies.DashboardService);

        group.MapPost("/this-computer", async (ThisComputerSignInRequest body, HttpRequest request,
            IFirstPartyIdentityService identity, DashboardAuthorityProjector projector, CancellationToken ct) =>
        {
            // The service decides, and keeps a refused attempt from outside in the outside sign-in history; a forwarded
            // request is never local. The answer to the caller stays the same plain 404 either way.
            var issued = request.HttpContext.User.HasClaim(TuvimaClaimTypes.DashboardService, "true")
                ? await identity.SignInThisComputerAccountAsync(body.DeviceId, body.DeviceName, body.Client,
                    RequestIngress.Current(request), ct).ConfigureAwait(false)
                : null;
            return issued is null
                ? ApiErrors.NotFound("Not found.")
                : Results.Ok(await ToResponseAsync(issued, projector, ct));
        })
        .WithName("SignInThisComputer")
        .Produces<AuthSessionResponse>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireRateLimiting("authentication")
        .RequireAuthorization(AuthPolicies.DashboardService);

        group.MapPost("/login", async (LocalLoginRequest request, IFirstPartyIdentityService identity,
            DashboardAuthorityProjector projector, [FromServices] SignInWatcher? watcher, CancellationToken ct) =>
        {
            var result = await identity.AuthenticatePasswordAsync(request.Email ?? string.Empty, request.Password ?? string.Empty,
                request.DeviceId, request.DeviceName, request.Client, ct, ClientIngress.ParseCurrentKeepingEvidence(request.OriginalClientIngress)).ConfigureAwait(false);

            if (OutsideSignInRefusedException.CodeForMessage(result.Error) is { } refusalCode)
            {
                return OutsideRefusal(refusalCode, result.Error!);
            }

            // A right password for an account with two-step codes on is only the first step.
            if (result.TwoStepRequired)
            {
                return Results.Accepted(value: new TwoStepRequiredResponse(true, result.TwoStepToken!));
            }

            if (result.Succeeded && result.IssuedSession is not null)
            {
                if (watcher is not null)
                {
                    await watcher.SucceededAsync(result.IssuedSession, ct);
                }

                return Results.Ok(await ToResponseAsync(result.IssuedSession, projector, ct));
            }

            watcher?.Failed(request.Email);
            return ApiErrors.Problem(
                StatusCodes.Status401Unauthorized,
                "Authentication failed.",
                result.LockedOut ? "The credential is temporarily locked." : result.Error ?? "Invalid credentials.");
        })
        .Produces<AuthSessionResponse>()
        .Produces<TwoStepRequiredResponse>(StatusCodes.Status202Accepted)
        .AdmitClient<LocalLoginRequest>(
            (services, request) => IsLoginPermittedFor(services.GetRequiredService<IConfigurationLoader>(), request),
            () => ApiErrors.Problem(StatusCodes.Status401Unauthorized,
                "Authentication failed.", "This sign-in method is unavailable for this connection."))
        .RequireRateLimiting("authentication")
        .RequireAuthorization(AuthPolicies.DashboardService);

        // The second step of a password sign-in for an account with two-step codes on: the pending token from /auth/login
        // plus a code from the authenticator app (or a recovery code). The token works once, for five minutes, and only
        // from the kind of connection (home or outside) that entered the password.
        group.MapPost("/two-step/verify", async (CompleteTwoStepSignInRequest request, IFirstPartyIdentityService identity,
            DashboardAuthorityProjector projector, [FromServices] SignInWatcher? watcher, CancellationToken ct) =>
        {
            var result = await identity.CompleteTwoStepSignInAsync(request.PendingToken, request.Code, ct,
                ClientIngress.ParseCurrentKeepingEvidence(request.OriginalClientIngress)).ConfigureAwait(false);

            if (OutsideSignInRefusedException.CodeForMessage(result.Error) is { } refusalCode)
            {
                return OutsideRefusal(refusalCode, result.Error!);
            }

            if (result.Succeeded && result.IssuedSession is not null)
            {
                if (watcher is not null)
                {
                    await watcher.SucceededAsync(result.IssuedSession, ct);
                }

                return Results.Ok(await ToResponseAsync(result.IssuedSession, projector, ct));
            }

            return ApiErrors.Problem(
                StatusCodes.Status401Unauthorized,
                "Authentication failed.",
                result.LockedOut ? "The credential is temporarily locked." : result.Error ?? "Invalid code.");
        })
        .WithName("CompleteTwoStepSignIn")
        .Produces<AuthSessionResponse>()
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .AdmitClient<CompleteTwoStepSignInRequest>(IsPasswordSignInAdmitted, () => Results.Unauthorized())
        .RequireRateLimiting("authentication")
        .RequireAuthorization(AuthPolicies.DashboardService);

        group.MapPost("/external-transactions", async (
            BeginExternalIdentityTransactionRequest request,
            HttpContext http,
            AuthenticationProviderConfigurationService providerConfiguration,
            IConfigurationLoader configuration,
            IRequestAuthorityResolver authorities,
            ExternalIdentityTransactionService transactions,
            [FromServices] RecentSignInGuard recentSignIn,
            CancellationToken ct) =>
        {
            var policy = providerConfiguration.LoadWithSecrets();
            if (!AuthenticationReadiness.IsExternalSignInEnabled(policy) ||
                !AuthenticationReadiness.IsConfiguredProvider(policy, configuration.LoadNetwork(), request.Provider, request.Issuer))
            {
                return Results.Unauthorized();
            }

            var authority = await authorities.ResolveAsync(http, ct).ConfigureAwait(false);
            if (request.Purpose == ExternalIdentityTransactionPurposes.Link && !authority.HasHumanContext)
            {
                return Results.Unauthorized();
            }

            // Linking a sign-in provider is a sensitive change, so it needs a recent sign-in (signing in with one is not).
            if (request.Purpose == ExternalIdentityTransactionPurposes.Link
                && await recentSignIn.RefuseIfStaleAsync(http.User, ct).ConfigureAwait(false) is { } stale)
            {
                return stale;
            }

            try
            {
                return Results.Ok(transactions.Begin(
                    request,
                    authority.AccountId,
                    authority.SessionId));
            }
            catch (ArgumentException ex) { return ApiErrors.BadRequest(ex.Message); }
            catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
        }).WithName("BeginExternalIdentityTransaction")
          .Produces<ExternalIdentityTransactionResponse>()
          .RequireRateLimiting("authentication")
          .RequireAuthorization(AuthPolicies.DashboardService);

        group.MapPost("/external-session", async (
            ExternalSessionRequest request,
            IFirstPartyIdentityService identity,
            IAccountExternalLoginService externalLogins,
            AuthenticationProviderConfigurationService providerConfiguration,
            IConfigurationLoader configuration,
            ExternalIdentityTransactionService transactions,
            [FromServices] ITuvimaIdSignInService? tuvimaSignIn,
            IAccountRepository accounts,
            DashboardAuthorityProjector projector,
            CancellationToken ct) =>
        {
            var policy = providerConfiguration.LoadWithSecrets();
            var verified = transactions.Consume(
                request.TransactionTicket,
                ExternalIdentityTransactionPurposes.SignIn);
            // A Tuvima ID identity is vouched for by the Engine's own check of Tuvima ID's token (ID-WP2), not by a configured provider.
            if (verified is null
                || !(AuthenticationReadiness.IsConfiguredProvider(policy, configuration.LoadNetwork(), verified.Provider, verified.Issuer)
                    || (tuvimaSignIn is not null && await tuvimaSignIn.AcceptsIdentityAsync(verified.Provider, verified.Issuer, verified.EngineVerified, ct).ConfigureAwait(false))))
            {
                return Results.Unauthorized();
            }

            try
            {
                var linked = await externalLogins.ResolveAsync(
                    verified.Provider, verified.Issuer, verified.Subject, ct).ConfigureAwait(false);
                if (linked is null)
                {
                    return Results.Unauthorized();
                }

                // Admin powers from a Tuvima ID sign-in need Tuvima ID's two-step (amendment A2, contract 4.5 rule 5). The check is
                // keyed on the Engine-verified Tuvima ID identity only, so every other provider keeps its existing behaviour.
                if (verified.Provider == TuvimaIdSignInRoutes.Provider && !verified.TuvimaMfa
                    && await TuvimaIdAdministratorGate.CanActAsAdministratorAsync(accounts, linked.AccountId, ct).ConfigureAwait(false))
                {
                    return ApiErrors.Forbidden(TuvimaIdAdministratorGate.Code, TuvimaIdAdministratorGate.Message);
                }

                await externalLogins.RecordLoginAsync(linked.Id, ct).ConfigureAwait(false);
                // A person Tuvima ID vouched for counts as secured away from home (non-administrators only; the service decides that part).
                var byTuvimaId = verified.Provider == TuvimaIdSignInRoutes.Provider && tuvimaSignIn is not null
                    && await tuvimaSignIn.AcceptsIdentityAsync(verified.Provider, verified.Issuer, verified.EngineVerified, ct).ConfigureAwait(false);
                return Results.Ok(await ToResponseAsync(await identity.CreateExternalSessionAsync(
                    linked.AccountId, verified.Provider, request.DeviceId, request.DeviceName, request.Client, ct, ClientIngress.ParseCurrentKeepingEvidence(request.OriginalClientIngress),
                    securedByTuvimaId: byTuvimaId).ConfigureAwait(false), projector, ct));
            }
            catch (OutsideSignInRefusedException refused) { return OutsideRefusal(refused.ReasonCode, refused.Message); }
            catch (KeyNotFoundException ex) { return ApiErrors.NotFound(ex.Message); }
        }).WithName("CreateExternalSession")
          .Produces<AuthSessionResponse>()
          .AdmitClient<ExternalSessionRequest>(
              (services, request) => AllowsClient(
                  services.GetRequiredService<IConfigurationLoader>().LoadNetwork(),
                  request.OriginalClientIngress, request.OriginalClientIsHttps,
                  AuthenticationReadiness.IsExternalSignInEnabled(services.GetRequiredService<AuthenticationProviderConfigurationService>().LoadWithSecrets())
                  || services.GetService<ITuvimaIdSignInService>()?.IsAvailable == true),
              () => Results.Unauthorized())
          .RequireAuthorization(AuthPolicies.DashboardService);

        group.MapPost("/external-link", async (
            LinkAccountExternalLoginRequest request,
            HttpContext http,
            IRequestAuthorityResolver authorities,
            ISelfServiceAuthorizationService decisions,
            IAccountExternalLoginService externalLogins,
            AuthenticationProviderConfigurationService providerConfiguration,
            IConfigurationLoader configuration,
            ExternalIdentityTransactionService transactions,
            [FromServices] ITuvimaIdSignInService? tuvimaSignIn,
            [FromServices] RecentSignInGuard recentSignIn,
            [FromServices] IIdentityRepository identities,
            [FromServices] ITuvimaIdPeopleRepository? tuvimaPeople,
            CancellationToken ct) =>
        {
            var authority = await authorities.ResolveAsync(http, ct).ConfigureAwait(false);
            var decision = await decisions.EvaluateAccountAsync(
                authority, authority.AccountId.GetValueOrDefault(), ct).ConfigureAwait(false);
            if (!decision.IsAllowed || authority.AccountId is not { } accountId || authority.SessionId is not { } sessionId)
            {
                return Results.Forbid();
            }

            if (await recentSignIn.RefuseIfStaleAsync(http.User, ct).ConfigureAwait(false) is { } stale)
            {
                return stale;
            }

            var policy = providerConfiguration.LoadWithSecrets();
            if (!AuthenticationReadiness.IsExternalSignInEnabled(policy) && tuvimaSignIn?.IsAvailable != true)
            {
                return Results.Forbid();
            }

            var verified = transactions.Consume(
                request.TransactionTicket,
                ExternalIdentityTransactionPurposes.Link,
                accountId,
                sessionId);
            if (verified is null
                || !(AuthenticationReadiness.IsConfiguredProvider(policy, configuration.LoadNetwork(), verified.Provider, verified.Issuer)
                    || (tuvimaSignIn is not null && await tuvimaSignIn.AcceptsIdentityAsync(verified.Provider, verified.Issuer, verified.EngineVerified, ct).ConfigureAwait(false))))
            {
                return Results.Unauthorized();
            }

            try
            {
                if (verified.Provider == TuvimaIdSignInRoutes.Provider)
                {
                    // Spec A4, contract 4.5 rule 2: Tuvima ID's "match" on the email Library holds links at once; no match, or no answer,
                    // links only from a session a Library password or passkey opened. Linking never creates an administrator either way (A2).
                    var session = await identities.GetSessionByIdAsync(sessionId, ct).ConfigureAwait(false);
                    if (session is null || !TuvimaIdLinkRule.Allows(verified.TuvimaEmailMatch, session.AuthenticationMethod))
                    {
                        return ApiErrors.Forbidden(TuvimaIdLinkRule.Code, TuvimaIdLinkRule.Message);
                    }

                    if (await externalLogins.ResolveAsync(verified.Provider, verified.Issuer, verified.Subject, ct).ConfigureAwait(false) is { } held
                        && held.AccountId == accountId)
                    {
                        // Linking the same Tuvima ID again is how a person answers "check your email link again" (email_match_changed): the
                        // check above passed, so the flag is cleared and nothing else changes.
                        if (tuvimaPeople is not null)
                        {
                            foreach (var person in await tuvimaPeople.GetForAccountAsync(accountId, ct).ConfigureAwait(false))
                            {
                                if (person.ExternalLoginId == held.Id && person.EmailCheckNeededAt is not null)
                                {
                                    await tuvimaPeople.ClearEmailCheckNeededAsync(held.Id, ct).ConfigureAwait(false);
                                }
                            }
                        }

                        return Results.Ok(ProfileContractMapper.ToResponse(held));
                    }
                }

                var linked = await externalLogins.LinkAsync(
                    accountId,
                    verified.Provider,
                    verified.Issuer,
                    verified.Subject,
                    verified.Email,
                    verified.DisplayName,
                    ct,
                    request.Email).ConfigureAwait(false);
                return Results.Ok(ProfileContractMapper.ToResponse(linked));
            }
            catch (ArgumentException ex) { return ApiErrors.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiErrors.Conflict(ex.Message); }
            // Another sign-in took the email between the check and the save.
            catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 19) { return ApiErrors.Conflict("That email is already used."); }
        }).WithName("LinkExternalIdentity")
          .Produces<AccountExternalLoginDto>()
          .RequireRateLimiting("authentication")
          .RequireAuthorization(AuthPolicies.DashboardService);

        group.MapPost("/invitations/accept", async (AcceptAccountInvitationRequest request,
            IConfigurationLoader configuration, IFirstPartyIdentityService identity, DashboardAuthorityProjector projector, CancellationToken ct) =>
        {
            var policy = configuration.LoadCore().Auth;
            if (!AllowsClient(configuration.LoadNetwork(), request.OriginalClientIngress, request.OriginalClientIsHttps,
                policy.PasswordSignInEnabled)
                || !AllowsInvitationFrom(configuration.LoadNetwork(), request.OriginalClientIngress))
            {
                return Results.Unauthorized();
            }

            try { return Results.Ok(await ToResponseAsync(await identity.AcceptInvitationAsync(request.Code, request.Password, request.DeviceId, request.DeviceName, "Library Dashboard", ct, ClientIngress.ParseCurrentKeepingEvidence(request.OriginalClientIngress)).ConfigureAwait(false), projector, ct)); }
            catch (OutsideSignInRefusedException refused) { return OutsideRefusal(refused.ReasonCode, refused.Message); }
            catch (ArgumentException ex) { return ApiErrors.BadRequest(ex.Message); }
            catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
        }).WithName("AcceptAccountInvitation").Produces<AuthSessionResponse>().RequireRateLimiting("authentication").RequireAuthorization(AuthPolicies.DashboardService);

        group.MapPost("/invitations/preview", async (PreviewAccountInvitationRequest request,
            IFirstPartyIdentityService identity, CancellationToken ct) =>
        {
            // A wrong, used or expired code all look the same, so a guess learns nothing.
            return await identity.PreviewInvitationAsync(request.Code, ct).ConfigureAwait(false) is { } preview
                ? Results.Ok(new AccountInvitationPreviewResponse(preview.Email, preview.ExpiresAt))
                : ApiErrors.NotFound("That invitation is invalid, expired, or already used.");
        }).WithName("PreviewAccountInvitation").Produces<AccountInvitationPreviewResponse>().RequireRateLimiting("authentication")
          .AdmitClient<PreviewAccountInvitationRequest>(IsPasswordSignInAdmitted, () => Results.Unauthorized()).RequireAuthorization(AuthPolicies.DashboardService);

        group.MapPost("/session/validate", async (HttpRequest request, IFirstPartyIdentityService identity, DashboardAuthorityProjector projector, CancellationToken ct) =>
        {
            // Only the Dashboard (the service credential) may say where the browser is; it is recorded but not enforced.
            var isDashboard = request.HttpContext.User.HasClaim(TuvimaClaimTypes.DashboardService, "true");
            var currentIngress = isDashboard
                ? RequestIngress.Current(request)
                : ClientIngress.Remote;
            var session = await identity.ValidateSessionAsync(request.Headers[TuvimaAuthDefaults.SessionHeader].ToString(), true, ct, currentIngress).ConfigureAwait(false);
            if (session is not null)
            {
                return Results.Ok(await ToValidationResponseAsync(session, projector, ct));
            }

            // A home session used from outside is not revoked; it is only unusable here. Tell the Dashboard
            // apart from a dead session so the sign-in cookie is kept for when the person is home again.
            var wrongPlace = await identity.ValidateSessionAsync(request.Headers[TuvimaAuthDefaults.SessionHeader].ToString(), false, ct, ClientIngress.ThisComputer).ConfigureAwait(false) is not null;
            return wrongPlace
                ? Results.Json(new { reason = ClientIngressValues.SignInAgainHere }, statusCode: StatusCodes.Status401Unauthorized)
                : Results.Unauthorized();
        }).WithName(PasswordChangeRequiredMiddleware.ValidateSessionEndpoint).Produces<SessionValidationResponse>().RequireAuthorization(AuthPolicies.DashboardService);

        group.MapGet("/sessions", async (ClaimsPrincipal user, IFirstPartyIdentityService identity,
            TimeProvider clock, CancellationToken ct) =>
        {
            var accountId = RequiredGuidClaim(user, TuvimaClaimTypes.AccountId);
            var sessions = await identity.GetSessionsAsync(accountId, ct).ConfigureAwait(false);
            var now = clock.GetUtcNow();
            return Results.Ok(ToActiveSessionResponses(sessions, now));
        }).Produces<IReadOnlyList<DeviceSessionResponse>>().RequireAuthorization(AuthPolicies.HumanSelfService);

        group.MapDelete("/sessions/others", async (ClaimsPrincipal user, IFirstPartyIdentityService identity,
            [FromServices] RecentSignInGuard recentSignIn, CancellationToken ct) =>
        {
            if (await recentSignIn.RefuseIfStaleAsync(user, ct).ConfigureAwait(false) is { } stale)
            {
                return stale;
            }

            var accountId = RequiredGuidClaim(user, TuvimaClaimTypes.AccountId);
            var currentSessionId = RequiredGuidClaim(user, TuvimaClaimTypes.SessionId);
            var revoked = await identity.RevokeOtherSessionsAsync(
                accountId, currentSessionId, "user_revoked_other_sessions", ct).ConfigureAwait(false);
            return Results.Ok(new RevokeOtherSessionsResponse(revoked));
        }).WithName("RevokeOtherAuthSessions").Produces<RevokeOtherSessionsResponse>()
          .RequireAuthorization(AuthPolicies.HumanSelfService);

        group.MapDelete("/sessions/{sessionId:guid}", async (Guid sessionId, ClaimsPrincipal user, IFirstPartyIdentityService identity,
            [FromServices] RecentSignInGuard recentSignIn, CancellationToken ct) =>
        {
            // Signing out the device you are using is always fine; signing out a different one needs a recent sign-in.
            if (!Guid.TryParse(user.FindFirstValue(TuvimaClaimTypes.SessionId), out var currentSessionId)
                || currentSessionId != sessionId)
            {
                if (await recentSignIn.RefuseIfStaleAsync(user, ct).ConfigureAwait(false) is { } stale)
                {
                    return stale;
                }
            }

            var accountId = RequiredGuidClaim(user, TuvimaClaimTypes.AccountId);
            var owned = (await identity.GetSessionsAsync(accountId, ct).ConfigureAwait(false)).Any(session => session.Id == sessionId);
            if (!owned)
            {
                return Results.Forbid();
            }

            return await identity.RevokeSessionAsync(sessionId, "user_revoked", ct).ConfigureAwait(false) ? Results.NoContent() : ApiErrors.NotFound("Session not found.");
        }).WithName(PasswordChangeRequiredMiddleware.RevokeSessionEndpoint).Produces(StatusCodes.Status204NoContent).RequireAuthorization(AuthPolicies.HumanSelfService);

        group.MapPost("/password/change-temporary", async (ChangeTemporaryPasswordRequest request, ClaimsPrincipal user,
            IFirstPartyIdentityService identity, DashboardAuthorityProjector projector, CancellationToken ct) =>
        {
            try
            {
                var issued = await identity.ChangeTemporaryPasswordAsync(
                    RequiredGuidClaim(user, TuvimaClaimTypes.AccountId), request.CurrentPassword, request.NewPassword,
                    request.DeviceId, request.DeviceName, "Library Dashboard", ct,
                    ClientIngress.ParseCurrentKeepingEvidence(request.OriginalClientIngress)).ConfigureAwait(false);
                return Results.Ok(await ToResponseAsync(issued, projector, ct));
            }
            catch (OutsideSignInRefusedException refused) { return OutsideRefusal(refused.ReasonCode, refused.Message); }
            catch (ArgumentException ex) { return ApiErrors.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiErrors.Conflict(ex.Message); }
            catch (UnauthorizedAccessException ex)
            {
                return ApiErrors.Problem(StatusCodes.Status401Unauthorized, "Password not changed.", ex.Message);
            }
        }).WithName(PasswordChangeRequiredMiddleware.ChangeTemporaryPasswordEndpoint).Produces<AuthSessionResponse>().RequireRateLimiting("authentication")
          .AdmitClient<ChangeTemporaryPasswordRequest>(IsPasswordSignInAdmitted, () => Results.Unauthorized())
          .RequireAuthorization(AuthPolicies.HumanSelfService);

        group.MapPost("/password/change", async (ChangePasswordRequest request, ClaimsPrincipal user, IFirstPartyIdentityService identity,
            [FromServices] RecentSignInGuard recentSignIn, CancellationToken ct) =>
        {
            if (await recentSignIn.RefuseIfStaleAsync(user, ct).ConfigureAwait(false) is { } stale)
            {
                return stale;
            }

            try
            {
                await identity.ChangePasswordAsync(RequiredGuidClaim(user, TuvimaClaimTypes.AccountId),
                    request.NewPassword, RequiredGuidClaim(user, TuvimaClaimTypes.SessionId), ct).ConfigureAwait(false);
                return Results.NoContent();
            }
            catch (ArgumentException ex) { return ApiErrors.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiErrors.BadRequest(ex.Message); }
            catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
        }).WithName("ChangePassword").Produces(StatusCodes.Status204NoContent).RequireRateLimiting("authentication").RequireAuthorization(AuthPolicies.HumanSelfService);

        group.MapPost("/password/recovery-codes", async (ClaimsPrincipal user, IFirstPartyIdentityService identity,
            [FromServices] RecentSignInGuard recentSignIn, CancellationToken ct) =>
        {
            if (await recentSignIn.RefuseIfStaleAsync(user, ct).ConfigureAwait(false) is { } stale)
            {
                return stale;
            }

            try
            {
                var codes = await identity.RegenerateRecoveryCodesAsync(RequiredGuidClaim(user, TuvimaClaimTypes.AccountId), ct).ConfigureAwait(false);
                return Results.Ok(new RecoveryCodesResponse(codes));
            }
            catch (InvalidOperationException ex) { return ApiErrors.BadRequest(ex.Message); }
            catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
        }).Produces<RecoveryCodesResponse>().RequireRateLimiting("authentication").RequireAuthorization(AuthPolicies.HumanSelfService);

        // Optional two-step codes from a free authenticator app. All three need a recent sign-in ("confirm it's you").
        group.MapPost("/two-step/setup", async (ClaimsPrincipal user, IFirstPartyIdentityService identity,
            [FromServices] RecentSignInGuard recentSignIn, CancellationToken ct) =>
        {
            if (await recentSignIn.RefuseIfStaleAsync(user, ct).ConfigureAwait(false) is { } stale)
            {
                return stale;
            }

            try
            {
                var setup = await identity.BeginTwoStepSetupAsync(RequiredGuidClaim(user, TuvimaClaimTypes.AccountId), ct).ConfigureAwait(false);
                return Results.Ok(new TwoStepSetupResponse(setup.Secret, setup.OtpAuthUri));
            }
            catch (InvalidOperationException ex) { return ApiErrors.Conflict(ex.Message); }
            catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
        }).WithName("BeginTwoStepSetup").Produces<TwoStepSetupResponse>().ProducesProblem(StatusCodes.Status409Conflict)
          .RequireRateLimiting("authentication").RequireAuthorization(AuthPolicies.HumanSelfService);

        group.MapPost("/two-step/enable", async (EnableTwoStepRequest request, ClaimsPrincipal user, IFirstPartyIdentityService identity,
            [FromServices] RecentSignInGuard recentSignIn, CancellationToken ct) =>
        {
            if (await recentSignIn.RefuseIfStaleAsync(user, ct).ConfigureAwait(false) is { } stale)
            {
                return stale;
            }

            try
            {
                var codes = await identity.EnableTwoStepAsync(RequiredGuidClaim(user, TuvimaClaimTypes.AccountId), request.Code, ct).ConfigureAwait(false);
                return Results.Ok(new RecoveryCodesResponse(codes));
            }
            catch (InvalidOperationException ex) { return ApiErrors.Conflict(ex.Message); }
            catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
        }).WithName("EnableTwoStep").Produces<RecoveryCodesResponse>().ProducesProblem(StatusCodes.Status409Conflict)
          .RequireRateLimiting("authentication").RequireAuthorization(AuthPolicies.HumanSelfService);

        group.MapPost("/two-step/disable", async (DisableTwoStepRequest request, ClaimsPrincipal user, IFirstPartyIdentityService identity,
            [FromServices] RecentSignInGuard recentSignIn, CancellationToken ct) =>
        {
            if (await recentSignIn.RefuseIfStaleAsync(user, ct).ConfigureAwait(false) is { } stale)
            {
                return stale;
            }

            try
            {
                return await identity.DisableTwoStepAsync(
                    RequiredGuidClaim(user, TuvimaClaimTypes.AccountId), RequiredGuidClaim(user, TuvimaClaimTypes.SessionId), request.Code, ct).ConfigureAwait(false)
                    ? Results.NoContent()
                    : Results.Unauthorized();
            }
            catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
        }).WithName("DisableTwoStep").Produces(StatusCodes.Status204NoContent)
          .RequireRateLimiting("authentication").RequireAuthorization(AuthPolicies.HumanSelfService);

        group.MapPost("/password/recover", async (RecoverPasswordRequest request,
            IConfigurationLoader configuration, IFirstPartyIdentityService identity, CancellationToken ct) =>
        {
            var policy = configuration.LoadCore().Auth;
            if (!AllowsClient(configuration.LoadNetwork(), request.OriginalClientIngress, request.OriginalClientIsHttps,
                policy.PasswordSignInEnabled))
            {
                return Results.Unauthorized();
            }

            try
            {
                var codes = await identity.ResetPasswordWithRecoveryCodeAsync(request.Email, request.RecoveryCode, request.NewPassword, ct).ConfigureAwait(false);
                return Results.Ok(new RecoveryCodesResponse(codes));
            }
            catch (ArgumentException ex) { return ApiErrors.BadRequest(ex.Message); }
            catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
        }).WithName("RecoverPassword").Produces<RecoveryCodesResponse>().RequireRateLimiting("authentication").RequireAuthorization(AuthPolicies.DashboardService);

        group.MapPost("/password/reset/begin", async (BeginPasswordResetRequest request,
            IConfigurationLoader configuration, IFirstPartyIdentityService identity, CancellationToken ct) =>
        {
            var policy = configuration.LoadCore().Auth;
            if (!AllowsClient(configuration.LoadNetwork(), request.OriginalClientIngress, request.OriginalClientIsHttps,
                policy.PasswordSignInEnabled))
            {
                return Results.Accepted(value: new BeginPasswordResetResponse(null));
            }

            var token = await identity.BeginPasswordResetAsync(request.Email, ct).ConfigureAwait(false);
            return Results.Accepted(value: new BeginPasswordResetResponse(token));
        }).WithName("BeginPasswordReset").Produces<BeginPasswordResetResponse>(StatusCodes.Status202Accepted).RequireRateLimiting("authentication").RequireAuthorization(AuthPolicies.DashboardService);

        group.MapPost("/password/reset/complete", async (ResetPasswordTokenRequest request,
            IConfigurationLoader configuration, IFirstPartyIdentityService identity, CancellationToken ct) =>
        {
            var policy = configuration.LoadCore().Auth;
            if (!AllowsClient(configuration.LoadNetwork(), request.OriginalClientIngress, request.OriginalClientIsHttps,
                policy.PasswordSignInEnabled))
            {
                return Results.Unauthorized();
            }

            try { await identity.ResetPasswordWithTokenAsync(request.Token, request.NewPassword, ct).ConfigureAwait(false); return Results.NoContent(); }
            catch (ArgumentException ex) { return ApiErrors.BadRequest(ex.Message); }
            catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
        }).WithName("CompletePasswordReset").Produces(StatusCodes.Status204NoContent).RequireRateLimiting("authentication").RequireAuthorization(AuthPolicies.DashboardService);

        group.MapPost("/passkeys/login/options", async (BeginPasskeyLoginRequest request, HttpContext context,
            IAccountRepository accounts, IPasskeyHandler<Account> passkeys, CancellationToken ct) =>
        {
            Account? account = null;
            if (!string.IsNullOrWhiteSpace(request.Email))
            {
                try { account = await accounts.GetByNormalizedEmailAsync(new MailAddress(request.Email.Trim()).Address.ToUpperInvariant(), ct).ConfigureAwait(false); } catch (FormatException) { }
            }
            var result = await passkeys.MakeRequestOptionsAsync(account!, context).ConfigureAwait(false);
            return Results.Ok(new PasskeyOptionsResponse(result.RequestOptionsJson, result.AssertionState ?? string.Empty));
        }).Produces<PasskeyOptionsResponse>()
          .AdmitClient<BeginPasskeyLoginRequest>(
              (services, request) => IsPasskeyPermittedFor(
                  services.GetRequiredService<IConfigurationLoader>(), request.OriginalClientIngress, request.OriginalClientIsHttps),
              () => Results.Unauthorized())
          .RequireRateLimiting("authentication").RequireAuthorization(AuthPolicies.DashboardService);

        group.MapPost("/passkeys/login/complete", async (CompletePasskeyLoginRequest request, HttpContext context,
            IConfigurationLoader configuration, IPasskeyHandler<Account> passkeys, UserManager<Account> users, IFirstPartyIdentityService identity, DashboardAuthorityProjector projector, CancellationToken ct) =>
        {
            var policy = configuration.LoadCore().Auth;
            if (!IsPasskeyAvailable(policy, configuration.LoadNetwork(), request.OriginalClientIngress, request.OriginalClientIsHttps))
            {
                return Results.Unauthorized();
            }

            var result = await passkeys.PerformAssertionAsync(new PasskeyAssertionContext { HttpContext = context, CredentialJson = request.CredentialJson, AssertionState = request.State }).ConfigureAwait(false);
            if (!result.Succeeded || result.User is null || result.Passkey is null)
            {
                return Results.Unauthorized();
            }

            await users.AddOrUpdatePasskeyAsync(result.User, result.Passkey).ConfigureAwait(false);
            try
            {
                return Results.Ok(await ToResponseAsync(await identity.CreatePasskeySessionAsync(result.User.Id, request.DeviceId, request.DeviceName, "Library Dashboard", ct, ClientIngress.ParseCurrentKeepingEvidence(request.OriginalClientIngress)).ConfigureAwait(false), projector, ct));
            }
            catch (OutsideSignInRefusedException refused) { return OutsideRefusal(refused.ReasonCode, refused.Message); }
        }).Produces<AuthSessionResponse>().RequireRateLimiting("authentication").RequireAuthorization(AuthPolicies.DashboardService);

        group.MapPost("/passkeys/registration/options", async (BeginPasskeyRegistrationRequest request,
            ClaimsPrincipal user, HttpContext context, IConfigurationLoader configuration,
            IAccountRepository accounts, IPasskeyHandler<Account> passkeys,
            [FromServices] RecentSignInGuard recentSignIn, CancellationToken ct) =>
        {
            var policy = configuration.LoadCore().Auth;
            if (!IsPasskeyAvailable(policy, configuration.LoadNetwork(), request.OriginalClientIngress, request.OriginalClientIsHttps))
            {
                return Results.Unauthorized();
            }

            if (await recentSignIn.RefuseIfStaleAsync(user, ct).ConfigureAwait(false) is { } stale)
            {
                return stale;
            }

            var account = await accounts.GetByIdAsync(RequiredGuidClaim(user, TuvimaClaimTypes.AccountId), ct).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
            var entity = new PasskeyUserEntity { Id = account.Id.ToString("D"), Name = account.Email ?? account.Id.ToString("D"), DisplayName = account.Email ?? "Library account" };
            var result = await passkeys.MakeCreationOptionsAsync(entity, context).ConfigureAwait(false);
            return Results.Ok(new PasskeyOptionsResponse(result.CreationOptionsJson, result.AttestationState ?? string.Empty));
        }).Produces<PasskeyOptionsResponse>().RequireAuthorization(AuthPolicies.HumanSelfService);

        group.MapPost("/passkeys/registration/complete", async (CompletePasskeyRegistrationRequest request,
            ClaimsPrincipal user, HttpContext context, IConfigurationLoader configuration,
            IAccountRepository accounts, IPasskeyHandler<Account> passkeys, UserManager<Account> users,
            [FromServices] RecentSignInGuard recentSignIn, CancellationToken ct) =>
        {
            var policy = configuration.LoadCore().Auth;
            if (!IsPasskeyAvailable(policy, configuration.LoadNetwork(), request.OriginalClientIngress, request.OriginalClientIsHttps))
            {
                return Results.Unauthorized();
            }

            if (await recentSignIn.RefuseIfStaleAsync(user, ct).ConfigureAwait(false) is { } stale)
            {
                return stale;
            }

            var account = await accounts.GetByIdAsync(RequiredGuidClaim(user, TuvimaClaimTypes.AccountId), ct).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
            var result = await passkeys.PerformAttestationAsync(new PasskeyAttestationContext { HttpContext = context, CredentialJson = request.CredentialJson, AttestationState = request.State }).ConfigureAwait(false);
            if (!result.Succeeded || result.Passkey is null || result.UserEntity?.Id != account.Id.ToString("D"))
            {
                return ApiErrors.BadRequest("Passkey registration could not be verified.");
            }

            result.Passkey.Name = string.IsNullOrWhiteSpace(request.Name) ? "Passkey" : request.Name.Trim()[..Math.Min(request.Name.Trim().Length, 100)];
            var saved = await users.AddOrUpdatePasskeyAsync(account, result.Passkey).ConfigureAwait(false);
            return saved.Succeeded ? Results.NoContent() : ApiErrors.BadRequest("Passkey registration could not be saved.");
        }).WithName("RegisterPasskey").Produces(StatusCodes.Status204NoContent).RequireAuthorization(AuthPolicies.HumanSelfService);

        group.MapGet("/passkeys", async (ClaimsPrincipal user, IAccountRepository accounts, UserManager<Account> users, CancellationToken ct) =>
        {
            var account = await accounts.GetByIdAsync(RequiredGuidClaim(user, TuvimaClaimTypes.AccountId), ct).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
            return Results.Ok((await users.GetPasskeysAsync(account).ConfigureAwait(false)).Select(p => new PasskeyCredentialResponse(Convert.ToBase64String(p.CredentialId), p.Name ?? "Passkey", p.CreatedAt, p.IsBackedUp)).ToList());
        }).Produces<List<PasskeyCredentialResponse>>().RequireAuthorization(AuthPolicies.HumanSelfService);

        group.MapDelete("/passkeys/{credentialId}", async (string credentialId, ClaimsPrincipal user,
            IAccountSignInMethodRepository signInMethods, AuthenticationPolicyMutationGate mutationGate,
            AuthenticationProviderConfigurationService providerConfiguration, IConfigurationLoader configuration,
            IAccountRepository accounts, IIdentityRepository identities, IAccountExternalLoginService externalLogins,
            UserManager<Account> users, [FromServices] RecentSignInGuard recentSignIn, CancellationToken ct) =>
        {
            byte[] id; try { id = Convert.FromBase64String(credentialId); } catch (FormatException) { return ApiErrors.BadRequest("Credential id is invalid."); }
            if (await recentSignIn.RefuseIfStaleAsync(user, ct).ConfigureAwait(false) is { } stale)
            {
                return stale;
            }

            var accountId = RequiredGuidClaim(user, TuvimaClaimTypes.AccountId);
            using var mutation = await mutationGate.EnterAsync(ct).ConfigureAwait(false);
            var account = await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false);
            if (account is null)
            {
                return ApiErrors.NotFound("Account not found.");
            }

            if (!(await users.GetPasskeysAsync(account).ConfigureAwait(false)).Any(passkey => passkey.CredentialId.AsSpan().SequenceEqual(id)))
            {
                return ApiErrors.NotFound("Passkey not found.");
            }

            if (!await HasUsableAccountSignInAsync(providerConfiguration.LoadWithSecrets(), configuration.LoadNetwork(), accountId, accounts,
                   identities, externalLogins, users, excludedPasskeyCredentialId: id, ct: ct).ConfigureAwait(false))
            {
                return ApiErrors.Conflict("Add another enabled sign-in method before removing this passkey.");
            }

            var result = await signInMethods.RemovePasskeyAsync(accountId, id, ct).ConfigureAwait(false);
            return result switch
            {
                SignInMethodRemovalResult.Removed => Results.NoContent(),
                SignInMethodRemovalResult.NotFound => ApiErrors.NotFound("Passkey not found."),
                SignInMethodRemovalResult.LastSignInMethod => ApiErrors.Conflict("Add another sign-in method before removing this passkey."),
                _ => throw new ArgumentOutOfRangeException()
            };
        }).WithName("DeletePasskey").Produces(StatusCodes.Status204NoContent).RequireAuthorization(AuthPolicies.HumanSelfService);

        // A server administrator can set any person's PIN; a household administrator only for people in their own household. People only, never applications.
        group.MapPut("/profiles/{profileId:guid}/pin", async (Guid profileId, SetProfilePinRequest request, HttpContext http, ClaimsPrincipal user,
            [FromServices] IRequestAuthorityResolver authorities, [FromServices] IAccountAccessMutationService mutations,
            [FromServices] RecentSignInGuard recentSignIn, CancellationToken ct) =>
        {
            if (await recentSignIn.RefuseIfStaleAsync(user, ct).ConfigureAwait(false) is { } stale)
            {
                return stale;
            }

            try
            {
                await mutations.SetProfilePinAsync(await authorities.ResolveAsync(http, ct).ConfigureAwait(false), profileId, request.Pin, ct).ConfigureAwait(false);
                return Results.NoContent();
            }
            catch (ArgumentException ex) { return ApiErrors.BadRequest(ex.Message); }
            catch (KeyNotFoundException ex) { return ApiErrors.NotFound(ex.Message); }
            catch (UnauthorizedAccessException ex) { return ApiErrors.Forbidden(ex.Message); }
        }).WithName("SetProfilePin").Produces(StatusCodes.Status204NoContent)
          .RequireEffectiveAdministratorOrHouseholdAdministrator();

        group.MapPost("/session/switch-profile", async (SwitchProfileRequest request, HttpRequest httpRequest, IFirstPartyIdentityService identity, DashboardAuthorityProjector projector, CancellationToken ct) =>
        {
            try
            {
                // Where the Dashboard says the visitor is, as the sign-in handler read it for this same request. Only the Dashboard
                // (service credential) may say so; from any other caller the header is ignored, like for the this-computer sign-in.
                var currentIngress = httpRequest.HttpContext.User.HasClaim(TuvimaClaimTypes.DashboardService, "true")
                    ? RequestIngress.CurrentOrNull(httpRequest)
                    : null;
                var result = await identity.SwitchActiveProfileAsync(
                    httpRequest.Headers[TuvimaAuthDefaults.SessionHeader].ToString(), request.ProfileId, request.Secret, ct, currentIngress).ConfigureAwait(false);
                return Results.Ok(await ToValidationResponseAsync(result, projector, ct));
            }
            catch (Exception ex) when (ex is ProfilePinLockedException or ProfilePinRequiredException or KeyNotFoundException or UnauthorizedAccessException)
            {
                return SwitchProfileFailure(ex);
            }
        }).WithName(ProfilePendingMiddleware.SwitchProfileEndpoint).Produces<SessionValidationResponse>()
          .ProducesProblem(StatusCodes.Status428PreconditionRequired)
          .RequireRateLimiting("authentication-session").RequireAuthorization(AuthPolicies.HumanSelfService);

        // "Confirm it's you": a password or passkey proves the person is still there, which makes the session recent
        // for sensitive actions (change password, passkeys, linked accounts, recovery codes, signing out other devices).
        group.MapPost("/confirm", async (ConfirmItsYouRequest request, ClaimsPrincipal user, HttpContext context,
            [FromServices] IFirstPartyIdentityService identity, [FromServices] IPasskeyHandler<Account> passkeys,
            [FromServices] UserManager<Account> users, CancellationToken ct) =>
        {
            var accountId = RequiredGuidClaim(user, TuvimaClaimTypes.AccountId);
            var sessionId = RequiredGuidClaim(user, TuvimaClaimTypes.SessionId);
            if (!string.IsNullOrEmpty(request.Password))
            {
                return await identity.ConfirmWithPasswordAsync(accountId, sessionId, request.Password, ct, request.TwoStepCode).ConfigureAwait(false)
                    ? Results.NoContent()
                    : Results.Unauthorized();
            }

            if (string.IsNullOrWhiteSpace(request.CredentialJson) || string.IsNullOrWhiteSpace(request.State))
            {
                return ApiErrors.BadRequest("Enter your password or use a passkey.");
            }

            var assertion = await passkeys.PerformAssertionAsync(new PasskeyAssertionContext { HttpContext = context, CredentialJson = request.CredentialJson, AssertionState = request.State }).ConfigureAwait(false);
            if (!assertion.Succeeded || assertion.User is null || assertion.Passkey is null || assertion.User.Id != accountId)
            {
                return Results.Unauthorized();
            }

            await users.AddOrUpdatePasskeyAsync(assertion.User, assertion.Passkey).ConfigureAwait(false);
            return await identity.ConfirmSessionAsync(accountId, sessionId, "Passkey", ct).ConfigureAwait(false)
                ? Results.NoContent()
                : Results.Unauthorized();
        }).WithName("ConfirmItsYou").Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status400BadRequest)
          .RequireRateLimiting("authentication").RequireAuthorization(AuthPolicies.HumanSelfService);

        // 204 when the person signed in or confirmed in the last ten minutes, 403 confirm_its_you when not. Lets the
        // Dashboard ask before a flow that leaves the page (linking a provider) instead of failing halfway through.
        group.MapGet("/confirm/recent", async (ClaimsPrincipal user, [FromServices] RecentSignInGuard recentSignIn, CancellationToken ct) =>
            await recentSignIn.RefuseIfStaleAsync(user, ct).ConfigureAwait(false) ?? Results.NoContent())
          .WithName("CheckRecentSignIn").Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden)
          .RequireAuthorization(AuthPolicies.HumanSelfService);

        group.MapPost("/confirm/passkey-options", async (ClaimsPrincipal user, HttpContext context, IConfigurationLoader configuration,
            [FromServices] IAccountRepository accounts, [FromServices] IPasskeyHandler<Account> passkeys,
            [FromServices] UserManager<Account> users, CancellationToken ct) =>
        {
            if (!configuration.LoadCore().Auth.PasskeySignInEnabled || !AuthenticationReadiness.IsCanonicalOriginReady(configuration.LoadNetwork()))
            {
                return Results.Unauthorized();
            }

            var account = await accounts.GetByIdAsync(RequiredGuidClaim(user, TuvimaClaimTypes.AccountId), ct).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
            if ((await users.GetPasskeysAsync(account).ConfigureAwait(false)).Count == 0)
            {
                return ApiErrors.NotFound("This account has no passkeys.");
            }

            var result = await passkeys.MakeRequestOptionsAsync(account, context).ConfigureAwait(false);
            return Results.Ok(new PasskeyOptionsResponse(result.RequestOptionsJson, result.AssertionState ?? string.Empty));
        }).WithName("BeginConfirmItsYouPasskey").Produces<PasskeyOptionsResponse>().ProducesProblem(StatusCodes.Status404NotFound)
          .RequireRateLimiting("authentication").RequireAuthorization(AuthPolicies.HumanSelfService);

        // The owner of a this-computer-only account adds a password and/or passkey and becomes a normal account:
        // same account, profiles, history and libraries; the old no-password session ends and a new one starts.
        group.MapPost("/account/secure", async (SecureAccountRequest request, HttpRequest httpRequest, HttpContext context,
            ClaimsPrincipal user,
            [FromServices] IFirstPartyIdentityService identity, [FromServices] IAccountRepository accounts,
            [FromServices] IPasskeyHandler<Account> passkeys, [FromServices] UserManager<Account> users,
            [FromServices] DashboardAuthorityProjector projector, CancellationToken ct) =>
        {
            if (!ComesFromThisComputer(httpRequest))
            {
                return ApiErrors.Forbidden("Secure your account on the computer that runs Library.");
            }

            var accountId = RequiredGuidClaim(user, TuvimaClaimTypes.AccountId);
            var account = await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false);
            if (account is null)
            {
                return ApiErrors.NotFound("Account not found.");
            }

            if (!account.IsThisComputerOnly)
            {
                return ApiErrors.Conflict("This account is already secured.");
            }

            // Refuse a weak password before the passkey is saved, so nothing is left behind.
            try
            {
                await identity.ValidateSecureThisComputerAccountAsync(accountId, request.Password, ct, request.Email).ConfigureAwait(false);
            }
            catch (ArgumentException ex) { return ApiErrors.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiErrors.Conflict(ex.Message); }

            var hasPasskey = false;
            if (!string.IsNullOrWhiteSpace(request.PasskeyCredentialJson))
            {
                var attestation = await passkeys.PerformAttestationAsync(new PasskeyAttestationContext { HttpContext = context, CredentialJson = request.PasskeyCredentialJson, AttestationState = request.PasskeyState }).ConfigureAwait(false);
                if (!attestation.Succeeded || attestation.Passkey is null || attestation.UserEntity?.Id != account.Id.ToString("D"))
                {
                    return ApiErrors.BadRequest("Passkey registration could not be verified.");
                }

                var passkeyName = string.IsNullOrWhiteSpace(request.PasskeyName) ? "Passkey" : request.PasskeyName.Trim();
                attestation.Passkey.Name = passkeyName[..Math.Min(passkeyName.Length, 100)];
                if (!(await users.AddOrUpdatePasskeyAsync(account, attestation.Passkey).ConfigureAwait(false)).Succeeded)
                {
                    return ApiErrors.BadRequest("Passkey registration could not be saved.");
                }

                hasPasskey = true;
            }

            SessionIssueResult issued;
            try
            {
                issued = await identity.SecureThisComputerAccountAsync(accountId, request.Password, hasPasskey,
                    request.DeviceId, request.DeviceName, request.Client, ct, request.Email).ConfigureAwait(false);
            }
            catch (ArgumentException ex) { return ApiErrors.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiErrors.Conflict(ex.Message); }
            catch (KeyNotFoundException ex) { return ApiErrors.NotFound(ex.Message); }
            // Another sign-in took the email between the check and the save; nothing else was written yet.
            catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 19) { return ApiErrors.Conflict("That email is already used."); }

            return Results.Ok(await ToResponseAsync(issued, projector, ct));
        }).WithName("SecureThisComputerAccount").Produces<AuthSessionResponse>()
          .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status409Conflict)
          .RequireRateLimiting("authentication").RequireAuthorization(AuthPolicies.HumanSelfService);

        group.MapPost("/intercom-token", (ClaimsPrincipal user, IntercomTokenService tokens) =>
        {
            var sessionId = RequiredGuidClaim(user, TuvimaClaimTypes.SessionId);
            var accountId = RequiredGuidClaim(user, TuvimaClaimTypes.AccountId);
            var created = tokens.Create(sessionId, accountId);
            return Results.Ok(new IntercomTokenResponse(created.Token, created.ExpiresAt));
        }).Produces<IntercomTokenResponse>().RequireRateLimiting(LiveUpdatesRateLimitPolicies.TokenMint).RequireAuthorization(AuthPolicies.HumanSelfService);

        return app;
    }

    /// <summary>How a refused profile switch is answered. A locked profile is a 429 so the Dashboard can tell the person to wait.</summary>
    internal static IResult SwitchProfileFailure(Exception exception) => exception switch
    {
        ProfilePinLockedException => Results.Problem(
            title: "Too many attempts",
            detail: "Too many attempts. Try again later.",
            statusCode: StatusCodes.Status429TooManyRequests),
        ProfilePinRequiredException => Results.Problem(
            title: "Profile PIN required",
            detail: "Enter the target profile's PIN to continue.",
            statusCode: StatusCodes.Status428PreconditionRequired),
        KeyNotFoundException notFound => ApiErrors.NotFound(notFound.Message),
        _ => Results.Unauthorized(),
    };

    internal static async Task<AuthSessionResponse> ToResponseAsync(SessionIssueResult issued, DashboardAuthorityProjector projector, CancellationToken ct) => new()
    {
        SessionId = issued.Session.Id,
        SessionToken = issued.PlaintextToken,
        AccountId = issued.Account.Id,
        ActiveProfileId = issued.ActiveProfile.Id,
        DisplayName = issued.ActiveProfile.DisplayName,
        Authority = await projector.ProjectAsync(issued.Account.Id, issued.ActiveProfile.Id, issued.Session.Id, ct, issued.Session.ProfilePending),
        AuthenticationMethod = issued.Session.AuthenticationMethod,
        ExpiresAt = issued.Session.ExpiresAt,
        RecoveryCodes = issued.RecoveryCodes,
        ChooseProfile = issued.ChooseProfile,
        ProfilePending = issued.Session.ProfilePending,
        PasswordChangeRequired = issued.Account.MustChangePassword,
    };

    private static async Task<SessionValidationResponse> ToValidationResponseAsync(SessionValidationResult result, DashboardAuthorityProjector projector, CancellationToken ct) => new()
    {
        SessionId = result.Session.Id,
        AccountId = result.Account.Id,
        ActiveProfileId = result.ActiveProfile.Id,
        DisplayName = result.ActiveProfile.DisplayName,
        Authority = await projector.ProjectAsync(result.Account.Id, result.ActiveProfile.Id, result.Session.Id, ct, result.Session.ProfilePending),
        AuthenticationMethod = result.Session.AuthenticationMethod,
        ExpiresAt = result.Session.ExpiresAt,
        ProfilePending = result.Session.ProfilePending,
        PasswordChangeRequired = result.Account.MustChangePassword,
    };

    private static Guid RequiredGuidClaim(ClaimsPrincipal user, string type) =>
        Guid.TryParse(user.FindFirstValue(type), out var value)
            ? value
            : throw new UnauthorizedAccessException($"Required claim '{type}' is missing.");

    internal static IReadOnlyList<DeviceSessionResponse> ToActiveSessionResponses(
        IEnumerable<AuthSession> sessions,
        DateTimeOffset now) => sessions
        .Where(session => session.IsActive(now))
        .Select(session => new DeviceSessionResponse
        {
            Id = session.Id,
            AccountId = session.AccountId,
            ActiveProfileId = session.ActiveProfileId,
            DeviceId = session.DeviceId,
            DeviceName = session.DeviceName,
            Client = session.Client,
            AuthenticationMethod = session.AuthenticationMethod,
            CreatedAt = session.CreatedAt,
            LastSeenAt = session.LastSeenAt,
            ExpiresAt = session.ExpiresAt,
            RevokedAt = session.RevokedAt,
        })
        .ToList();

    /// <summary>
    /// Runs the "is this connection allowed to try this sign-in method" decision as an endpoint filter, before the
    /// handler, so the handler itself has no branch on the Dashboard-supplied client flags.
    /// </summary>
    private static RouteHandlerBuilder AdmitClient<TRequest>(
        this RouteHandlerBuilder builder,
        Func<IServiceProvider, TRequest, bool> admits,
        Func<IResult> refusal) =>
        builder.AddEndpointFilter(async (invocation, next) =>
        {
            var request = invocation.GetArgument<TRequest>(0);
            return admits(invocation.HttpContext.RequestServices, request)
                ? await next(invocation).ConfigureAwait(false)
                : refusal();
        });

    /// <summary>
    /// The no-password account works from this computer and from the home network. Only the Dashboard (service credential) may
    /// say where the browser is; a missing, unknown or "remote" header counts as outside, and so does a forwarded request.
    /// </summary>
    private static bool ComesFromLocalNetwork(HttpRequest request) =>
        request.HttpContext.User.HasClaim(TuvimaClaimTypes.DashboardService, "true")
        && ClientIngress.IsOnLocalNetwork(request.Headers[ClientIngressValues.ValidateHeader].ToString())
        && !WasForwarded(request);

    /// <summary>Only the Dashboard (service credential) may say where the browser is; a missing header counts as remote.</summary>
    private static bool ComesFromThisComputer(HttpRequest request) =>
        request.HttpContext.User.HasClaim(TuvimaClaimTypes.DashboardService, "true")
        && ClientIngress.IsThisComputer(request.Headers[ClientIngressValues.ValidateHeader].ToString())
        && !WasForwarded(request);

    private static bool WasForwarded(HttpRequest request) => RequestIngress.WasForwarded(request);

    /// <summary>The refusal the Engine sends when a person with no password or passkey tries to sign in from outside the home network.</summary>
    /// <summary>
    /// The refusal the Engine sends when someone tries to sign in from outside the home network and may not: the person has no
    /// password or passkey (<c>outside_needs_password</c>) or away-from-home access is switched off (<c>outside_access_off</c>).
    /// </summary>
    private static IResult OutsideRefusal(string code, string message) => ApiErrors.Forbidden(code, message);

    private static bool IsPasswordSignInAdmitted(IServiceProvider services, PreviewAccountInvitationRequest request) =>
        IsPasswordSignInAdmitted(services, request.OriginalClientIngress, request.OriginalClientIsHttps)
        && AllowsInvitationFrom(services.GetRequiredService<IConfigurationLoader>().LoadNetwork(), request.OriginalClientIngress);

    /// <summary>
    /// An invitation opened from outside the home network works only while away-from-home access is on (spec remote-access WP5b):
    /// switching it off refuses outside invitations at once, whatever way in is still running. At home it is never refused here.
    /// </summary>
    internal static bool AllowsInvitationFrom(NetworkSettings network, string? originalClientIngress) =>
        ClientIngress.ParseCurrent(originalClientIngress) != ClientIngress.Remote || network.Remote.HasOutsidePath;

    private static bool IsPasswordSignInAdmitted(IServiceProvider services, CompleteTwoStepSignInRequest request) =>
        IsPasswordSignInAdmitted(services, request.OriginalClientIngress, request.OriginalClientIsHttps);

    private static bool IsPasswordSignInAdmitted(IServiceProvider services, ChangeTemporaryPasswordRequest request) =>
        IsPasswordSignInAdmitted(services, request.OriginalClientIngress, request.OriginalClientIsHttps);

    private static bool IsPasswordSignInAdmitted(IServiceProvider services, string? originalClientIngress, bool originalClientIsHttps)
    {
        var configuration = services.GetRequiredService<IConfigurationLoader>();
        return AllowsClient(configuration.LoadNetwork(), originalClientIngress, originalClientIsHttps,
            configuration.LoadCore().Auth.PasswordSignInEnabled);
    }

    private static bool IsLoginPermittedFor(IConfigurationLoader configuration, LocalLoginRequest request)
    {
        var policy = configuration.LoadCore().Auth;
        return AllowsClient(configuration.LoadNetwork(), request.OriginalClientIngress, request.OriginalClientIsHttps, policy.PasswordSignInEnabled);
    }

    private static bool IsPasskeyPermittedFor(IConfigurationLoader configuration, string? originalClientIngress, bool originalClientIsHttps) =>
        IsPasskeyAvailable(configuration.LoadCore().Auth, configuration.LoadNetwork(), originalClientIngress, originalClientIsHttps);

    /// <summary>
    /// Sign-in is allowed whenever the method is enabled. Where the client connects from is no longer checked.
    /// </summary>
    internal static bool AllowsClient(
        NetworkSettings network,
        string? originalClientIngress,
        bool originalClientIsHttps,
        bool methodEnabled) => methodEnabled;

    internal static bool IsPasskeyAvailable(
        AuthSettings policy,
        NetworkSettings network,
        string? originalClientIngress,
        bool originalClientIsHttps) =>
        AllowsClient(network, originalClientIngress, originalClientIsHttps,
            policy.PasskeySignInEnabled && AuthenticationReadiness.IsCanonicalOriginReady(network));

    internal static SignInMethodsResponse BuildSignInMethods(
        AuthSettings policy,
        NetworkSettings network,
        string? originalClientIngress,
        bool originalClientIsHttps) =>
        new(
            AllowsClient(network, originalClientIngress, originalClientIsHttps, policy.PasswordSignInEnabled),
            IsPasskeyAvailable(policy, network, originalClientIngress, originalClientIsHttps),
            AvailableExternalProviders(policy, network, originalClientIngress, originalClientIsHttps),
            AllowsClient(network, originalClientIngress, originalClientIsHttps, true));

    /// <summary>
    /// The email and password form is only offered while some enabled account can use one: an account that has an email and
    /// is not the this-computer-only account (which has no password). An install with only a passwordless owner shows no
    /// password form at all; the owner continues with the this-computer button, or straight in.
    /// </summary>
    internal static SignInMethodsResponse WithPasswordAvailability(SignInMethodsResponse methods, IEnumerable<Account> accounts) =>
        methods.Password && !accounts.Any(account => account.IsEnabled && !account.IsThisComputerOnly && account.HasEmail)
            ? methods with { Password = false }
            : methods;

    /// <summary>The configured sign-in providers a visitor may use from where they are.</summary>
    internal static List<AccountExternalProviderResponse> AvailableExternalProviders(
        AuthSettings policy,
        NetworkSettings network,
        string? originalClientIngress,
        bool originalClientIsHttps) =>
        AllowsClient(network, originalClientIngress, originalClientIsHttps, AuthenticationReadiness.IsExternalSignInEnabled(policy))
            ? policy.ExternalProviders
                .Where(provider => provider.Enabled && AuthenticationReadiness.IsConfiguredProvider(
                    policy,
                    network,
                    provider.Id,
                    provider.Kind.Equals(ExternalAuthProviderKinds.OpenIdConnect, StringComparison.OrdinalIgnoreCase)
                        ? string.IsNullOrWhiteSpace(provider.Issuer) ? provider.Authority : provider.Issuer
                        : provider.Issuer))
                .Select(provider => new AccountExternalProviderResponse(provider.Id, provider.DisplayName))
                .ToList()
            : [];

    internal static async Task<bool> HasUsableAccountSignInAsync(
        AuthSettings policy,
        NetworkSettings network,
        Guid accountId,
        IAccountRepository accounts,
        IIdentityRepository identities,
        IAccountExternalLoginService externalLogins,
        UserManager<Account> users,
        Guid? excludedExternalLoginId = null,
        byte[]? excludedPasskeyCredentialId = null,
        CancellationToken ct = default)
    {
        var account = await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false);
        if (account is null || !account.IsEnabled)
        {
            return false;
        }

        if (policy.PasswordSignInEnabled &&
            await identities.GetAccountCredentialAsync(accountId, AccountCredentialKind.Password, ct)
                .ConfigureAwait(false) is not null)
        {
            return true;
        }

        if (policy.PasskeySignInEnabled && AuthenticationReadiness.IsCanonicalOriginReady(network))
        {
            var passkeys = await users.GetPasskeysAsync(account).ConfigureAwait(false);
            if (passkeys.Any(passkey => excludedPasskeyCredentialId is null ||
                    !passkey.CredentialId.AsSpan().SequenceEqual(excludedPasskeyCredentialId)))
            {
                return true;
            }
        }

        if (AuthenticationReadiness.IsExternalSignInEnabled(policy))
        {
            var linked = await externalLogins.GetByAccountAsync(accountId, ct).ConfigureAwait(false);
            if (linked.Any(login => login.Id != excludedExternalLoginId &&
                    AuthenticationReadiness.IsConfiguredProvider(policy, network, login.Provider, login.Issuer)))
            {
                return true;
            }
        }

        return false;
    }
}
