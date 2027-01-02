using System.Security.Claims;
using System.Text.Json;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Security;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

public static class ClientAuthorizationEndpoints
{
    public static IEndpointRouteBuilder MapClientAuthorizationEndpoints(this IEndpointRouteBuilder app)
    {
        var oauth = app.MapGroup("/api/v1/oauth")
            .WithTags("Client authorization")
            .AllowAnonymous();

        oauth.MapPost("/device_authorization", async (
            HttpRequest httpRequest,
            HttpResponse httpResponse,
            ClientAuthorizationService authorization,
            IConfigurationLoader configuration,
            CancellationToken ct) =>
        {
            try
            {
                var request = await ReadDeviceAuthorizationRequestAsync(httpRequest, ct);
                var publicOrigin = PairingOrigin(httpRequest, configuration.LoadNetwork());
                httpResponse.Headers.CacheControl = "no-store";
                return Results.Ok(await authorization.BeginAsync(request, publicOrigin, ct));
            }
            catch (ArgumentException ex)
            {
                return OAuthError("invalid_request", ex.Message);
            }
            catch (JsonException)
            {
                return OAuthError("invalid_request", "The request body is invalid.");
            }
        })
        .WithName("BeginDeviceAuthorization")
        .WithSummary("Starts RFC 8628-style device-code pairing for a public native client.")
        .Produces<DeviceAuthorizationResponse>()
        .RequireRateLimiting("authentication");

        oauth.MapPost("/token", async (
            HttpRequest httpRequest,
            HttpResponse httpResponse,
            ClientAuthorizationService authorization,
            [FromServices] MediaEngine.Identity.Contracts.IOutsideAccessPolicy outsideAccess,
            CancellationToken ct) =>
        {
            OAuthTokenRequest request;
            try
            {
                request = await ReadTokenRequestAsync(httpRequest, ct);
            }
            catch (JsonException)
            {
                return OAuthError("invalid_request", "The request body is invalid.");
            }

            // With away-from-home access off, a paired app cannot get new tokens from outside; its tokens are not revoked, so it
            // works again at home and when outside access is switched back on.
            if (RequestIngress.DeviceRefusedWhileOutsideAccessOff(httpRequest.HttpContext, outsideAccess))
            {
                return OAuthError("access_denied", "Away-from-home access is off. Connect from home to sign in again.");
            }

            // A refresh token from a no-password account's device is a home-only token too: it cannot be exchanged from outside.
            if (RequestIngress.HomeOnlyTokenRefused(httpRequest.HttpContext, request.RefreshToken))
            {
                return OAuthError("access_denied", "This device can only be used on the home network.");
            }

            httpResponse.Headers.CacheControl = "no-store";
            httpResponse.Headers.Pragma = "no-cache";
            var result = await authorization.ExchangeAsync(request, ct);
            return result.Success is not null
                ? Results.Ok(result.Success)
                : Results.Json(result.Error, statusCode: StatusCodes.Status400BadRequest);
        })
        .WithName("ExchangeClientToken")
        .WithSummary("Exchanges a device code or rotating refresh token for bearer credentials.")
        .Produces<OAuthTokenResponse>()
        .Produces<OAuthErrorResponse>(StatusCodes.Status400BadRequest)
        .RequireRateLimiting("oauth-token");

        var pairing = app.MapGroup("/api/v1/pairing")
            .WithTags("Device pairing")
            .RequireAuthorization(AuthPolicies.DashboardInteractive);

        pairing.MapGet("/review/{userCode}", async (
            string userCode,
            ClientAuthorizationService authorization,
            CancellationToken ct) =>
        {
            var review = await authorization.ReviewAsync(userCode, ct);
            return review is null ? ApiErrors.NotFound("The pairing code is invalid or expired.") : Results.Ok(review);
        })
        .WithName("ReviewDevicePairing")
        .Produces<PairingReviewResponse>()
        .ProducesProblem(StatusCodes.Status404NotFound);

        pairing.MapGet("/reader/{deviceId:guid}/shelf", async (
            Guid deviceId, string? q, int? page, HttpContext http, [FromServices] IRequestAuthorityResolver authorities,
            [FromServices] MediaEngine.Api.Security.ReaderShelfAccess shelves, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (page is < 0 or > 100000 || q is { Length: > 120 } || q?.Any(char.IsControl) == true)
            {
                return ApiErrors.BadRequest("Invalid reader shelf search.");
            }

            var shelf = await shelves.ReviewAsync(await authorities.ResolveAsync(http, ct), deviceId, q?.Trim() ?? "", page ?? 0, ct);
            return shelf is null ? ApiErrors.NotFound("Reader shelf unavailable.") : Results.Ok(shelf);
        }).WithName("GetReaderShelf").Produces<ReaderShelf>()
            .RequireProfileOperation(ApplicationPermissionIds.LibraryRead);

        pairing.MapPost("/reader/{deviceId:guid}/shelf", async (
            Guid deviceId, ReaderShelfChange change, HttpContext http, [FromServices] IRequestAuthorityResolver authorities,
            [FromServices] MediaEngine.Api.Security.ReaderShelfAccess shelves, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            return await shelves.ChangeAsync(await authorities.ResolveAsync(http, ct), deviceId, change, ct)
                ? Results.NoContent() : ApiErrors.NotFound("Reader shelf unavailable.");
        }).WithName("ChangeReaderShelf").Produces(StatusCodes.Status204NoContent)
            .RequireProfileOperation(ApplicationPermissionIds.LibraryRead);

        pairing.MapPost("/reader", async (
            ReaderPairingRequest request,
            HttpContext http,
            ClientAuthorizationService authorization,
            SecureAccountGate secureAccount,
            [FromServices] RecentSignInGuard recentSignIn,
            CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (await recentSignIn.RefuseHumanIfStaleAsync(http.User, ct).ConfigureAwait(false) is { } stale)
            {
                return stale;
            }
            if (await secureAccount.IsLockedAsync(ct).ConfigureAwait(false))
            {
                return SecureAccountGate.Refusal();
            }

            try
            {
                if (request.KoboSync && (request.EnrichedEpub || request.KoReaderProgress || request.ReadestNotes) ||
                    request.KoReaderNotes && (!request.KoReaderProgress || request.ReadestNotes || request.EnrichedEpub) ||
                    request.KoReaderDeletions && !request.KoReaderNotes ||
                    request.ReadestNotes && request.EnrichedEpub || request.ReadestDeletions && !request.ReadestNotes ||
                    (request.KoboDeletions || request.KoboHighlights) && !request.KoboSync)
                {
                    return ApiErrors.BadRequest("Choose only one reader sync mode.");
                }
                var result = await authorization.PairReaderAsync(request.DeviceName,
                    RequiredGuidClaim(http.User, TuvimaClaimTypes.AccountId),
                    RequiredGuidClaim(http.User, TuvimaClaimTypes.ActiveProfileId),
                    ct, http.User.HasClaim(TuvimaClaimTypes.TuvimaIdSession, "true"), request.KoReaderProgress, request.KoboSync,
                    request.ReadestNotes, request.ReadestDeletions, request.KoboDeletions, request.KoboHighlights,
                    request.KoReaderNotes, request.KoReaderDeletions);
                if (result is null)
                {
                    return ApiErrors.BadRequest("Cannot pair this reader.");
                }
                if (request.EnrichedEpub)
                {
                    var profile = RequiredGuidClaim(http.User, TuvimaClaimTypes.ActiveProfileId);
                    var deliveries = http.RequestServices.GetRequiredService<ReaderDeliveryRepository>();
                    if (!await deliveries.EnableCopiesAsync(result.DeviceId, profile, ct))
                    {
                        return ApiErrors.Conflict("This reader is no longer paired.");
                    }
                }
                return Results.Ok(result);
            }
            catch (ArgumentException)
            {
                return ApiErrors.BadRequest("Check the reader name and the mobile application's library permission.");
            }
        })
        .WithName("PairOpdsReader")
        .WithSummary("Pairs a reader with this profile, optionally enabling enriched EPUB copies and KOReader progress.")
        .Produces<ReaderPairingResponse>()
        .RequireRateLimiting("authentication");

        pairing.MapPost("/decision", async (
            PairingDecisionRequest request,
            ClaimsPrincipal user,
            ClientAuthorizationService authorization,
            SecureAccountGate secureAccount,
            [FromServices] RecentSignInGuard recentSignIn,
            CancellationToken ct) =>
        {
            if (request.Approved
                && await recentSignIn.RefuseHumanIfStaleAsync(user, ct).ConfigureAwait(false) is { } stale)
            {
                return stale;
            }

            // Approving a device lets it in from elsewhere, so it waits until the account has a password or passkey.
            if (request.Approved && await secureAccount.IsLockedAsync(ct).ConfigureAwait(false))
            {
                return SecureAccountGate.Refusal();
            }

            try
            {
                var profileId = RequiredGuidClaim(user, TuvimaClaimTypes.ActiveProfileId);
                var accountId = RequiredGuidClaim(user, TuvimaClaimTypes.AccountId);
                return await authorization.DecideAsync(request, accountId, profileId, profileId, ct, user.HasClaim(TuvimaClaimTypes.TuvimaIdSession, "true"))
                    ? Results.NoContent()
                    : ApiErrors.NotFound("The pairing code is invalid, expired, or already decided.");
            }
            catch (ArgumentException ex)
            {
                return ApiErrors.BadRequest(ex.Message);
            }
        })
        .WithName("DecideDevicePairing")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound);

