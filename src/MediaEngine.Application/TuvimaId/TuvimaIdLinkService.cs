using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Domain.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.TuvimaId;

/// <summary>The Library details sent to Tuvima ID when registering the server (contract 3.2).</summary>
public sealed record TuvimaIdLinkOptions(string AppVersion);

/// <summary>What a key rotation did (contract 3.4).</summary>
public enum TuvimaIdKeyRotationOutcome
{
    /// <summary>Tuvima ID answered 204 and the new key is now the server's key.</summary>
    Rotated = 0,

    ComingSoon,
    NotLinked,
    NeedsLinkAgain,
    UnlinkedByTuvimaId,

    /// <summary>Tuvima ID refused the server's assertion and this computer's clock is far from its clock. Nothing was changed.</summary>
    ClockOff,

    /// <summary>Tuvima ID did not accept the new key. The old key is still the server's key.</summary>
    Rejected,

    /// <summary>Tuvima ID could not be reached. The old key is still the server's key.</summary>
    Unreachable,
}

public sealed class TuvimaIdLinkService(
    IHttpClientFactory httpClients,
    TuvimaIdConfigurationProvider configuration,
    ITuvimaIdDiscovery discovery,
    TuvimaIdLocalLink store,
    ITuvimaIdServerKeys keys,
    ITuvimaIdLinkRepository links,
    TuvimaIdServerClient serverClient,
    ITuvimaIdReturnAddressService returnAddresses,
    TuvimaIdLinkOptions options,
    TimeProvider clock,
    ILogger<TuvimaIdLinkService> logger) : ITuvimaIdLinkService
{
    private const int MaxNameLength = 60;
    private const int MaxVersionLength = 32;
    private const int MaxFieldLength = 512;
    private const string DeviceGrant = "urn:ietf:params:oauth:grant-type:device_code";
    private static readonly TimeSpan LinkTokenLife = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private PendingLink? _pending;

    private sealed class PendingLink
    {
        public required string DeviceCode { get; init; }
        public required string ServerName { get; init; }
        public required DateTimeOffset ExpiresAt { get; init; }
        public required string ClientId { get; init; }
        public int IntervalSeconds { get; set; }
        public DateTimeOffset NextPollAt { get; set; }
        public string? LinkToken { get; set; }
        public DateTimeOffset LinkTokenExpiresAt { get; set; }

        /// <summary>A registration went out and no clear answer came back, so Tuvima ID may have registered the server already.</summary>
        public bool RegistrationUnsure { get; set; }
    }

    public async Task<TuvimaIdStatusResponse> GetStatusAsync(CancellationToken ct = default)
    {
        if (!configuration.Current.IsEnabled)
        {
            return new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.ComingSoon, Message = "Tuvima ID is coming soon." };
        }

        using var local = await store.ReadAsync(ct).ConfigureAwait(false);
        if (local.Record is { IsLinked: true } record)
        {
            if (local.Key is null)
            {
                return new TuvimaIdStatusResponse
                {
                    State = TuvimaIdLinkStates.NeedsLinkAgain,
                    ServerName = record.ServerName,
                    LinkedAt = record.LinkedAt,
                    HasKey = false,
                    Message = "This server needs to be linked again.",
                };
            }

            return new TuvimaIdStatusResponse
            {
                State = TuvimaIdLinkStates.Linked,
                ServerName = record.ServerName,
                LinkedAt = record.LinkedAt,
                HasKey = true,
                Message = store.ClockOffBy is not null
                    ? "This computer's clock is off, so Tuvima ID can't check this server. Fix the date and time on this computer, then try again."
                    : null,
            };
        }

        var pending = _pending;
        if (pending is not null && clock.GetUtcNow() < pending.ExpiresAt)
        {
            return new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.Linking };
        }

        return new TuvimaIdStatusResponse
        {
            State = TuvimaIdLinkStates.NotLinked,
            Message = local.Record?.DroppedByTuvimaIdAt is not null ? "Unlinked from Tuvima ID." : null,
        };
    }

    public async Task<TuvimaIdStartLinkResponse> StartLinkAsync(string? serverName, CancellationToken ct = default)
    {
        var settings = configuration.Current;
        if (!settings.IsEnabled)
        {
            return StartFailure(TuvimaIdStartOutcomes.ComingSoon, "Tuvima ID is coming soon.");
        }

        var name = (serverName ?? string.Empty).Trim();
        if (name.Length is 0 or > MaxNameLength || name.Any(char.IsControl))
        {
            return StartFailure(TuvimaIdStartOutcomes.BadName, $"The server name must be 1 to {MaxNameLength} characters.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using (var local = await store.ReadAsync(ct).ConfigureAwait(false))
            {
                if (local.Record is { IsLinked: true })
                {
                    if (local.Key is not null)
                    {
                        return StartFailure(TuvimaIdStartOutcomes.AlreadyLinked, "This server is already linked to Tuvima ID.");
                    }

                    // A link whose key is gone cannot be used for anything; it is dropped here so a new link can start.
                    await store.ClearAsync(ct).ConfigureAwait(false);
                }
                else if (local.Record?.DroppedByTuvimaIdAt is not null)
                {
                    // Tuvima ID let go of this server earlier; linking again starts clean, with a fresh installation id and key.
                    await store.ClearAsync(ct).ConfigureAwait(false);
                }
            }

            var found = await discovery.GetAsync(ct).ConfigureAwait(false);
            if (found.Endpoints is not { } endpoints)
            {
                return StartFailure(TuvimaIdStartOutcomes.Unreachable, "Tuvima ID can't be reached right now. Your Library sign-in still works.");
            }

            // The installation id and the key are made now, the first time linking starts, and never before.
            await links.EnsureInstallationAsync(NewInstallationId(), clock.GetUtcNow(), ct).ConfigureAwait(false);
            (await keys.GetOrCreateAsync(ct).ConfigureAwait(false)).Dispose();

            var answer = await PostFormAsync(
                endpoints.DeviceAuthorization,
                new Dictionary<string, string> { ["client_id"] = settings.ClientId, ["scope"] = "servers:link" },
                bearer: null,
                ct).ConfigureAwait(false);
            if (answer.Outcome != TuvimaIdCallOutcome.Completed || answer.StatusCode != 200)
            {
                logger.LogWarning("Tuvima ID did not start a device code ({Status}).", answer.StatusCode);
                return StartFailure(TuvimaIdStartOutcomes.Unreachable, "Tuvima ID can't be reached right now. Your Library sign-in still works.");
            }

            var deviceCode = TuvimaIdJson.String(answer.Body, "device_code");
            var userCode = TuvimaIdJson.String(answer.Body, "user_code");
            var verification = TuvimaIdJson.String(answer.Body, "verification_uri");
            var complete = TuvimaIdJson.String(answer.Body, "verification_uri_complete") ?? verification;
            if (string.IsNullOrEmpty(deviceCode) || string.IsNullOrEmpty(userCode) || userCode.Length > 64
                || !IsBrowserAddress(verification, endpoints.Issuer) || !IsBrowserAddress(complete, endpoints.Issuer))
            {
                logger.LogWarning("Tuvima ID's device code answer could not be used.");
                return StartFailure(TuvimaIdStartOutcomes.Unreachable, "Tuvima ID sent an answer Library could not use. Try again in a moment.");
            }

            var expiresIn = Math.Clamp(TuvimaIdJson.Int(answer.Body, "expires_in") ?? 600, 30, 1800);
            var interval = Math.Clamp(TuvimaIdJson.Int(answer.Body, "interval") ?? 5, 1, 60);
            var now = clock.GetUtcNow();
            _pending = new PendingLink
            {
                DeviceCode = deviceCode,
                ServerName = name,
                ClientId = settings.ClientId,
                ExpiresAt = now.AddSeconds(expiresIn),
                IntervalSeconds = interval,
                NextPollAt = now.AddSeconds(interval),
            };
            store.ClearClockNotice();
            return new TuvimaIdStartLinkResponse
            {
                Outcome = TuvimaIdStartOutcomes.Started,
                UserCode = userCode,
                VerificationUri = verification,
                VerificationUriComplete = complete,
                ExpiresAt = _pending.ExpiresAt,
                IntervalSeconds = interval,
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TuvimaIdLinkPollResponse> PollLinkAsync(CancellationToken ct = default)
    {
        var settings = configuration.Current;
        if (!settings.IsEnabled)
        {
            return Poll(TuvimaIdPollOutcomes.ComingSoon, "Tuvima ID is coming soon.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_pending is not { } pending)
            {
                return Poll(TuvimaIdPollOutcomes.NotStarted, "Linking has not been started.");
            }

            var now = clock.GetUtcNow();
            if (now >= pending.ExpiresAt && pending.LinkToken is null)
            {
                _pending = null;
                return Poll(TuvimaIdPollOutcomes.Expired, "That code ran out. Start again to get a new one.");
            }

            if (now < pending.NextPollAt)
            {
                return Poll(TuvimaIdPollOutcomes.Pending, null);
            }

            var found = await discovery.GetAsync(ct).ConfigureAwait(false);
            if (found.Endpoints is not { } endpoints)
            {
                pending.NextPollAt = now.AddSeconds(pending.IntervalSeconds);
                return Poll(TuvimaIdPollOutcomes.Unreachable, "Tuvima ID can't be reached right now. Linking will keep trying while the code lasts.");
            }

            if (pending.LinkToken is null)
            {
                var step = await AskForLinkTokenAsync(pending, endpoints, now, ct).ConfigureAwait(false);
                if (step is not null)
                {
                    return step;
                }
            }

            if (now >= pending.LinkTokenExpiresAt)
            {
                _pending = null;
                return Poll(TuvimaIdPollOutcomes.Unauthorized, "The approval ran out. Start again to get a new code.");
            }

            return await RegisterAsync(pending, endpoints, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Polls the token endpoint once (RFC 8628). Returns the answer to give, or null when a linking token was obtained.</summary>
    private async Task<TuvimaIdLinkPollResponse?> AskForLinkTokenAsync(PendingLink pending, TuvimaIdEndpoints endpoints, DateTimeOffset now, CancellationToken ct)
    {
        var answer = await PostFormAsync(
            endpoints.Token,
            new Dictionary<string, string> { ["grant_type"] = DeviceGrant, ["device_code"] = pending.DeviceCode, ["client_id"] = pending.ClientId },
            bearer: null,
            ct).ConfigureAwait(false);

        pending.NextPollAt = now.AddSeconds(pending.IntervalSeconds);
        if (answer.Outcome != TuvimaIdCallOutcome.Completed)
        {
            return Poll(TuvimaIdPollOutcomes.Unreachable, "Tuvima ID can't be reached right now. Linking will keep trying while the code lasts.");
        }

        if (answer.StatusCode == 200 && TuvimaIdJson.String(answer.Body, "access_token") is { Length: > 0 } linkToken)
        {
            pending.LinkToken = linkToken;
            var life = TuvimaIdJson.Int(answer.Body, "expires_in") is { } given and > 0 ? TimeSpan.FromSeconds(Math.Min(given, (int)LinkTokenLife.TotalSeconds)) : LinkTokenLife;
            pending.LinkTokenExpiresAt = now + life;
            return null;
        }

        switch (answer.ErrorCode)
        {
            case "authorization_pending":
                return Poll(TuvimaIdPollOutcomes.Pending, null);
            case "slow_down":
                pending.IntervalSeconds = Math.Min(pending.IntervalSeconds + 5, 120);
                pending.NextPollAt = now.AddSeconds(pending.IntervalSeconds);
                return Poll(TuvimaIdPollOutcomes.Pending, null);
            case "access_denied":
                _pending = null;
                return Poll(TuvimaIdPollOutcomes.Denied, "The link request was declined on Tuvima ID.");
            case "expired_token":
                _pending = null;
                return Poll(TuvimaIdPollOutcomes.Expired, "That code ran out. Start again to get a new one.");
            default:
                logger.LogWarning("Tuvima ID answered the link code check with an unexpected status ({Status}).", answer.StatusCode);
                _pending = null;
                return Poll(TuvimaIdPollOutcomes.Unreachable, "Tuvima ID sent an answer Library could not use. Start again in a moment.");
        }
    }

    private async Task<TuvimaIdLinkPollResponse> RegisterAsync(PendingLink pending, TuvimaIdEndpoints endpoints, CancellationToken ct)
    {
        using var key = await keys.LoadAsync(ct).ConfigureAwait(false);
        if (key is null)
        {
            _pending = null;
            return Poll(TuvimaIdPollOutcomes.Rejected, "This server's key is missing. Start linking again.");
        }

        var version = options.AppVersion.Length > MaxVersionLength ? options.AppVersion[..MaxVersionLength] : options.AppVersion;
        var body = new JsonObject
        {
            ["name"] = pending.ServerName,
            ["appVersion"] = version,
            ["publicKey"] = TuvimaIdJose.PublicJwk(key),
            ["showOwnerName"] = configuration.Current.ShowOwnerName,
        };
        // The server's own home-network return addresses go in with the registration (contract 3.2, spec A6); with none known the field is left out.
        if (returnAddresses.AddressesForRegistration() is { Count: > 0 } addresses)
        {
            body["redirectUris"] = new JsonArray(addresses.Select(address => (JsonNode?)JsonValue.Create(address)).ToArray());
        }

        var answer = await PostJsonAsync(new Uri(endpoints.ServersApi.AbsoluteUri.TrimEnd('/'), UriKind.Absolute), body, pending.LinkToken!, ct).ConfigureAwait(false);
        pending.NextPollAt = clock.GetUtcNow().AddSeconds(pending.IntervalSeconds);
        if (answer.Outcome != TuvimaIdCallOutcome.Completed || answer.StatusCode >= 500)
        {
            // The linking token is kept (it lives five minutes), so the next check tries the registration again. The first try may still have
            // reached Tuvima ID (its 201 lost on the way), which a later "unauthorized" would then be the sign of.
            pending.RegistrationUnsure = true;
            return Poll(TuvimaIdPollOutcomes.Unreachable, "Tuvima ID can't be reached right now. Linking will keep trying for a few minutes.");
        }

        if (answer.StatusCode == 201)
        {
            return await SaveRegistrationAsync(pending, answer, key, ct).ConfigureAwait(false);
        }

        _pending = null;
        var unsure = pending.RegistrationUnsure;
        switch (answer.StatusCode, answer.ErrorCode)
        {
            case (402, "plan_required"):
                return new TuvimaIdLinkPollResponse
                {
                    Outcome = TuvimaIdPollOutcomes.PlanRequired,
                    SubscribeUrl = SafeAddress(TuvimaIdJson.String(answer.Body, "subscribeUrl"), endpoints.Issuer),
                    Message = "Linking needs a plan on Tuvima ID.",
                };
            case (409, "server_limit"):
                return new TuvimaIdLinkPollResponse
                {
                    Outcome = TuvimaIdPollOutcomes.ServerLimit,
                    ServerLimit = TuvimaIdJson.Int(answer.Body, "limit"),
                    Message = "Your Tuvima ID already has the most servers its plan allows.",
                };
            case (403, "app_unavailable"):
                return Poll(TuvimaIdPollOutcomes.AppUnavailable, "Sign in with Tuvima ID isn't available for Library yet.");
            case (401, "unauthorized") when unsure:
                // An earlier try may have registered the server although its answer never arrived; the approval can be used only once.
                return Poll(
                    TuvimaIdPollOutcomes.Unauthorized,
                    "The approval was already used, and Library did not hear back. Open \"Your servers\" on Tuvima ID, remove any leftover entry for this server, then start linking again.");
            case (401, "unauthorized"):
                return Poll(TuvimaIdPollOutcomes.Unauthorized, "The approval ran out. Start again to get a new code.");
            case (400, "bad_key" or "bad_name" or "bad_redirect" or "bad_request"):
                logger.LogWarning("Tuvima ID refused the server registration ({Code}).", answer.ErrorCode);
                return Poll(TuvimaIdPollOutcomes.Rejected, "Tuvima ID did not accept this server's details. Start again.");
            default:
                logger.LogWarning("Tuvima ID answered the server registration with an unexpected status ({Status}).", answer.StatusCode);
                return Poll(TuvimaIdPollOutcomes.Rejected, "Tuvima ID sent an answer Library could not use. Start again in a moment.");
        }
    }

    private async Task<TuvimaIdLinkPollResponse> SaveRegistrationAsync(PendingLink pending, TuvimaIdCallResult answer, ECDsa key, CancellationToken ct)
    {
        var serverId = TuvimaIdJson.String(answer.Body, "serverId");
        var clientId = TuvimaIdJson.String(answer.Body, "clientId");
        if (string.IsNullOrWhiteSpace(serverId) || string.IsNullOrWhiteSpace(clientId) || serverId.Length > MaxFieldLength || clientId.Length > MaxFieldLength)
        {
            _pending = null;
            logger.LogWarning("Tuvima ID's registration answer had no usable server or client id.");
            return Poll(TuvimaIdPollOutcomes.Rejected, "Tuvima ID sent an answer Library could not use. Start again.");
        }

        string? hostname = null;
        if (TuvimaIdJson.Property(answer.Body, "address", out var address)
            && address.ValueKind == JsonValueKind.Object
            && address.TryGetProperty("hostname", out var host)
            && host.ValueKind == JsonValueKind.String
            && host.GetString() is { Length: > 0 and <= 253 } hostText)
        {
            hostname = hostText;
        }

        var proof = TuvimaIdJson.String(answer.Body, "planProof");
        if (proof is { Length: > 8192 })
        {
            proof = null;
        }

        // One write: the installation record (if it is somehow gone) and the link are saved together, never one without the other.
        await links.SaveLinkAsync(
            new TuvimaIdLinkDetails(serverId, clientId, pending.ServerName, hostname, proof, TuvimaIdJose.Thumbprint(key), clock.GetUtcNow(), NewInstallationId()),
            ct).ConfigureAwait(false);
        _pending = null;
        logger.LogInformation("This server is now linked to Tuvima ID.");
        return Poll(TuvimaIdPollOutcomes.Linked, null);
    }

    public async Task<TuvimaIdUnlinkResponse> UnlinkAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _pending = null;
            using var local = await store.ReadAsync(ct).ConfigureAwait(false);
            if (local.Record is not { IsLinked: true })
            {
                // Linking may have been started and never finished (the unused key and installation id go too), or Tuvima ID let go of the
                // server earlier (the kept key goes now that the owner unlinks).
                if (local.Record is not null)
                {
                    await store.ClearAsync(ct).ConfigureAwait(false);
                    if (local.Record.DroppedByTuvimaIdAt is not null)
                    {
                        return new TuvimaIdUnlinkResponse { Outcome = TuvimaIdUnlinkOutcomes.Unlinked };
                    }
                }

                return new TuvimaIdUnlinkResponse { Outcome = TuvimaIdUnlinkOutcomes.NotLinked };
            }

            if (local.Key is null)
            {
                // Without its key this server cannot speak for itself on Tuvima ID. Only the local link is removed; the old entry is removed on Tuvima ID's own page.
                await store.ClearAsync(ct).ConfigureAwait(false);
                return new TuvimaIdUnlinkResponse { Outcome = TuvimaIdUnlinkOutcomes.Unlinked };
            }

            var call = await serverClient.DeleteAsync("me", ct).ConfigureAwait(false);
            switch (call.Outcome)
            {
                case TuvimaIdCallOutcome.UnlinkedByTuvimaId:
                    // Tuvima ID had let go already; the owner asked to unlink, so the kept key and record go now.
                    await store.ClearAsync(ct).ConfigureAwait(false);
                    return new TuvimaIdUnlinkResponse { Outcome = TuvimaIdUnlinkOutcomes.Unlinked };
                case TuvimaIdCallOutcome.ClockOff:
                    return new TuvimaIdUnlinkResponse
                    {
                        Outcome = TuvimaIdUnlinkOutcomes.Unreachable,
                        Message = "This computer's clock is off, so Tuvima ID can't be asked. Fix the date and time on this computer, then try again.",
                    };
                case TuvimaIdCallOutcome.Completed when call.Succeeded || call.StatusCode == 404:
                    await store.ClearAsync(ct).ConfigureAwait(false);
                    return new TuvimaIdUnlinkResponse { Outcome = TuvimaIdUnlinkOutcomes.Unlinked };
                default:
                    return new TuvimaIdUnlinkResponse
                    {
                        Outcome = TuvimaIdUnlinkOutcomes.Unreachable,
                        Message = "Tuvima ID can't be reached right now, so nothing was changed. Try again in a moment.",
                    };
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TuvimaIdKeyRotationOutcome> RotateKeyAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var next = TuvimaIdJose.NewKey();
            var call = await serverClient.RotateKeyAsync(next, ct).ConfigureAwait(false);

            return call.Outcome switch
            {
                TuvimaIdCallOutcome.ComingSoon => TuvimaIdKeyRotationOutcome.ComingSoon,
                TuvimaIdCallOutcome.NotLinked => TuvimaIdKeyRotationOutcome.NotLinked,
                TuvimaIdCallOutcome.NeedsLinkAgain => TuvimaIdKeyRotationOutcome.NeedsLinkAgain,
                TuvimaIdCallOutcome.UnlinkedByTuvimaId => TuvimaIdKeyRotationOutcome.UnlinkedByTuvimaId,
                TuvimaIdCallOutcome.ClockOff => TuvimaIdKeyRotationOutcome.ClockOff,
                TuvimaIdCallOutcome.Unreachable => TuvimaIdKeyRotationOutcome.Unreachable,
                _ when call.StatusCode == 204 => TuvimaIdKeyRotationOutcome.Rotated,
                _ when call.StatusCode >= 500 => TuvimaIdKeyRotationOutcome.Unreachable,
                _ => TuvimaIdKeyRotationOutcome.Rejected,
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task TreatAsUnlinkedAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _pending = null;
            await store.MarkDroppedByTuvimaIdAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<TuvimaIdCallResult> PostFormAsync(Uri target, IReadOnlyDictionary<string, string> form, string? bearer, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, target) { Content = new FormUrlEncodedContent(form) };
        return await SendAsync(request, bearer, ct).ConfigureAwait(false);
    }

    private async Task<TuvimaIdCallResult> PostJsonAsync(Uri target, JsonObject body, string bearer, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, target)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        return await SendAsync(request, bearer, ct).ConfigureAwait(false);
    }

    private async Task<TuvimaIdCallResult> SendAsync(HttpRequestMessage request, string? bearer, CancellationToken ct)
    {
        try
        {
            if (bearer is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            }

            var client = httpClients.CreateClient(TuvimaIdHttp.ClientName);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.Completed, (int)response.StatusCode, string.IsNullOrEmpty(text) ? null : text);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("A call to Tuvima ID failed ({Reason}).", ex.HttpRequestError);
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.Unreachable);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("A call to Tuvima ID timed out.");
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.Unreachable);
        }
    }

    private static string NewInstallationId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    private static TuvimaIdStartLinkResponse StartFailure(string outcome, string message) => new() { Outcome = outcome, Message = message };

    private static TuvimaIdLinkPollResponse Poll(string outcome, string? message) => new() { Outcome = outcome, Message = message };

    /// <summary>
    /// An address the owner's browser will be sent to or shown: https on Tuvima ID's own host (http only when Tuvima ID itself is on this computer).
    /// Anything else is dropped, so a wrong or hijacked answer cannot send the owner to another site.
    /// </summary>
    private static string? SafeAddress(string? text, Uri issuer) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && string.IsNullOrEmpty(uri.UserInfo)
        && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback && issuer.IsLoopback))
        && uri.Host.Equals(issuer.Host, StringComparison.OrdinalIgnoreCase)
            ? uri.AbsoluteUri
            : null;

    private static bool IsBrowserAddress(string? text, Uri issuer) => SafeAddress(text, issuer) is not null;
}
