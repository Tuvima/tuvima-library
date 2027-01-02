using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;

namespace MediaEngine.Api.Security;

/// <summary>A live paired-app token with everything it is bound to. <paramref name="Profile"/> is the profile the device acts as, in the household of the user.</summary>
public sealed record ClientAccessIdentity(ClientToken Token, ClientDevice Device, Account Account, ActiveProfileAccess Profile, MediaEngine.Domain.Entities.Application Application);

public sealed record ClientTokenResult(OAuthTokenResponse? Success, OAuthErrorResponse? Error)
{
    public static ClientTokenResult Failed(string error, string description, int? interval = null) =>
        new(null, new OAuthErrorResponse { Error = error, ErrorDescription = description, Interval = interval });
}

public sealed class ClientAuthorizationService(
    IClientAuthorizationRepository repository,
    IAccountRepository accounts,
    IApplicationRepository applications,
    IPermissionRegistry permissions,
    TimeProvider timeProvider)
{
    public const string DeviceGrantType = "urn:ietf:params:oauth:grant-type:device_code";
    public const string RefreshGrantType = "refresh_token";
    public static readonly TimeSpan DeviceCodeLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan AccessTokenLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromDays(30);
    public const string ProfileNotAllowedError = "profile_not_allowed";
    private const int InitialPollIntervalSeconds = 5;
    private const string UserCodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private static readonly HashSet<string> ValidDeviceClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "web", "mobile", "television", "automotive",
    };

    public async Task<DeviceAuthorizationResponse> BeginAsync(
        DeviceAuthorizationRequest request,
        string verificationBaseUri,
        CancellationToken ct = default)
    {
        var clientId = RequiredText(request.ClientId, nameof(request.ClientId), 100);
        var application = await applications.GetApplicationByClientIdAsync(clientId, ct).ConfigureAwait(false);
        if (application?.IsEnabled != true || application.ApplicationType != ApplicationType.UserClient)
        {
            throw new ArgumentException("The client_id is not registered for an enabled user-client Application.", nameof(request.ClientId));
        }

        var now = timeProvider.GetUtcNow();
        var deviceCode = RandomToken(32);
        var userCode = RandomUserCode();
        var scopes = NormalizeScopes(
            request.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            useDefaultsWhenEmpty: true);
        var deviceClass = NormalizeDeviceClass(request.DeviceClass);
        // Older Engines ignore the optional request flag. A new grant never changes an existing pairing.
        if (request.RequestPlaylistEditing || scopes.Contains(ClientApiScopes.PlaylistsWrite))
        {
            scopes = scopes.Where(scope => scope != ClientApiScopes.PlaylistsWrite).ToArray();
            if (deviceClass == "mobile" && scopes.Contains(ClientApiScopes.LibraryRead)
                && await HasEffectivePermissionsAsync(application, [ClientApiScopes.PlaylistsWrite], ct).ConfigureAwait(false))
            {
                scopes = [.. scopes, ClientApiScopes.PlaylistsWrite];
            }
        }
        var capabilities = NormalizeCapabilities(request.Capabilities);

        await repository.InsertPairingAsync(new DevicePairingRequest
        {
            Id = Guid.NewGuid(),
            ApplicationId = application.Id,
            DeviceCodeHash = Hash(deviceCode),
            UserCodeHash = Hash(NormalizeUserCode(userCode)),
            ClientId = clientId,
            ClientName = Text(request.ClientName, 100, clientId),
            ClientVersion = Text(request.ClientVersion, 50, "unknown"),
            DeviceName = Text(request.DeviceName, 100, "Unknown device"),
            DeviceClass = deviceClass,
            RequestedScopes = JoinScopes(scopes),
            CapabilitiesJson = JsonSerializer.Serialize(capabilities),
            Status = "pending",
            PollIntervalSeconds = InitialPollIntervalSeconds,
            CreatedAt = now,
            ExpiresAt = now.Add(DeviceCodeLifetime),
        }, ct).ConfigureAwait(false);

        var verificationUri = verificationBaseUri.TrimEnd('/') + "/pair";
        return new DeviceAuthorizationResponse
        {
            DeviceCode = deviceCode,
            UserCode = userCode,
            VerificationUri = verificationUri,
            VerificationUriComplete = $"{verificationUri}?user_code={Uri.EscapeDataString(userCode)}",
            ExpiresIn = checked((int)DeviceCodeLifetime.TotalSeconds),
            Interval = InitialPollIntervalSeconds,
        };
    }

    public async Task<PairingReviewResponse?> ReviewAsync(string userCode, CancellationToken ct = default)
    {
        var pairing = await repository.GetPairingByUserCodeHashAsync(Hash(NormalizeUserCode(userCode)), ct).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        if (pairing is null || pairing.Status != "pending" || pairing.ExpiresAt <= now)
        {
            return null;
        }

        // The photo item is only worth offering when the Application can actually carry the photo scopes to a token.
        var application = await applications.GetApplicationByClientIdAsync(pairing.ClientId, ct).ConfigureAwait(false);
        var offersPhotoScopes = application?.IsEnabled == true
            && application.Id == pairing.ApplicationId
            && application.ApplicationType == ApplicationType.UserClient
            && await HasEffectivePermissionsAsync(application, ClientApiScopes.Photos, ct).ConfigureAwait(false);

        return new PairingReviewResponse
        {
            RequestId = pairing.Id,
            ClientId = pairing.ClientId,
            ClientName = pairing.ClientName,
            ClientVersion = pairing.ClientVersion,
            DeviceName = pairing.DeviceName,
            DeviceClass = pairing.DeviceClass,
            RequestedScopes = SplitScopes(pairing.RequestedScopes),
            ExpiresAt = pairing.ExpiresAt,
            OffersPhotoScopes = offersPhotoScopes,
            OffersBackup = pairing.DeviceClass == "mobile" && application?.IsEnabled == true &&
                application.Id == pairing.ApplicationId && application.ApplicationType == ApplicationType.UserClient &&
                await HasEffectivePermissionsAsync(application, [ClientApiScopes.ViewUpload], ct).ConfigureAwait(false),
        };
    }

    /// <summary>
    /// Records the person's decision. Approving grants exactly what the decision lists, within what the app asked for,
    /// and photo scopes are only ever granted when listed. An approval must name its scopes: omitted (null), empty, or
    /// naming nothing the app asked for leaves nothing to grant. Approving with nothing to grant, or granting photo scopes
    /// the Application does not hold, throws <see cref="ArgumentException"/> before anything is stored, so no useless or
    /// half-working device is created. A denial needs no scopes. An unknown, expired or already decided code returns false
    /// before any of that is checked.
    /// </summary>
    public async Task<bool> DecideAsync(
        PairingDecisionRequest request,
        Guid accountId,
        Guid profileId,
        Guid approvedByProfileId,
        CancellationToken ct = default,
        bool approvedWithTuvimaId = false)
    {
        var pairing = await repository.GetPairingByUserCodeHashAsync(Hash(NormalizeUserCode(request.UserCode)), ct).ConfigureAwait(false);
        if (pairing is null)
        {
            return false;
        }

        // An expired or already decided code answers exactly as it always has, before any scope is looked at.
        if (pairing.Status != "pending" || pairing.ExpiresAt <= timeProvider.GetUtcNow())
        {
            return false;
        }

        var requested = SplitScopes(pairing.RequestedScopes);

        // Nothing is granted that the decision does not name: an omitted list grants nothing, so there is no path that
        // silently grants everything the app asked for (photo scopes included), and unticking everything on the pairing
        // screen grants nothing.
        var approved = request.Scopes is null
            ? []
            : NormalizeScopes(request.Scopes).Where(requested.Contains).ToArray();
        var account = await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false);
        // The person approving acts as a profile of their own household (a profile of another household answers like a missing one).
        var profile = await accounts.GetActiveProfileAccessAsync(accountId, profileId, ct).ConfigureAwait(false);
        var boundApplication = await applications.GetApplicationByClientIdAsync(pairing.ClientId, ct).ConfigureAwait(false);
        if (account?.IsEnabled != true || profile is null ||
            boundApplication?.IsEnabled != true || boundApplication.Id != pairing.ApplicationId ||
            boundApplication.ApplicationType != ApplicationType.UserClient)
        {
            return false;
        }

        if (request.Approved)
        {
            if (approved.Length == 0)
            {
                throw new ArgumentException("Choose at least one thing this device may do, or deny the request.");
            }

            // Photo access needs the Application to hold the photo permissions too; otherwise the device would show as paired
            // and then fail at token exchange.
            if (approved.Contains(ClientApiScopes.PlaylistsWrite)
                && (pairing.DeviceClass != "mobile" || !approved.Contains(ClientApiScopes.LibraryRead)
                    || !await HasEffectivePermissionsAsync(boundApplication, [ClientApiScopes.PlaylistsWrite], ct).ConfigureAwait(false)))
            {
                throw new ArgumentException("Playlist editing needs an authorized phone and library access.");
            }
            if (approved.Contains(ClientApiScopes.ViewUpload) && pairing.DeviceClass != "mobile")
            {
                throw new ArgumentException("Only a phone may request camera backup.");
            }

            var photoScopes = approved.Where(scope => scope == ClientApiScopes.ViewUpload || ClientApiScopes.Photos.Contains(scope, StringComparer.Ordinal)).ToArray();
            if (photoScopes.Length > 0
                && !await HasEffectivePermissionsAsync(boundApplication, photoScopes, ct).ConfigureAwait(false))
            {
                throw new ArgumentException("This app is not allowed to use photos and videos, so that option cannot be approved.");
            }
        }

        return await repository.DecidePairingAsync(
            pairing.Id,
            request.Approved,
            accountId,
            profileId,
            approvedByProfileId,
            JoinScopes(request.Approved ? approved : []),
            timeProvider.GetUtcNow(),
            request.Approved && approvedWithTuvimaId,
            ct).ConfigureAwait(false);
    }

    public Task<ClientTokenResult> ExchangeAsync(OAuthTokenRequest request, CancellationToken ct = default) =>
        request.GrantType switch
        {
            DeviceGrantType => ExchangeDeviceCodeAsync(request, ct),
            RefreshGrantType => RefreshAsync(request, ct),
            _ => Task.FromResult(ClientTokenResult.Failed("unsupported_grant_type", "The requested grant type is not supported.")),
        };

    // Separate the stored credential namespace from OAuth. Even a reader password sent verbatim
    // as a bearer cannot authorize an app request. No refresh token is distributed to the reader.
    private const string ReaderPrefix = "opds:";
    private const string SyncPrefix = "kosync:";
    private static readonly string[] ReaderSyncScopes =
        [ClientApiScopes.LibraryRead, ClientApiScopes.ProgressRead, ClientApiScopes.ProgressWrite];

    // KOReader sends the MD5 of the issued random password as a bearer-equivalent
    // key. Store only a domain-separated SHA-256 hash, never the key itself.
    internal static string ReaderSyncKey(string password) =>
        Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(password)));

    public async Task<ReaderPairingResponse?> PairReaderAsync(
        string name, Guid account, Guid profile, CancellationToken ct, bool approvedWithTuvimaId = false,
        bool koReaderProgress = false, bool koboSync = false, bool readestNotes = false, bool readestDeletions = false,
        bool koboDeletions = false, bool koboHighlights = false, bool koReaderNotes = false, bool koReaderDeletions = false)
    {
        koReaderProgress |= koboSync || readestNotes;
        const string client = "tuvima-mobile";
        var pending = await BeginAsync(new DeviceAuthorizationRequest
        {
            ClientId = client,
            ClientName = readestNotes ? "Readest" : koboSync ? "Kobo" : koReaderProgress ? "KOReader" : "OPDS",
            ClientVersion = koReaderProgress && koReaderNotes ? (koReaderDeletions ? "koreader-2" : "koreader-1") :
                readestNotes ? (readestDeletions ? "readest-2" : "readest-1") :
                koboSync && koboHighlights ? (koboDeletions ? "kobo-4" : "kobo-3") :
                koboSync ? (koboDeletions ? "kobo-2" : "kobo-1") : "1.2",
            DeviceName = RequiredText(name, nameof(name), 100),
            DeviceClass = "mobile",
            Scope = koReaderProgress ? JoinScopes(ReaderSyncScopes) : ClientApiScopes.LibraryRead,
        }, string.Empty, ct).ConfigureAwait(false);
        if (!await DecideAsync(new PairingDecisionRequest
        {
            UserCode = pending.UserCode,
            Approved = true,
            Scopes = koReaderProgress ? ReaderSyncScopes : [ClientApiScopes.LibraryRead],
        }, account, profile, profile, ct, approvedWithTuvimaId).ConfigureAwait(false))
        {
            return null;
        }

        var result = await ExchangeDeviceCodeAsync(new OAuthTokenRequest
        {
            ClientId = client,
            DeviceCode = pending.DeviceCode,
            GrantType = DeviceGrantType,
        }, ct, reader: true).ConfigureAwait(false);
        return result.Success is { } grant ? new ReaderPairingResponse
        {
            DeviceId = grant.DeviceId,
            Password = grant.AccessToken,
            ExpiresAt = timeProvider.GetUtcNow().Add(RefreshTokenLifetime),
        } : null;
    }

    internal async Task<ClientAccessIdentity?> ValidateReaderPasswordAsync(string password, CancellationToken ct, bool sync = false)
    {
        var reader = sync
            ? await ValidateCredentialAsync(SyncPrefix + password, ct).ConfigureAwait(false)
            : await ValidateCredentialAsync(ReaderPrefix + password, ct).ConfigureAwait(false)
                ?? await ValidateCredentialAsync(SyncPrefix + ReaderSyncKey(password), ct).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        if (reader is not null && now - reader.Device.LastSeenAt >= TimeSpan.FromMinutes(1))
        {
            await repository.MarkSeenAsync(reader.Device.Id, now, ct).ConfigureAwait(false);
        }

        return reader;
    }

    public Task<ClientAccessIdentity?> ValidateAccessTokenAsync(string plaintextToken, CancellationToken ct = default) =>
        plaintextToken?.StartsWith(ReaderPrefix, StringComparison.Ordinal) == true
            || plaintextToken?.StartsWith(SyncPrefix, StringComparison.Ordinal) == true
            ? Task.FromResult<ClientAccessIdentity?>(null)
            : ValidateCredentialAsync(plaintextToken, ct);

    private async Task<ClientAccessIdentity?> ValidateCredentialAsync(string? plaintextToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(plaintextToken) || plaintextToken.Length > 512)
        {
            return null;
        }

        var match = await repository.FindActiveAccessTokenAsync(Hash(plaintextToken), timeProvider.GetUtcNow(), ct).ConfigureAwait(false);
        if (match is null)
        {
            return null;
        }

        var live = await ValidateBindingAsync(match.Value.Token, match.Value.Device, ct).ConfigureAwait(false);
        return live;
    }

    public Task<IReadOnlyList<ClientDevice>> GetDevicesAsync(Guid profileId, CancellationToken ct = default) =>
        repository.GetDevicesAsync(profileId, ct);

    public Task<ClientDevice?> GetDeviceAsync(Guid deviceId, CancellationToken ct = default) =>
        repository.GetDeviceAsync(deviceId, ct);

    /// <summary>
    /// Keeps what a device reported about itself. The limits the Engine learned and the device's video options stay as they were: an app
    /// cannot set or clear them through a report (an administrator clears the limits on the Devices page; options have their own action).
    /// </summary>
    public async Task<bool> UpdateCapabilitiesAsync(Guid deviceId, ClientCapabilitiesDto capabilities, CancellationToken ct = default)
    {
        var device = await repository.GetDeviceAsync(deviceId, ct).ConfigureAwait(false);
        var stored = device is null ? null : ReadCapabilities(device);
        return await repository.UpdateCapabilitiesAsync(
            deviceId,
            JsonSerializer.Serialize(ClientCapabilitiesNormalizer.Normalize(capabilities, stored?.LearnedLimits, stored?.VideoOptions)),
            timeProvider.GetUtcNow(),
            ct).ConfigureAwait(false);
    }

    /// <summary>Remembers that a device could not play a kind of file in a rung, so its next start of that kind begins one rung lower.</summary>
    public async Task<bool> RecordLearnedLimitAsync(
        Guid deviceId, string failedRung, string videoCodec, string container, bool tenBit, CancellationToken ct = default)
    {
        var device = await repository.GetDeviceAsync(deviceId, ct).ConfigureAwait(false);
        if (device is null || !device.IsActive)
        {
            return false;
        }

        var capabilities = ReadCapabilities(device);
        var learned = LearnedPlaybackLimits.Learn(
            capabilities.LearnedLimits, failedRung, videoCodec, container, tenBit, timeProvider.GetUtcNow());
        return await repository.UpdateCapabilitiesAsync(
            deviceId,
            JsonSerializer.Serialize(ClientCapabilitiesNormalizer.WithLearned(capabilities, learned)),
            device.LastSeenAt,
            ct).ConfigureAwait(false);
    }

    /// <summary>Saves a device's per-device video options (playback-path spec D15). The device's last-seen time is left alone.</summary>
    public async Task<bool> SetVideoOptionsAsync(Guid deviceId, DeviceVideoOptionsDto options, CancellationToken ct = default)
    {
        var device = await repository.GetDeviceAsync(deviceId, ct).ConfigureAwait(false);
        if (device is null || !device.IsActive)
        {
            return false;
        }

        return await repository.UpdateCapabilitiesAsync(
            deviceId,
            JsonSerializer.Serialize(ClientCapabilitiesNormalizer.WithOptions(ReadCapabilities(device), options)),
            device.LastSeenAt,
            ct).ConfigureAwait(false);
    }

    /// <summary>Forgets every limit the Engine learned for a device. The device's last-seen time is left alone.</summary>
    public async Task<bool> ClearLearnedLimitsAsync(Guid deviceId, CancellationToken ct = default)
    {
        var device = await repository.GetDeviceAsync(deviceId, ct).ConfigureAwait(false);
        if (device is null || !device.IsActive)
        {
            return false;
        }

        return await repository.UpdateCapabilitiesAsync(
            deviceId,
            JsonSerializer.Serialize(ClientCapabilitiesNormalizer.WithLearned(ReadCapabilities(device), [])),
            device.LastSeenAt,
            ct).ConfigureAwait(false);
    }

    /// <summary>What a device last reported; an empty report when it never has or the stored text cannot be read.</summary>
    public static ClientCapabilitiesDto ReadCapabilities(ClientDevice device)
    {
        try
        {
            return JsonSerializer.Deserialize<ClientCapabilitiesDto>(device.CapabilitiesJson) ?? new ClientCapabilitiesDto();
        }
        catch (JsonException)
        {
            // A report that cannot be read is treated as "nothing reported", the same as a device that never reported.
            return new ClientCapabilitiesDto();
        }
    }

    public Task<bool> RevokeDeviceAsync(Guid deviceId, Guid profileId, CancellationToken ct = default) =>
        repository.RevokeDeviceAsync(deviceId, profileId, timeProvider.GetUtcNow(), "user_revoked", ct);

    /// <summary>
    /// Re-binds a paired device to another profile of the same account and issues a fresh token pair for it. The caller
    /// has already decided the person may use the profile and has checked its PIN; this re-checks everything a refresh
    /// checks (account, the new profile's grant, Application and its scopes), revokes every earlier token of the device,
    /// and keeps the device id and approved scopes. Only the profile changes.
    /// <paramref name="expectedProfileId"/> is the profile the caller authenticated as and <paramref name="callerTokenId"/>
    /// its access token: the switch only happens if the device is still on that profile and that token is still live, so
    /// of two switches made at once only one succeeds. <paramref name="audit"/> is stored in the same transaction.
    /// </summary>
    public async Task<ClientTokenResult> SwitchDeviceProfileAsync(
        Guid deviceId,
        Guid accountId,
        Guid expectedProfileId,
        Guid callerTokenId,
        Guid targetProfileId,
        AuthorizationAuditEvent audit,
        CancellationToken ct = default)
    {
        var device = await repository.GetDeviceAsync(deviceId, ct).ConfigureAwait(false);
        if (device is null || !device.IsActive || device.AccountId != accountId || device.ProfileId != expectedProfileId)
        {
            return ClientTokenResult.Failed("invalid_grant", "The device is no longer paired or has already switched profile.");
        }

        var account = await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false);
        // Only a profile of the user's own household can be switched to; another household's profile and an unknown id answer the same.
        var target = await accounts.GetActiveProfileAccessAsync(accountId, targetProfileId, ct).ConfigureAwait(false);
        var application = await applications.GetApplicationAsync(device.ApplicationId, ct).ConfigureAwait(false);
        var boundApplication = await applications.GetApplicationByClientIdAsync(device.ClientId, ct).ConfigureAwait(false);
        if (account?.IsEnabled != true || application?.IsEnabled != true ||
            boundApplication?.Id != application.Id || boundApplication.ApplicationType != ApplicationType.UserClient)
        {
            return ClientTokenResult.Failed("invalid_grant", "The account or Application is unavailable.");
        }

        if (target is null)
        {
            return ClientTokenResult.Failed(ProfileNotAllowedError, "This account cannot use that profile.");
        }

        if (!await HasEffectivePermissionsAsync(application, SplitScopes(device.Scopes), ct).ConfigureAwait(false))
        {
            return ClientTokenResult.Failed("invalid_grant", "The device's scopes are no longer granted to the Application.");
        }

        var now = timeProvider.GetUtcNow();
        var familyId = Guid.NewGuid();
        var access = NewToken(application.Id, accountId, deviceId, targetProfileId, familyId, "access", device.Scopes, account.AuthorizationVersion, target.AuthorizationVersion, application.AuthorizationVersion, 0, AccessTokenLifetime, now, account.IsThisComputerOnly);
        var refresh = NewToken(application.Id, accountId, deviceId, targetProfileId, familyId, "refresh", device.Scopes, account.AuthorizationVersion, target.AuthorizationVersion, application.AuthorizationVersion, 0, RefreshTokenLifetime, now, account.IsThisComputerOnly);
        if (!await repository.SwitchDeviceProfileAsync(
                deviceId, accountId, expectedProfileId, callerTokenId, targetProfileId, access.Entity, refresh.Entity, now, "profile_switched", audit, ct).ConfigureAwait(false))
        {
            return ClientTokenResult.Failed("invalid_grant", "The device is no longer paired or has already switched profile.");
        }

        return Success(access.Plaintext, refresh.Plaintext, deviceId, targetProfileId, device.Scopes);
    }

    private async Task<ClientTokenResult> ExchangeDeviceCodeAsync(OAuthTokenRequest request, CancellationToken ct, bool reader = false)
    {
        if (string.IsNullOrWhiteSpace(request.DeviceCode))
        {
            return ClientTokenResult.Failed("invalid_request", "device_code is required.");
        }

        var pairing = await repository.GetPairingByDeviceCodeHashAsync(Hash(request.DeviceCode), ct).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        if (pairing is null || !string.Equals(pairing.ClientId, request.ClientId, StringComparison.Ordinal))
        {
            return ClientTokenResult.Failed("invalid_grant", "The device code is invalid.");
        }
        if (pairing.ExpiresAt <= now)
        {
            return ClientTokenResult.Failed("expired_token", "The device code has expired.");
        }

        if (pairing.LastPolledAt is { } lastPoll
            && now < lastPoll.AddSeconds(pairing.PollIntervalSeconds))
        {
            var slower = Math.Min(60, pairing.PollIntervalSeconds + 5);
            await repository.RecordPairingPollAsync(pairing.Id, now, slower, ct).ConfigureAwait(false);
            return ClientTokenResult.Failed("slow_down", "Polling is faster than the permitted interval.", slower);
        }

        await repository.RecordPairingPollAsync(pairing.Id, now, pairing.PollIntervalSeconds, ct).ConfigureAwait(false);
        if (pairing.Status == "pending")
        {
            return ClientTokenResult.Failed("authorization_pending", "The device is waiting for approval.", pairing.PollIntervalSeconds);
        }
        if (pairing.Status == "denied")
        {
            return ClientTokenResult.Failed("access_denied", "The device request was denied.");
        }
        if (pairing.Status != "approved" || pairing.ProfileId is not Guid profileId || pairing.AccountId is not Guid accountId)
        {
            return ClientTokenResult.Failed("expired_token", "The device authorization has already been consumed.");
        }

        var account = await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false);
        var profile = await accounts.GetActiveProfileAccessAsync(accountId, profileId, ct).ConfigureAwait(false);
        var application = await applications.GetApplicationByClientIdAsync(pairing.ClientId, ct).ConfigureAwait(false);
        if (account?.IsEnabled != true || profile is null || application?.IsEnabled != true ||
            application.Id != pairing.ApplicationId || application.ApplicationType != ApplicationType.UserClient)
        {
            return ClientTokenResult.Failed("access_denied", "The approved account, profile, or Application is unavailable.");
        }

        if (!await HasEffectivePermissionsAsync(application, SplitScopes(pairing.ApprovedScopes), ct).ConfigureAwait(false))
        {
            return ClientTokenResult.Failed("access_denied", "The approved scopes are no longer granted to the Application.");
        }

        var deviceId = Guid.NewGuid();
        var familyId = Guid.NewGuid();
        var scopes = pairing.ApprovedScopes;
        if (reader && (account.IsThisComputerOnly ||
            (scopes != ClientApiScopes.LibraryRead && scopes != JoinScopes(ReaderSyncScopes))))
        {
            return ClientTokenResult.Failed("access_denied", "Reader pairing is unavailable.");
        }
        var access = NewToken(application.Id, accountId, deviceId, profileId, familyId, "access", scopes, account.AuthorizationVersion, profile.AuthorizationVersion, application.AuthorizationVersion, 0,
            reader ? RefreshTokenLifetime : AccessTokenLifetime, now, account.IsThisComputerOnly, reader);
        var refresh = NewToken(application.Id, accountId, deviceId, profileId, familyId, "refresh", scopes, account.AuthorizationVersion, profile.AuthorizationVersion, application.AuthorizationVersion, 0, RefreshTokenLifetime, now, account.IsThisComputerOnly);
        var device = new ClientDevice
        {
            Id = deviceId,
            ApplicationId = application.Id,
            AccountId = accountId,
            ProfileId = profileId,
            DeviceName = pairing.DeviceName,
            DeviceClass = pairing.DeviceClass,
            ClientId = pairing.ClientId,
            ClientName = pairing.ClientName,
            ClientVersion = pairing.ClientVersion,
            Scopes = scopes,
            CapabilitiesJson = pairing.CapabilitiesJson,
            CreatedAt = now,
            LastSeenAt = now,
            PairedWithTuvimaId = pairing.ApprovedWithTuvimaId,
        };

        if (!await repository.ConsumePairingAsync(pairing, device, access.Entity, refresh.Entity, now, ct).ConfigureAwait(false))
        {
            return ClientTokenResult.Failed("expired_token", "The device authorization has already been consumed.");
        }

        return Success(access.Plaintext, refresh.Plaintext, deviceId, profileId, scopes);
    }

    private async Task<ClientTokenResult> RefreshAsync(OAuthTokenRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return ClientTokenResult.Failed("invalid_request", "refresh_token is required.");
        }

        var match = await repository.FindRefreshTokenAsync(Hash(request.RefreshToken), ct).ConfigureAwait(false);
        if (match is null || !string.Equals(match.Value.Device.ClientId, request.ClientId, StringComparison.Ordinal))
        {
            return ClientTokenResult.Failed("invalid_grant", "The refresh token is invalid.");
        }

        var current = match.Value.Token;
        var now = timeProvider.GetUtcNow();
        if (current.ConsumedAt is not null || current.RevokedAt is not null)
        {
            await repository.RevokeTokenFamilyAsync(current.TokenFamilyId, now, "refresh_token_replay", ct).ConfigureAwait(false);
            return ClientTokenResult.Failed("invalid_grant", "Refresh token replay was detected and the device grant was revoked.");
        }
        if (current.ExpiresAt <= now || !match.Value.Device.IsActive)
        {
            return ClientTokenResult.Failed("invalid_grant", "The refresh token is expired or revoked.");
        }

        var live = await ValidateBindingAsync(current, match.Value.Device, ct).ConfigureAwait(false);
        if (live is null)
        {
            return ClientTokenResult.Failed("invalid_grant", "The account, profile, Application, or scope grant changed.");
        }

        var nextGeneration = checked(current.Generation + 1);
        var access = NewToken(current.ApplicationId, current.AccountId, current.DeviceId, current.ProfileId, current.TokenFamilyId, "access", current.Scopes, live.Account.AuthorizationVersion, live.Profile.AuthorizationVersion, live.Application.AuthorizationVersion, nextGeneration, AccessTokenLifetime, now, live.Account.IsThisComputerOnly);
        var refresh = NewToken(current.ApplicationId, current.AccountId, current.DeviceId, current.ProfileId, current.TokenFamilyId, "refresh", current.Scopes, live.Account.AuthorizationVersion, live.Profile.AuthorizationVersion, live.Application.AuthorizationVersion, nextGeneration, RefreshTokenLifetime, now, live.Account.IsThisComputerOnly);
        if (!await repository.RotateRefreshTokenAsync(current, access.Entity, refresh.Entity, now, ct).ConfigureAwait(false))
        {
            await repository.RevokeTokenFamilyAsync(current.TokenFamilyId, now, "refresh_token_replay", ct).ConfigureAwait(false);
            return ClientTokenResult.Failed("invalid_grant", "Refresh token replay was detected and the device grant was revoked.");
        }

        return Success(access.Plaintext, refresh.Plaintext, current.DeviceId, current.ProfileId, current.Scopes);
    }

    private static ClientTokenResult Success(string access, string refresh, Guid deviceId, Guid profileId, string scopes) =>
        new(new OAuthTokenResponse
        {
            AccessToken = access,
            RefreshToken = refresh,
            ExpiresIn = checked((int)AccessTokenLifetime.TotalSeconds),
            Scope = scopes,
            DeviceId = deviceId,
            ProfileId = profileId,
        }, null);

    private static (ClientToken Entity, string Plaintext) NewToken(
        Guid applicationId,
        Guid accountId,
        Guid deviceId,
        Guid profileId,
        Guid familyId,
        string kind,
        string scopes,
        long accountVersion,
        long profileVersion,
        long applicationVersion,
        int generation,
        TimeSpan lifetime,
        DateTimeOffset now,
        bool lanOnly,
        bool reader = false)
    {
        // A device approved by a no-password account may only be used from the home network; the Dashboard's public
        // edge recognises this prefix and refuses such a token from anywhere else (issue 1152).
        var plaintext = (lanOnly ? ClientIngress.LanOnlyTokenPrefix : string.Empty) + RandomToken(reader ? 18 : 32);
        return (new ClientToken
        {
            Id = Guid.NewGuid(),
            ApplicationId = applicationId,
            AccountId = accountId,
            DeviceId = deviceId,
            ProfileId = profileId,
            TokenFamilyId = familyId,
            Kind = kind,
            TokenHash = !reader ? Hash(plaintext) : scopes == ClientApiScopes.LibraryRead
                ? Hash(ReaderPrefix + plaintext)
                : Hash(SyncPrefix + ReaderSyncKey(plaintext)),
            Scopes = scopes,
            AccountAuthorizationVersion = accountVersion,
            GrantAuthorizationVersion = profileVersion, // the profile's version (the column keeps its earlier name)
            ApplicationAuthorizationVersion = applicationVersion,
            Generation = generation,
            CreatedAt = now,
            ExpiresAt = now.Add(lifetime),
        }, plaintext);
    }

    private async Task<ClientAccessIdentity?> ValidateBindingAsync(ClientToken token, ClientDevice device, CancellationToken ct)
    {
        if (token.ApplicationId != device.ApplicationId || token.AccountId != device.AccountId || token.ProfileId != device.ProfileId)
        {
            return null;
        }

        var account = await accounts.GetByIdAsync(token.AccountId, ct).ConfigureAwait(false);
        // The profile must still be in the household of the user the app was paired for, and its version must be the one the token was
        // made for (a change to that profile's access ends the token).
        var profile = await accounts.GetActiveProfileAccessAsync(token.AccountId, token.ProfileId, ct).ConfigureAwait(false);
        var application = await applications.GetApplicationAsync(token.ApplicationId, ct).ConfigureAwait(false);
        if (account?.IsEnabled != true || profile is null || application?.IsEnabled != true)
        {
            return null;
        }

        var boundApplication = await applications.GetApplicationByClientIdAsync(device.ClientId, ct).ConfigureAwait(false);
        if (boundApplication?.Id != application.Id || boundApplication.ApplicationType != ApplicationType.UserClient)
        {
            return null;
        }

        if (account.AuthorizationVersion != token.AccountAuthorizationVersion || profile.AuthorizationVersion != token.GrantAuthorizationVersion || application.AuthorizationVersion != token.ApplicationAuthorizationVersion)
        {
            return null;
        }

        if (!await HasEffectivePermissionsAsync(application, SplitScopes(token.Scopes), ct).ConfigureAwait(false))
        {
            return null;
        }

        return new(token, device, account, profile, application);
    }

    private async Task<bool> HasEffectivePermissionsAsync(
        MediaEngine.Domain.Entities.Application application,
        IEnumerable<string> scopes,
        CancellationToken ct)
    {
        var grants = application.IsAdministrator
            ? null
            : await applications.GetApplicationPermissionsAsync(application.Id, ct).ConfigureAwait(false);
        foreach (var scope in scopes)
        {
            var permission = new ApplicationPermissionId(scope);
            if (!permissions.TryGet(permission, out var definition) || !definition.IsAvailable ||
                !definition.ApplicationTypes.Contains(application.ApplicationType) ||
                (!application.IsAdministrator && !grants!.Contains(permission)))
            {
                return false;
            }
        }
        return true;
    }

    public static IReadOnlyList<string> SplitScopes(string value) =>
        value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IReadOnlyList<string> NormalizeScopes(IEnumerable<string> scopes, bool useDefaultsWhenEmpty = false)
    {
        var supplied = scopes
            .Where(scope => !string.IsNullOrWhiteSpace(scope))
            .Select(scope => scope.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var unknown = supplied.Where(scope => !ClientApiScopes.Consumer.Contains(scope, StringComparer.Ordinal)).ToArray();
        if (unknown.Length > 0)
        {
            throw new ArgumentException($"Unsupported scope: {string.Join(", ", unknown)}.");
        }

        var requested = supplied
            .Order(StringComparer.Ordinal)
            .ToArray();
        return requested.Length == 0 && useDefaultsWhenEmpty ? ClientApiScopes.Default : requested;
    }

    private static string JoinScopes(IEnumerable<string> scopes) => string.Join(' ', scopes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    private static ClientCapabilitiesDto NormalizeCapabilities(ClientCapabilitiesDto source) => ClientCapabilitiesNormalizer.Normalize(source);

    private static string NormalizeDeviceClass(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant();
        return normalized is not null && ValidDeviceClasses.Contains(normalized) ? normalized : "television";
    }

    private static string NormalizeUserCode(string value) =>
        new(value.Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    private static string RequiredText(string value, string name, int maximum)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, name);
        return Text(value, maximum, string.Empty);
    }

    private static string Text(string? value, int maximum, string fallback)
    {
        var normalized = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        return normalized.Length <= maximum ? normalized : normalized[..maximum];
    }

    private static string RandomUserCode()
    {
        Span<char> characters = stackalloc char[8];
        for (var i = 0; i < characters.Length; i++)
        {
            characters[i] = UserCodeAlphabet[RandomNumberGenerator.GetInt32(UserCodeAlphabet.Length)];
        }
        return $"{new string(characters[..4])}-{new string(characters[4..])}";
    }

    private static string RandomToken(int bytes) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Hash(string plaintext) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(plaintext)));
}