        var devices = app.MapGroup("/api/v1/devices")
            .WithTags("Devices")
            .RequireAuthorization(AuthPolicies.Authenticated);

        // A paired app sees only its own device (a TV switched to another person's profile must not list that person's
        // other devices); a signed-in person keeps the whole profile list. Managing other devices is /access/devices.
        devices.MapGet("/", async (
            HttpContext http,
            [FromServices] IRequestAuthorityResolver resolver,
            ClientAuthorizationService authorization,
            CancellationToken ct) =>
        {
            var profileId = RequiredGuidClaim(http.User, TuvimaClaimTypes.ActiveProfileId);
            var authority = await resolver.ResolveAsync(http, ct);
            var values = await authorization.GetDevicesAsync(profileId, ct);
            if (authority.PrincipalKind != PrincipalKind.Human)
            {
                var ownDeviceId = authority.DeviceId;
                values = values.Where(device => ownDeviceId is not null && device.Id == ownDeviceId).ToList();
            }

            return Results.Ok(values.Select(ToDto));
        })
        .WithName("ListClientDevices")
        .Produces<IReadOnlyList<ClientDeviceDto>>();

        devices.MapPut("/current/capabilities", async (
            ClientCapabilitiesDto request,
            ClaimsPrincipal user,
            ClientAuthorizationService authorization,
            CancellationToken ct) =>
        {
            var deviceId = RequiredGuidClaim(user, TuvimaClaimTypes.DeviceId);
            return await authorization.UpdateCapabilitiesAsync(deviceId, request, ct)
                ? Results.NoContent()
                : ApiErrors.NotFound("Device not found or revoked.");
        })
        .WithName("UpdateClientCapabilities")
        .Produces(StatusCodes.Status204NoContent)
        .RequireClientScope(ClientApiScopes.PlaybackWrite);

        // A paired app lists the people it may switch to. Only the paired app itself (not a browser session) may ask.
        devices.MapGet("/current/profiles", async (
            HttpContext http,
            [FromServices] IRequestAuthorityResolver resolver,
            [FromServices] DeviceProfileSwitchService switcher,
            CancellationToken ct) =>
        {
            var authority = await resolver.ResolveAsync(http, ct);
            var result = await switcher.ListAsync(authority, ct);
            return result.Profiles is { } list
                ? Results.Ok(list)
                : DeviceSwitchError(result.Failure, "Only the paired app of a live device can list its profiles.", http, result.RetryAfterSeconds);
        })
        .WithName("ListCurrentDeviceProfiles")
        .WithSummary("Lists the profiles a paired app may switch to without re-pairing.")
        .Produces<DeviceProfileListDto>()
        .Produces<OAuthErrorResponse>(StatusCodes.Status403Forbidden)
        .Produces<OAuthErrorResponse>(StatusCodes.Status429TooManyRequests);

        // Switching person needs no re-pairing: the same device, a new token pair for the chosen profile, the old pair revoked.
        // The person's PIN is checked at every switch through the same check and lockout the Dashboard uses.
        devices.MapPost("/current/switch-profile", async (
            SwitchDeviceProfileRequest request,
            HttpContext http,
            [FromServices] IRequestAuthorityResolver resolver,
            [FromServices] DeviceProfileSwitchService switcher,
            CancellationToken ct) =>
        {
            var authority = await resolver.ResolveAsync(http, ct);
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.Pragma = "no-cache";
            // The caller's own access token (set only by the bearer handler); the switch needs it to still be live.
            _ = Guid.TryParse(http.User.FindFirstValue(TuvimaClaimTypes.TokenId), out var callerTokenId);
            var result = await switcher.SwitchAsync(authority, callerTokenId, request.ProfileId, request.Pin, ct);
            return result.Tokens is { } tokens
                ? Results.Ok(tokens)
                : DeviceSwitchError(result.Outcome, result.Description, http, result.RetryAfterSeconds);
        })
        .WithName("SwitchCurrentDeviceProfile")
        .WithSummary("Switches the paired app to another profile of its account and returns a fresh token pair bound to it.")
        .Produces<OAuthTokenResponse>()
        .Produces<OAuthErrorResponse>(StatusCodes.Status401Unauthorized)
        .Produces<OAuthErrorResponse>(StatusCodes.Status403Forbidden)
        .Produces<OAuthErrorResponse>(StatusCodes.Status409Conflict)
        .Produces<OAuthErrorResponse>(StatusCodes.Status428PreconditionRequired)
        .Produces<OAuthErrorResponse>(StatusCodes.Status429TooManyRequests);

        // The watching and subtitle preferences of the profile this paired app is using now. Read-only: the profile comes from
        // the token's active-profile claim alone (never the URL), so an app cannot read, or ask for, another person's settings.
        devices.MapGet("/current/playback-preferences", async (
            ClaimsPrincipal user,
            HttpContext http,
            [FromServices] IRequestAuthorityResolver resolver,
            [FromServices] IUserPlaybackSettingsService settings,
            CancellationToken ct) =>
        {
            // Only a paired app's own token: a signed-in Dashboard session (which also carries profile and device claims)
            // and a service Application are refused before any data is read.
            var authority = await resolver.ResolveAsync(http, ct);
            if (authority.PrincipalKind != PrincipalKind.DelegatedUserClient
                || !Guid.TryParse(user.FindFirstValue(TuvimaClaimTypes.ActiveProfileId), out var profileId) || profileId == Guid.Empty
                || !Guid.TryParse(user.FindFirstValue(TuvimaClaimTypes.DeviceId), out var deviceId) || deviceId == Guid.Empty)
            {
                return ApiErrors.Forbidden("Only the paired app of a live device can read its playback preferences.");
            }

            http.Response.Headers.CacheControl = "no-store";
            try
            {
                // With nothing saved this answers the defaults, and it never writes.
                return Results.Ok(NativePlaybackPreferencesMapper.From(await settings.GetAsync(profileId, ct)));
            }
            catch (KeyNotFoundException)
            {
                return ApiErrors.NotFound("Profile not found.");
            }
        })
        .WithName("GetCurrentDevicePlaybackPreferences")
        .WithSummary("Reads the watching and subtitle preferences of the profile the paired app is using now. Read-only.")
        .Produces<NativePlaybackPreferencesDto>()
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.PlaybackRead);

        // What this paired app says it has stored for offline use. Only the paired app's own token may use these
        // routes, the device comes from that token alone, and the list is limited to the token's active profile.
        devices.MapGet("/current/downloads", async (
            HttpContext http,
            [FromServices] IRequestAuthorityResolver resolver,
            [FromServices] DeviceDownloadService downloads,
            CancellationToken ct) =>
        {
            var authority = await resolver.ResolveAsync(http, ct);
            http.Response.Headers.CacheControl = "no-store";
            var result = await downloads.ListAsync(authority, ct);
            return result.Downloads is { } list ? Results.Ok(list) : DeviceDownloadFailure(result.Outcome);
        })
        .WithName("ListCurrentDeviceDownloads")
        .WithSummary("Lists the offline variants and kept photos the paired app reports as stored on its device, for its active profile.")
        .Produces<DeviceDownloadListDto>()
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .RequireClientScope(ClientApiScopes.DownloadsRead);

        devices.MapPost("/current/downloads", async (
            UpsertDeviceDownloadRequest request,
            HttpContext http,
            [FromServices] IRequestAuthorityResolver resolver,
            [FromServices] DeviceDownloadService downloads,
            [FromServices] CatalogueResourceAuthorizationService catalogue,
            CancellationToken ct) =>
        {
            var authority = await resolver.ResolveAsync(http, ct);
            // The same catalogue access the offline download route applies; anything but Allowed reads as not found.
            var outcome = await downloads.UpsertAsync(
                authority,
                request,
                async (assetId, token) => await catalogue.EvaluateAssetAsync(
                    http, assetId, ApplicationPermissionIds.DownloadsRead, token) == CatalogueResourceAccess.Allowed,
                ct);
            return outcome == DeviceDownloadOutcome.Ok ? Results.NoContent() : DeviceDownloadFailure(outcome);
        })
        .WithName("UpsertCurrentDeviceDownload")
        .WithSummary("Reports (or updates) one offline variant or kept photo stored on the paired app's device.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireClientScope(ClientApiScopes.DownloadsWrite);

        devices.MapDelete("/current/downloads/{variantId:guid}", async (
            Guid variantId,
            HttpContext http,
            [FromServices] IRequestAuthorityResolver resolver,
            [FromServices] DeviceDownloadService downloads,
            CancellationToken ct) =>
        {
            var authority = await resolver.ResolveAsync(http, ct);
            var outcome = await downloads.RemoveAsync(authority, variantId, ct);
            return outcome == DeviceDownloadOutcome.Ok ? Results.NoContent() : DeviceDownloadFailure(outcome);
        })
        .WithName("RemoveCurrentDeviceDownload")
        .WithSummary("Removes one offline variant from the paired app's reported list.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.DownloadsWrite);

        devices.MapDelete("/current/downloads/photos/{itemId:guid}", async (
            Guid itemId,
            HttpContext http,
            [FromServices] IRequestAuthorityResolver resolver,
            [FromServices] DeviceDownloadService downloads,
            CancellationToken ct) =>
        {
            var authority = await resolver.ResolveAsync(http, ct);
            var outcome = await downloads.RemovePhotoAsync(authority, itemId, ct);
            return outcome == DeviceDownloadOutcome.Ok ? Results.NoContent() : DeviceDownloadFailure(outcome);
        })
        .WithName("RemoveCurrentDevicePhotoDownload")
        .WithSummary("Removes one kept photo (by its View item id) from the paired app's reported list.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.DownloadsWrite);

        // A paired app can only sign itself out (the apps call this with their own device id). Any other id answers exactly
        // like an unknown device, so a token cannot probe or remove another device of the same profile.
        devices.MapDelete("/{deviceId:guid}", async (
            Guid deviceId,
            HttpContext http,
            [FromServices] IRequestAuthorityResolver resolver,
            ClientAuthorizationService authorization,
            CancellationToken ct) =>
        {
            var profileId = RequiredGuidClaim(http.User, TuvimaClaimTypes.ActiveProfileId);
            var authority = await resolver.ResolveAsync(http, ct);
            if (authority.PrincipalKind != PrincipalKind.Human && authority.DeviceId != deviceId)
            {
                return ApiErrors.NotFound("Device not found or already revoked.");
            }

            return await authorization.RevokeDeviceAsync(deviceId, profileId, ct)
                ? Results.NoContent()
                : ApiErrors.NotFound("Device not found or already revoked.");
        })
        .WithName("RevokeClientDevice")
        .Produces(StatusCodes.Status204NoContent);

        return app;
    }

    private static async Task<DeviceAuthorizationRequest> ReadDeviceAuthorizationRequestAsync(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasFormContentType)
        {
            return await request.ReadFromJsonAsync<DeviceAuthorizationRequest>(cancellationToken: ct)
                ?? throw new ArgumentException("A request body is required.");
        }

        var form = await request.ReadFormAsync(ct);
        var capabilities = string.IsNullOrWhiteSpace(form["capabilities"])
            ? new ClientCapabilitiesDto()
            : JsonSerializer.Deserialize<ClientCapabilitiesDto>(form["capabilities"]!) ?? new ClientCapabilitiesDto();
        return new DeviceAuthorizationRequest
        {
            ClientId = form["client_id"].ToString(),
            ClientName = form["client_name"].ToString(),
            ClientVersion = form["client_version"].ToString(),
            DeviceName = form["device_name"].ToString(),
            DeviceClass = form["device_class"].ToString(),
            Scope = form["scope"].ToString(),
            Capabilities = capabilities,
        };
    }

    private static async Task<OAuthTokenRequest> ReadTokenRequestAsync(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasFormContentType)
        {
            return await request.ReadFromJsonAsync<OAuthTokenRequest>(cancellationToken: ct)
                ?? new OAuthTokenRequest();
        }

        var form = await request.ReadFormAsync(ct);
        return new OAuthTokenRequest
        {
            GrantType = form["grant_type"].ToString(),
            ClientId = form["client_id"].ToString(),
            DeviceCode = form["device_code"].ToString(),
            RefreshToken = form["refresh_token"].ToString(),
        };
    }

    /// <summary>
    /// The origin the pairing link is built from: the public address when one is set, otherwise the
    /// Engine's own request origin. <c>X-Forwarded-*</c> headers are never trusted here; the Dashboard
    /// edge replaces the value with its own host-allow-listed origin.
    /// </summary>
    internal static string PairingOrigin(HttpRequest request, NetworkSettings network)
    {
        if (network.HasValidPublicAddress())
        {
            return network.Remote.PublicHostname!.Trim().TrimEnd('/');
        }

        return $"{request.Scheme}://{request.Host.Value}";
    }

    private static IResult OAuthError(string error, string description) =>
        Results.Json(new OAuthErrorResponse { Error = error, ErrorDescription = description }, statusCode: StatusCodes.Status400BadRequest);

    private static IResult DeviceDownloadFailure(DeviceDownloadOutcome outcome) => outcome switch
    {
        DeviceDownloadOutcome.NotFound => ApiErrors.NotFound("Download not found."),
        DeviceDownloadOutcome.BadRequest => ApiErrors.BadRequest("The download kind must be 'variant' (with asset_id and variant_id) or 'photo' (with photo_item_id)."),
        DeviceDownloadOutcome.PhotoScopeMissing => ApiErrors.Forbidden("Keeping photos on this device needs access to your photos."),
        DeviceDownloadOutcome.TooMany => ApiErrors.Conflict($"A device can list at most {DeviceDownloadRepository.MaxRowsPerDevice} downloads."),
        _ => ApiErrors.Forbidden("Only the paired app of a live device can use its download list."),
    };

    /// <summary>The profile-switch failures, as OAuth-style errors: a missing or wrong PIN is 428 (so a retrying client does not replay it), a profile this account cannot use, or that does not exist, is 403, the profile already in use is 409.</summary>
    private static IResult DeviceSwitchError(DeviceProfileSwitchOutcome outcome, string? description, HttpContext http, int retryAfterSeconds = 0)
    {
        if (retryAfterSeconds > 0)
        {
            http.Response.Headers.RetryAfter = retryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var (status, error) = outcome switch
        {
            DeviceProfileSwitchOutcome.PinRequired => (StatusCodes.Status428PreconditionRequired, "pin_required"),
            DeviceProfileSwitchOutcome.ProfileNotAllowed => (StatusCodes.Status403Forbidden, ClientAuthorizationService.ProfileNotAllowedError),
            DeviceProfileSwitchOutcome.Locked => (StatusCodes.Status429TooManyRequests, "pin_locked"),
            DeviceProfileSwitchOutcome.RateLimited => (StatusCodes.Status429TooManyRequests, "rate_limited"),
            DeviceProfileSwitchOutcome.AlreadyActive => (StatusCodes.Status409Conflict, "already_active_profile"),
            DeviceProfileSwitchOutcome.DeviceUnavailable => (StatusCodes.Status401Unauthorized, "invalid_grant"),
            _ => (StatusCodes.Status403Forbidden, "forbidden"),
        };
        return Results.Json(new OAuthErrorResponse { Error = error, ErrorDescription = description }, statusCode: status);
    }

    private static Guid RequiredGuidClaim(ClaimsPrincipal user, string type) =>
        Guid.TryParse(user.FindFirstValue(type), out var value)
            ? value
            : throw new UnauthorizedAccessException($"Required claim '{type}' is missing.");

    private static ClientDeviceDto ToDto(ClientDevice device) => new()
    {
        Id = device.Id,
        ProfileId = device.ProfileId,
        DeviceName = device.DeviceName,
        DeviceClass = device.DeviceClass,
        ClientId = device.ClientId,
        ClientName = device.ClientName,
        ClientVersion = device.ClientVersion,
        Scopes = ClientAuthorizationService.SplitScopes(device.Scopes),
        CreatedAt = device.CreatedAt,
        LastSeenAt = device.LastSeenAt,
        RevokedAt = device.RevokedAt,
        BackupProfileId = device.BackupProfileId,
    };
}
