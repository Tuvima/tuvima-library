using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Backups;
using MediaEngine.Contracts.Playback;
using MediaEngine.Contracts.Profiles;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Web.Services.Configuration;

namespace MediaEngine.Web.Services.Integration;

/// <summary>The result of a sign-in style call: the new session, or the Engine's status and (for some refusals) its plain-language reason.</summary>
/// <param name="TwoStepToken">Set (with no session) when the password was right but the account also needs a code from its authenticator app.</param>
public sealed record DashboardSessionAttempt(AuthSessionResponse? Session, HttpStatusCode Status, string? Detail, string? TwoStepToken = null);

/// <summary>The result of asking the Engine for a live-updates token: the token, or the status and how long the Engine asked us to wait.</summary>
public sealed record IntercomTokenAttempt(IntercomTokenResponse? Token, HttpStatusCode Status, TimeSpan? RetryAfter);

/// <summary>The answer to turning a verified Tuvima ID ticket into a session: the session, or (for the refusals that have words for the person) the Engine's plain sentence.</summary>
public sealed record TuvimaIdSessionAttempt(AuthSessionResponse? Session, string? RefusalMessage);

public sealed partial class DashboardIdentityClient(
    IHttpClientFactory clients,
    IHttpContextAccessor? contextAccessor = null,
    ILogger<DashboardIdentityClient>? logger = null,
    IngressClassifier? ingress = null,
    OpenScreenRegistry? openScreens = null,
    SignInAttemptLimiter? signInLimiter = null,
    SessionValidationCache? validationCache = null,
    DashboardServiceCredentialProvider? serviceCredential = null)
{
    private readonly object _initialAuthorityGate = new();
    private Task<DashboardAuthorityResponse?>? _initialAuthorityTask;
    private DashboardSessionAccessor? _initialAuthoritySession;
    private DashboardSessionSnapshot? _initialAuthoritySnapshot;
    private HttpClient Client => clients.CreateClient("EngineIdentity");

    public async Task<AuthBootstrapStatusResponse?> GetBootstrapStatusAsync(CancellationToken ct = default) =>
        await GetAsync<AuthBootstrapStatusResponse>("/auth/bootstrap/status", ct).ConfigureAwait(false);

    /// <summary>
    /// Asks the Engine which sign-in methods work for this visitor, from where they are. One call per page load,
    /// nothing cached. Null means the Engine could not answer.
    /// </summary>
    public async Task<SignInMethodsResponse?> GetSignInMethodsAsync(CancellationToken ct = default)
    {
        var (clientIngress, isHttps) = GetOriginalClientContext();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/auth/sign-in-methods?https={(isHttps ? "true" : "false")}");
            request.Headers.TryAddWithoutValidation(ClientIngressValues.ValidateHeader, clientIngress);
            using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<SignInMethodsResponse>(cancellationToken: ct).ConfigureAwait(false)
                : null;
        }
        catch (HttpRequestException exception)
        {
            logger?.LogWarning(exception, "Dashboard sign-in methods request could not reach the Engine");
            return null;
        }
        catch (OperationCanceledException exception) when (!ct.IsCancellationRequested)
        {
            logger?.LogWarning(exception, "Dashboard sign-in methods request timed out");
            return null;
        }
        catch (JsonException exception)
        {
            logger?.LogWarning(exception, "Dashboard sign-in methods response was malformed");
            return null;
        }
        catch (NotSupportedException exception)
        {
            logger?.LogWarning(exception, "Dashboard sign-in methods response had an unsupported content type");
            return null;
        }
    }

    public async Task<AuthSessionResponse?> LoginAsync(LocalLoginRequest request, CancellationToken ct = default)
    {
        using var response = await Client.PostAsJsonAsync("/auth/login", request, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<AuthSessionResponse>(cancellationToken: ct).ConfigureAwait(false)
            : null;
    }

    /// <summary>
    /// The name of the account that can continue without a password on this computer, or null. Only asked of a visitor on
    /// this computer who is not behind a tunnel or proxy; everyone else is never told the account exists.
    /// </summary>
    public async Task<string?> GetThisComputerAccountNameAsync(CancellationToken ct = default)
    {
        using var request = ThisComputerRequest(HttpMethod.Get);
        if (request is null)
        {
            return null;
        }

        try
        {
            using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? (await response.Content.ReadFromJsonAsync<ThisComputerAccountResponse>(cancellationToken: ct).ConfigureAwait(false))?.DisplayName
                : null;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or NotSupportedException
            || (exception is OperationCanceledException && !ct.IsCancellationRequested))
        {
            logger?.LogWarning(exception, "Dashboard this-computer account check could not reach the Engine");
            return null;
        }
    }

    /// <summary>Signs in the this-computer account without a password. Null when it is not offered from here.</summary>
    public async Task<AuthSessionResponse?> SignInThisComputerAsync(ThisComputerSignInRequest body, CancellationToken ct = default)
    {
        using var request = ThisComputerRequest(HttpMethod.Post);
        if (request is null)
        {
            return null;
        }

        request.Content = JsonContent.Create(body);
        try
        {
            using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<AuthSessionResponse>(cancellationToken: ct).ConfigureAwait(false)
                : null;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or NotSupportedException
            || (exception is OperationCanceledException && !ct.IsCancellationRequested))
        {
            logger?.LogWarning(exception, "Dashboard this-computer sign-in could not reach the Engine");
            return null;
        }
    }

    // Built only for a visitor on this computer; the Engine also needs to know when a proxy or tunnel may be relaying them.
    private HttpRequestMessage? ThisComputerRequest(HttpMethod method)
    {
        var context = contextAccessor?.HttpContext;
        // The computer that runs Tuvima and devices on the home network; anything else (Remote) signs in with a password.
        // The address alone decides whether to ask; a forwarded visitor is still asked, flagged, so the Engine refuses it.
        var place = context is not null && ingress is not null ? ingress.Classify(context).ToWireValue() : ClientIngressValues.Remote;
        if (context is null || IngressClassifierExtensions.FromWireValue(place) is not (IngressKind.ThisComputer or IngressKind.HomeNetwork))
        {
            return null;
        }

        var request = new HttpRequestMessage(method, "/auth/this-computer");
        request.Headers.TryAddWithoutValidation(ClientIngressValues.ValidateHeader, place);
        if (context.WasForwarded())
        {
            request.Headers.TryAddWithoutValidation(ClientIngressValues.ForwardedHeader, "true");
        }

        return request;
    }

    public async Task<SessionValidationResponse?> ValidateAsync(string sessionToken, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/session/validate");
        request.Headers.TryAddWithoutValidation(DashboardEngineAuthenticationHandler.SessionHeader, sessionToken);
        request.Headers.TryAddWithoutValidation(ClientIngressValues.ValidateHeader, CurrentIngress(contextAccessor?.HttpContext));
        using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
        return response.StatusCode == HttpStatusCode.Unauthorized || !response.IsSuccessStatusCode
            ? null
            : await response.Content.ReadFromJsonAsync<SessionValidationResponse>(cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task<DashboardAuthorityResponse?> RevalidateAuthorityAsync(
        DashboardSessionAccessor session,
        CancellationToken ct = default) =>
        (await RevalidateAuthorityDetailedAsync(session, ct).ConfigureAwait(false)).Authority;

    /// <summary>
    /// The one Engine check for an open screen: refreshes what the person may do and says whether the sign-in
    /// itself still stands. The sign-in check on <see cref="SessionRevalidatingAuthenticationStateProvider"/> uses this
    /// so each open screen costs at most one Engine call a minute.
    /// </summary>
    public async Task<AuthorityRevalidation> RevalidateAuthorityDetailedAsync(
        DashboardSessionAccessor session,
        CancellationToken ct = default)
    {
        var refresh = session.SnapshotForRefresh();
        if (string.IsNullOrWhiteSpace(refresh.Snapshot.SessionToken))
        {
            return new(null, SessionCheckStatus.NoSession);
        }

        var result = await ValidateDetailedAsync(
            refresh.Snapshot.SessionToken, session.LastIngress ?? CurrentIngress(contextAccessor?.HttpContext), ct).ConfigureAwait(false);
        if (result.Invalid)
        {
            session.ClearIfCurrent(refresh);
            return new(null, SessionCheckStatus.Revoked);
        }
        if (result.WrongPlace)
        {
            // A home session seen from outside: drop any stale capabilities but keep the sign-in cookie.
            session.ClearAuthorityIfCurrent(refresh);
            return new(null, SessionCheckStatus.WrongPlace);
        }
        if (result.Unusable)
        {
            session.ClearAuthorityIfCurrent(refresh);
            return new(null, SessionCheckStatus.Unknown);
        }
        var validated = result.Response;
        if (validated is null)
        {
            return new(null, SessionCheckStatus.Unknown);
        }

        if (!session.TrySet(refresh, validated.AccountId, validated.ActiveProfileId, validated.SessionId, validated.Authority))
        {
            return new(null, SessionCheckStatus.Unknown);
        }

        return new(validated.Authority, SessionCheckStatus.Valid);
    }

    /// <summary>Coalesces the first circuit validation used by layout and page initialization.</summary>
    public Task<DashboardAuthorityResponse?> EnsureInitialAuthorityAsync(
        DashboardSessionAccessor session, CancellationToken ct = default)
    {
        var snapshot = session.CurrentSnapshot();
        lock (_initialAuthorityGate)
        {
            if (_initialAuthorityTask is not null
                && ReferenceEquals(_initialAuthoritySession, session)
                && Equals(_initialAuthoritySnapshot, snapshot))
            {
                return _initialAuthorityTask;
            }

            var completion = new TaskCompletionSource<DashboardAuthorityResponse?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _initialAuthoritySession = session;
            _initialAuthoritySnapshot = snapshot;
            _initialAuthorityTask = completion.Task;
            _ = CompleteInitialAuthorityAsync(session, snapshot, ct, completion);
            return completion.Task;
        }
    }

    private async Task CompleteInitialAuthorityAsync(DashboardSessionAccessor session,
        DashboardSessionSnapshot snapshot, CancellationToken ct,
        TaskCompletionSource<DashboardAuthorityResponse?> completion)
    {
        try { completion.TrySetResult(await RevalidateAuthorityAsync(session, ct).ConfigureAwait(false)); }
        catch (Exception exception) { completion.TrySetException(exception); }
        finally
        {
            lock (_initialAuthorityGate)
            {
                if (ReferenceEquals(_initialAuthoritySession, session)
                    && Equals(_initialAuthoritySnapshot, snapshot)
                    && ReferenceEquals(_initialAuthorityTask, completion.Task))
                {
                    _initialAuthorityTask = null;
                    _initialAuthoritySession = null;
                    _initialAuthoritySnapshot = null;
                }
            }
        }
    }

    private static async Task<bool> IsSignInAgainHereAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct).ConfigureAwait(false);
            return body.ValueKind == JsonValueKind.Object
                && body.TryGetProperty("reason", out var reason)
                && reason.GetString() == ClientIngressValues.SignInAgainHere;
        }
        catch (JsonException) { return false; } // A plain 401 has no JSON body: the session really is invalid.
        catch (NotSupportedException) { return false; } // Same: non-JSON content type.
    }

    private async Task<(SessionValidationResponse? Response, bool Invalid, bool Unusable, bool WrongPlace)> ValidateDetailedAsync(
        string sessionToken,
        string currentIngress,
        CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/session/validate");
            request.Headers.TryAddWithoutValidation(DashboardEngineAuthenticationHandler.SessionHeader, sessionToken);
            request.Headers.TryAddWithoutValidation(ClientIngressValues.ValidateHeader, currentIngress);
            using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                // A home session used from outside is refused for this request only. It is not "invalid",
                // so the sign-in cookie is kept for when the person is back at home.
                var wrongPlace = await IsSignInAgainHereAsync(response, ct).ConfigureAwait(false);
                return (null, !wrongPlace, false, wrongPlace);
            }

            if (!response.IsSuccessStatusCode)
            {
                return (null, false, false, false);
            }

            var validation = await response.Content
                .ReadFromJsonAsync<SessionValidationResponse>(cancellationToken: ct)
                .ConfigureAwait(false);
            if (validation is null)
            {
                logger?.LogWarning("Dashboard authority validation returned an empty success response.");
                return (null, false, true, false);
            }
            return (validation, false, false, false);
        }
        catch (JsonException exception)
        {
            logger?.LogWarning(exception,
                "Dashboard authority validation returned a malformed success response.");
            return (null, false, true, false);
        }
        catch (NotSupportedException exception)
        {
            logger?.LogWarning(exception,
                "Dashboard authority validation returned an unsupported success response.");
            return (null, false, true, false);
        }
        catch (HttpRequestException) { return (null, false, false, false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, false, false, false); }
    }

    public async Task<IReadOnlyList<string>?> RecoverAsync(RecoverPasswordRequest request, CancellationToken ct = default)
    {
        using var response = await Client.PostAsJsonAsync("/auth/password/recover", request, ct).ConfigureAwait(false);
        var result = response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<RecoveryCodesResponse>(cancellationToken: ct).ConfigureAwait(false)
            : null;
        return result?.RecoveryCodes;
    }

    public async Task<AccountSelfServiceResponse?> GetAccountAsync(CancellationToken ct = default) =>
        await GetAsync<AccountSelfServiceResponse>(SelfServicePath(), ct).ConfigureAwait(false);

    public Task<AccountSelfServiceResponse?> GetSelfServiceAsync(CancellationToken ct = default) =>
        GetAsync<AccountSelfServiceResponse>(SelfServicePath(), ct);

    private string SelfServicePath()
    {
        var original = GetOriginalClientContext();
        return $"/access/self-service?originalClientIngress={Uri.EscapeDataString(original.Ingress)}&originalClientIsHttps={original.IsHttps.ToString().ToLowerInvariant()}";
    }

    /// <summary>
    /// The sign-in check for an ordinary Dashboard request. A page load makes dozens of these at once (scripts, styles,
    /// images), so requests from the same sign-in, place and Dashboard credential share one Engine call for a few seconds.
    /// Only a valid answer is kept; a refusal, an unreachable Engine or a missing Dashboard credential always goes
    /// to (or fails at) the Engine, and anything that changes a sign-in empties the shared answer first.
    /// </summary>
    public async Task<(SessionValidationResponse? Response, bool Invalid)> ValidateCookieAsync(string token, string currentIngress, CancellationToken ct = default)
    {
        if (validationCache is not null && TryGetValidationKey(token, currentIngress, out var key))
        {
            // The shared check must not die with whichever request happened to start it: it is bounded by the client's own timeout.
            return await validationCache.GetOrValidateAsync(key, async () =>
            {
                var shared = await ValidateDetailedAsync(token, currentIngress, CancellationToken.None).ConfigureAwait(false);
                return (shared.Response, shared.Invalid);
            }, ct).ConfigureAwait(false);
        }

        var result = await ValidateDetailedAsync(token, currentIngress, ct).ConfigureAwait(false);
        return (result.Response, result.Invalid);
    }

    // Fail closed: with no usable Dashboard credential nothing is answered from memory, so the call reaches the
    // credential handler, which refuses it.
    private bool TryGetValidationKey(string token, string currentIngress, out string key)
    {
        string? credential = null;
        if (serviceCredential is not null && !serviceCredential.TryGetToken(out credential))
        {
            key = string.Empty;
            return false;
        }

        key = SessionValidationCache.KeyFor(token, currentIngress, credential);
        return true;
    }

    /// <summary>"Ask for my PIN on admin pages" for a profile: a person reads their own, a server administrator any.</summary>
    public Task<ProfileAdminProtectionResponse?> GetProfileAdminProtectionAsync(Guid profileId, CancellationToken ct = default) =>
        GetAsync<ProfileAdminProtectionResponse>($"/access/profiles/{profileId:D}/admin-protection", ct);

    /// <summary>Paired phones and TVs: every device for an administrator, only your own otherwise.</summary>
    public async Task<List<ManagedClientDeviceDto>> GetManagedDevicesAsync(CancellationToken ct = default) =>
        await GetAsync<List<ManagedClientDeviceDto>>("/access/devices", ct).ConfigureAwait(false) ?? [];

    public Task<DashboardAccessMutationResult<ReaderPairingResponse>> PairReaderAsync(string deviceName,
        CancellationToken ct = default, bool koReaderProgress = false, bool enrichedEpub = false, bool koboSync = false, bool readestNotes = false, bool readestDeletions = false,
        bool koboDeletions = false, bool koboHighlights = false, bool koReaderNotes = false, bool koReaderDeletions = false) =>
        SendMutationAsync<ReaderPairingRequest, ReaderPairingResponse>(HttpMethod.Post, "/api/v1/pairing/reader",
            new ReaderPairingRequest { DeviceName = deviceName, KoReaderProgress = koReaderProgress, EnrichedEpub = enrichedEpub, KoboSync = koboSync, ReadestNotes = readestNotes, ReadestDeletions = readestDeletions, KoboDeletions = koboDeletions, KoboHighlights = koboHighlights, KoReaderNotes = koReaderNotes, KoReaderDeletions = koReaderDeletions }, ct);

    public Task<ReaderShelf?> ReaderShelfAsync(Guid device, string query, int page, CancellationToken ct = default) =>
        GetAsync<ReaderShelf>(FormattableString.Invariant(
            $"/api/v1/pairing/reader/{device:D}/shelf?q={Uri.EscapeDataString(query)}&page={page}"), ct);

    public Task<DashboardAccessMutationResult> ChangeReaderShelfAsync(Guid device, ReaderShelfChange change,
        CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Post, $"/api/v1/pairing/reader/{device:D}/shelf", change, ct);

    public Task<DashboardAccessMutationResult> RevokeManagedDeviceAsync(Guid deviceId, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Delete, $"/access/devices/{deviceId:D}", ct);

    /// <summary>Forgets what the Engine learned a device cannot play, so its next start decides from what the device reported.</summary>
    public Task<DashboardAccessMutationResult> ClearManagedDeviceLearnedLimitsAsync(Guid deviceId, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Delete, $"/access/devices/{deviceId:D}/learned-limits", ct);

    /// <summary>The Video quality and devices list for a paired device, with that device's saved values (playback-path spec D15).</summary>
    public Task<VideoPlaybackOptionsDto?> GetManagedDeviceVideoOptionsAsync(Guid deviceId, CancellationToken ct = default) =>
        GetAsync<VideoPlaybackOptionsDto>($"/access/devices/{deviceId:D}/video-options", ct);

    /// <summary>Saves one of a paired device's own rows (maximum resolution, hardware decoding, surround sound) and returns the refreshed list.</summary>
    public Task<DashboardAccessMutationResult<VideoPlaybackOptionsDto>> SetManagedDeviceVideoOptionAsync(
        Guid deviceId, string id, string value, CancellationToken ct = default) =>
        SendMutationAsync<SetVideoOptionRequest, VideoPlaybackOptionsDto>(
            HttpMethod.Put, $"/access/devices/{deviceId:D}/video-options", new SetVideoOptionRequest { Id = id, Value = value }, ct);

    /// <summary>Chooses (or clears, with null) whose photos a phone backs up.</summary>
    public Task<DashboardAccessMutationResult> SetManagedDeviceBackupProfileAsync(Guid deviceId, Guid? profileId, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Put, $"/access/devices/{deviceId:D}/backup-profile",
            new SetManagedDeviceBackupProfileRequest { ProfileId = profileId }, ct);

    /// <summary>
    /// Everyone's signed-in sessions for the Devices page: a server administrator sees every account, a household
    /// administrator their household. A refusal comes back as a failure so the page can ask for the administrator PIN.
    /// </summary>
    public async Task<DashboardAccessMutationResult<List<ManagedAccountSessionsResponse>>> GetManagedSessionsAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await Client.GetAsync("/access/sessions", ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return await ReadMutationFailureAsync<List<ManagedAccountSessionsResponse>>(response, ct).ConfigureAwait(false);
            }

            var value = await response.Content.ReadFromJsonAsync<List<ManagedAccountSessionsResponse>>(cancellationToken: ct).ConfigureAwait(false);
            return value is null
                ? DashboardAccessMutationResult<List<ManagedAccountSessionsResponse>>.FailureResult(
                    DashboardAccessMutationFailure.InvalidResponse, response.StatusCode)
                : DashboardAccessMutationResult<List<ManagedAccountSessionsResponse>>.Success(value);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return DashboardAccessMutationResult<List<ManagedAccountSessionsResponse>>.FailureResult(DashboardAccessMutationFailure.InvalidResponse);
        }
        catch (HttpRequestException)
        {
            return DashboardAccessMutationResult<List<ManagedAccountSessionsResponse>>.FailureResult(DashboardAccessMutationFailure.Transient);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return DashboardAccessMutationResult<List<ManagedAccountSessionsResponse>>.FailureResult(DashboardAccessMutationFailure.Transient);
        }
    }

    /// <summary>Signs out one session of someone the administrator looks after; screens open on that session close.</summary>
    public async Task<DashboardAccessMutationResult> RevokeManagedSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        var result = await SendMutationAsync(HttpMethod.Delete, $"/access/sessions/{sessionId:D}", ct).ConfigureAwait(false);
        if (result.Succeeded)
        {
            openScreens?.CloseWhere(screen => screen.SessionId == sessionId);
        }

        return result;
    }

    /// <summary>
    /// Removes the household's Tuvima ID link when another member holds it (a server administrator, or a household administrator of that
    /// household). The Engine ends the Tuvima ID sign-ins its holder had open; a refusal keeps the Engine's plain reason in the failure.
    /// </summary>
    public Task<DashboardAccessMutationResult> RemoveHouseholdTuvimaIdLinkAsync(Guid loginId, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Delete, $"/access/household-tuvima-id/{loginId:D}", ct);

    public async Task<List<ManagedProfileResponse>> GetManagedProfilesAsync(CancellationToken ct = default) =>
        await GetAsync<List<ManagedProfileResponse>>("/access/profiles", ct).ConfigureAwait(false) ?? [];

    /// <summary>The households the Engine lets this administrator see: every household for a server administrator, their own otherwise.</summary>
    public async Task<List<HouseholdResponse>> GetManagedHouseholdsAsync(CancellationToken ct = default) =>
        await GetAsync<List<HouseholdResponse>>("/access/households", ct).ConfigureAwait(false) ?? [];

    /// <summary>Adds an empty household (server administrator only). A refusal keeps the Engine's plain reason in <c>Message</c>.</summary>
    public Task<DashboardAccessMutationResult<HouseholdResponse>> CreateManagedHouseholdResultAsync(string name, CancellationToken ct = default) =>
        SendMutationAsync<CreateHouseholdRequest, HouseholdResponse>(HttpMethod.Post, "/access/households", new CreateHouseholdRequest(name), ct, includeMessage: true);

    /// <summary>Renames a household (server administrator only). A refusal keeps the Engine's plain reason in <c>Message</c>.</summary>
    public Task<DashboardAccessMutationResult<HouseholdResponse>> RenameManagedHouseholdResultAsync(Guid householdId, string name, CancellationToken ct = default) =>
        SendMutationAsync<RenameHouseholdRequest, HouseholdResponse>(HttpMethod.Put, $"/access/households/{householdId:D}", new RenameHouseholdRequest(name), ct, includeMessage: true);

    /// <summary>Removes an empty household (server administrator only). The Engine refuses with 409 while people, sign-ins or shared photos remain; its sentence is kept in <c>Message</c>.</summary>
    public Task<DashboardAccessMutationResult> DeleteManagedHouseholdResultAsync(Guid householdId, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Delete, $"/access/households/{householdId:D}", ct, includeMessage: true);

    /// <summary>The libraries hidden for one household (library access D2), or null when the Engine could not be read.</summary>
    public Task<HouseholdLibraryAccessResponse?> GetHouseholdLibraryAccessAsync(Guid householdId, CancellationToken ct = default) =>
        GetAsync<HouseholdLibraryAccessResponse>($"/access/households/{householdId:D}/libraries", ct);

    /// <summary>Replaces the libraries hidden for a household (server administrator only). A refusal keeps the Engine's sentence in <c>Message</c>.</summary>
    public Task<DashboardAccessMutationResult<HouseholdLibraryAccessResponse>> ReplaceHouseholdLibraryAccessResultAsync(
        Guid householdId, IReadOnlyList<Guid> hiddenLibraryIds, CancellationToken ct = default) =>
        SendMutationAsync<ReplaceHouseholdLibrariesRequest, HouseholdLibraryAccessResponse>(
            HttpMethod.Put, $"/access/households/{householdId:D}/libraries", new ReplaceHouseholdLibrariesRequest(hiddenLibraryIds), ct, includeMessage: true, readAnyEngineSentence: true);

    /// <summary>What a household's Kid's profiles may see (library access D9, D10), or null when the Engine could not be read.</summary>
    public Task<HouseholdKidSettingsResponse?> GetHouseholdKidSettingsAsync(Guid householdId, CancellationToken ct = default) =>
        GetAsync<HouseholdKidSettingsResponse>($"/access/households/{householdId:D}/kid-settings", ct);

    /// <summary>Replaces a household's Kid settings (server administrator or that household's administrator). A refusal keeps the Engine's sentence in <c>Message</c>.</summary>
    public Task<DashboardAccessMutationResult<HouseholdKidSettingsResponse>> ReplaceHouseholdKidSettingsResultAsync(
        Guid householdId, UpdateHouseholdKidSettingsRequest request, CancellationToken ct = default) =>
        SendMutationAsync<UpdateHouseholdKidSettingsRequest, HouseholdKidSettingsResponse>(
            HttpMethod.Put, $"/access/households/{householdId:D}/kid-settings", request, ct, includeMessage: true, readAnyEngineSentence: true);

    /// <summary>The libraries an administrator can hide from a person, or null when the Engine could not be read (never an empty list for a failure: an empty list means there are no libraries).</summary>
    public Task<List<AccessLibraryOptionDto>?> GetAccessLibrariesAsync(CancellationToken ct = default) =>
        GetAsync<List<AccessLibraryOptionDto>>("/access/libraries", ct);

    /// <summary>
    /// Who would stop seeing the named files if they moved into the target library (simpler access D13). A success carries the people
    /// (an empty list means nobody is affected). A refusal the Engine explained (a list that is too long, a Vault target) comes back as
    /// <see cref="DashboardAccessMutationFailure.Validation"/> with its plain sentence in <c>Message</c>, to show as it is. Any other failure
    /// (unreachable, timed out, not allowed, a malformed answer) means "couldn't check": a caller must never read it as "nobody".
    /// </summary>
    public Task<DashboardAccessMutationResult<VisibilityAfterMoveResponse>> GetVisibilityAfterMoveResultAsync(
        VisibilityAfterMoveRequest request, CancellationToken ct = default) =>
        SendMutationAsync<VisibilityAfterMoveRequest, VisibilityAfterMoveResponse>(
            HttpMethod.Post, "/access/visibility-after-move", request, ct, includeMessage: true, readAnyEngineSentence: true);

    public Task<DashboardAccessMutationResult<ManagedProfileResponse>> UpdateManagedProfileResultAsync(Guid profileId, UpdateManagedProfileRequest request, CancellationToken ct = default) =>
        SendMutationAsync<UpdateManagedProfileRequest, ManagedProfileResponse>(HttpMethod.Put, $"/access/profiles/{profileId:D}", request, ct, includeMessage: true, readAnyEngineSentence: true);

    /// <summary>Removes a person. Their habits always go; <paramref name="keepPhotos"/> moves their personal photos to the Shared Library (true) or deletes them (false).</summary>
    public async Task<DashboardAccessMutationResult> DeleteManagedProfileResultAsync(Guid profileId, bool keepPhotos = true, CancellationToken ct = default)
    {
        var result = await SendMutationAsync(HttpMethod.Delete, $"/access/profiles/{profileId:D}?photos={(keepPhotos ? "move" : "delete")}", ct, includeMessage: true).ConfigureAwait(false);
        if (result.Succeeded)
        {
            openScreens?.CloseWhere(screen => screen.ProfileId == profileId);
        }

        return result;
    }

    /// <summary>Sets a person's profile photo (JPEG, PNG or WebP up to 5 MB). Allowed for anyone who may manage that person.</summary>
    public async Task<DashboardAccessMutationResult> UploadManagedProfilePhotoResultAsync(Guid profileId, byte[] photo, string fileName, CancellationToken ct = default)
    {
        try
        {
            using var content = new MultipartFormDataContent();
            var file = new ByteArrayContent(photo);
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(
                Path.GetExtension(fileName).ToLowerInvariant() switch { ".png" => "image/png", ".webp" => "image/webp", _ => "image/jpeg" });
            content.Add(file, "file", Path.GetFileName(fileName));
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/access/profiles/{profileId:D}/avatar") { Content = content };
            using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? DashboardAccessMutationResult.Success()
                : await ReadMutationFailureAsync(response, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return DashboardAccessMutationResult.FailureResult(DashboardAccessMutationFailure.Transient);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return DashboardAccessMutationResult.FailureResult(DashboardAccessMutationFailure.Transient);
        }
    }

    /// <summary>Removes a person's profile photo; their colour or icon shows again.</summary>
    public Task<DashboardAccessMutationResult> RemoveManagedProfilePhotoResultAsync(Guid profileId, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Delete, $"/access/profiles/{profileId:D}/avatar", ct);

    public Task<DashboardAccessMutationResult<ManagedProfileResponse>> AddHouseholdPersonResultAsync(Guid householdId, AddHouseholdPersonRequest request, CancellationToken ct = default) =>
        SendMutationAsync<AddHouseholdPersonRequest, ManagedProfileResponse>(HttpMethod.Post, $"/access/households/{householdId:D}/people", request, ct, includeMessage: true);

    /// <summary>Saves the order people are listed in (Who's watching and the profile menu), first to last: every person of the household once.</summary>
    public Task<DashboardAccessMutationResult> ReorderHouseholdPeopleResultAsync(Guid householdId, IReadOnlyList<Guid> profileIds, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Put, $"/access/households/{householdId:D}/people/order", new ReorderHouseholdProfilesRequest(profileIds), ct);

    /// <summary>Sets a person's profile PIN. A server administrator can set anyone's; a household administrator only their own household's.</summary>
    public Task<DashboardAccessMutationResult> SetProfilePinResultAsync(Guid profileId, string pin, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Put, $"/auth/profiles/{profileId:D}/pin", new SetProfilePinRequest { Pin = pin }, ct);

    public Task<DashboardAccessMutationResult> SetProfileAdminProtectionResultAsync(Guid profileId, SetProfileAdminProtectionRequest request, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Put, $"/access/profiles/{profileId:D}/admin-protection", request, ct, includeMessage: true);

    public Task<List<ApplicationPermissionDefinitionDto>> GetApplicationPermissionsAsync(CancellationToken ct = default) =>
        GetAsync<List<ApplicationPermissionDefinitionDto>>("/access/applications/permissions", ct).ContinueWith(task => task.Result ?? [], ct);

    public Task<List<ApplicationPermissionPresetDto>> GetApplicationPresetsAsync(CancellationToken ct = default) =>
        GetAsync<List<ApplicationPermissionPresetDto>>("/access/applications/presets", ct).ContinueWith(task => task.Result ?? [], ct);

    public Task<List<ApplicationResponse>> GetApplicationsAsync(CancellationToken ct = default) =>
        GetAsync<List<ApplicationResponse>>("/access/applications", ct).ContinueWith(task => task.Result ?? [], ct);

    public async Task<ApplicationResponse?> CreateApplicationAsync(CreateApplicationRequest request, CancellationToken ct = default) =>
        (await CreateApplicationResultAsync(request, ct).ConfigureAwait(false)).Value;

    public Task<DashboardAccessMutationResult<ApplicationResponse>> CreateApplicationResultAsync(CreateApplicationRequest request, CancellationToken ct = default) =>
        SendMutationAsync<CreateApplicationRequest, ApplicationResponse>(HttpMethod.Post, "/access/applications", request, ct);

    public async Task<ApplicationResponse?> UpdateApplicationAsync(Guid applicationId, UpdateApplicationRequest request, CancellationToken ct = default) =>
        (await UpdateApplicationResultAsync(applicationId, request, ct).ConfigureAwait(false)).Value;

    public Task<DashboardAccessMutationResult<ApplicationResponse>> UpdateApplicationResultAsync(Guid applicationId, UpdateApplicationRequest request, CancellationToken ct = default) =>
        SendMutationAsync<UpdateApplicationRequest, ApplicationResponse>(HttpMethod.Put, $"/access/applications/{applicationId:D}", request, ct);

    public async Task<bool> DeleteApplicationAsync(Guid applicationId, CancellationToken ct = default) =>
        (await DeleteApplicationResultAsync(applicationId, ct).ConfigureAwait(false)).Succeeded;

    public Task<DashboardAccessMutationResult> DeleteApplicationResultAsync(Guid applicationId, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Delete, $"/access/applications/{applicationId:D}", ct);

    public async Task<ApplicationResponse?> ReplaceApplicationPermissionsAsync(Guid applicationId, SetApplicationPermissionsRequest request, CancellationToken ct = default) =>
        (await ReplaceApplicationPermissionsResultAsync(applicationId, request, ct).ConfigureAwait(false)).Value;

    public Task<DashboardAccessMutationResult<ApplicationResponse>> ReplaceApplicationPermissionsResultAsync(Guid applicationId, SetApplicationPermissionsRequest request, CancellationToken ct = default) =>
        SendMutationAsync<SetApplicationPermissionsRequest, ApplicationResponse>(HttpMethod.Put, $"/access/applications/{applicationId:D}/permissions", request, ct);

    public async Task<ApplicationResponse?> SetApplicationClientBindingsAsync(Guid applicationId, SetApplicationClientBindingsRequest request, CancellationToken ct = default) =>
        (await SetApplicationClientBindingsResultAsync(applicationId, request, ct).ConfigureAwait(false)).Value;

    public Task<DashboardAccessMutationResult<ApplicationResponse>> SetApplicationClientBindingsResultAsync(Guid applicationId, SetApplicationClientBindingsRequest request, CancellationToken ct = default) =>
        SendMutationAsync<SetApplicationClientBindingsRequest, ApplicationResponse>(HttpMethod.Put, $"/access/applications/{applicationId:D}/client-bindings", request, ct);

    public async Task<ApplicationCredentialIssuedResponse?> IssueApplicationCredentialAsync(Guid applicationId, CreateApplicationCredentialRequest request, CancellationToken ct = default) =>
        (await IssueApplicationCredentialResultAsync(applicationId, request, ct).ConfigureAwait(false)).Value;

    public Task<DashboardAccessMutationResult<ApplicationCredentialIssuedResponse>> IssueApplicationCredentialResultAsync(Guid applicationId, CreateApplicationCredentialRequest request, CancellationToken ct = default) =>
        SendMutationAsync<CreateApplicationCredentialRequest, ApplicationCredentialIssuedResponse>(HttpMethod.Post, $"/access/applications/{applicationId:D}/credentials", request, ct);

    public async Task<ApplicationCredentialIssuedResponse?> RotateApplicationCredentialAsync(Guid applicationId, Guid credentialId, RotateApplicationCredentialRequest request, CancellationToken ct = default) =>
        (await RotateApplicationCredentialResultAsync(applicationId, credentialId, request, ct).ConfigureAwait(false)).Value;

    public Task<DashboardAccessMutationResult<ApplicationCredentialIssuedResponse>> RotateApplicationCredentialResultAsync(Guid applicationId, Guid credentialId, RotateApplicationCredentialRequest request, CancellationToken ct = default) =>
        SendMutationAsync<RotateApplicationCredentialRequest, ApplicationCredentialIssuedResponse>(HttpMethod.Post, $"/access/applications/{applicationId:D}/credentials/{credentialId:D}/rotate", request, ct);

    public async Task<bool> RevokeApplicationCredentialAsync(Guid applicationId, Guid credentialId, CancellationToken ct = default) =>
        (await RevokeApplicationCredentialResultAsync(applicationId, credentialId, ct).ConfigureAwait(false)).Succeeded;

    public Task<DashboardAccessMutationResult> RevokeApplicationCredentialResultAsync(Guid applicationId, Guid credentialId, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Delete, $"/access/applications/{applicationId:D}/credentials/{credentialId:D}", ct);

    public Task<List<string>> GetApplicationWebhookEventTypesAsync(Guid applicationId, CancellationToken ct = default) =>
        GetAsync<List<string>>($"/access/applications/{applicationId:D}/webhooks/event-types", ct)
            .ContinueWith(task => task.Result ?? [], ct);

    public Task<List<ApplicationWebhookEventResponse>> GetApplicationWebhookEventsAsync(Guid applicationId, CancellationToken ct = default) =>
        GetAsync<List<ApplicationWebhookEventResponse>>($"/access/applications/{applicationId:D}/webhooks/events", ct)
            .ContinueWith(task => task.Result ?? [], ct);

    public Task<List<ApplicationWebhookResponse>> GetApplicationWebhooksAsync(Guid applicationId, CancellationToken ct = default) =>
        GetAsync<List<ApplicationWebhookResponse>>($"/access/applications/{applicationId:D}/webhooks", ct)
            .ContinueWith(task => task.Result ?? [], ct);

    public Task<DashboardAccessMutationResult<ApplicationWebhookSecretResponse>> CreateApplicationWebhookResultAsync(
        Guid applicationId,
        SaveApplicationWebhookRequest request,
        CancellationToken ct = default) =>
        SendMutationAsync<SaveApplicationWebhookRequest, ApplicationWebhookSecretResponse>(
            HttpMethod.Post,
            $"/access/applications/{applicationId:D}/webhooks",
            request,
            ct);

    public Task<DashboardAccessMutationResult<ApplicationWebhookSecretResponse>> UpdateApplicationWebhookResultAsync(
        Guid applicationId,
        Guid webhookId,
        SaveApplicationWebhookRequest request,
        CancellationToken ct = default) =>
        SendMutationAsync<SaveApplicationWebhookRequest, ApplicationWebhookSecretResponse>(
            HttpMethod.Put,
            $"/access/applications/{applicationId:D}/webhooks/{webhookId:D}",
            request,
            ct);

    public Task<DashboardAccessMutationResult<ApplicationWebhookSecretResponse>> RotateApplicationWebhookSecretResultAsync(
        Guid applicationId,
        Guid webhookId,
        CancellationToken ct = default) =>
        SendMutationAsync<object, ApplicationWebhookSecretResponse>(
            HttpMethod.Post,
            $"/access/applications/{applicationId:D}/webhooks/{webhookId:D}/rotate",
            new { },
            ct);

    public Task<DashboardAccessMutationResult> DeleteApplicationWebhookResultAsync(
        Guid applicationId,
        Guid webhookId,
        CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Delete, $"/access/applications/{applicationId:D}/webhooks/{webhookId:D}", ct);

    /// <summary>A webhook's recent delivery attempts, newest first; null when the Engine could not be read.</summary>
    public Task<List<ApplicationWebhookAttemptResponse>?> GetApplicationWebhookAttemptsAsync(
        Guid applicationId,
        Guid webhookId,
        int limit = 6,
        CancellationToken ct = default) =>
        GetAsync<List<ApplicationWebhookAttemptResponse>>(
            $"/access/applications/{applicationId:D}/webhooks/{webhookId:D}/attempts?limit={limit}", ct);

    /// <summary>Sends one signed test event to the webhook's receiver; the result carries the recorded attempt.</summary>
    public Task<DashboardAccessMutationResult<ApplicationWebhookAttemptResponse>> SendApplicationWebhookTestResultAsync(
        Guid applicationId,
        Guid webhookId,
        CancellationToken ct = default) =>
        SendMutationAsync<object, ApplicationWebhookAttemptResponse>(
            HttpMethod.Post,
            $"/access/applications/{applicationId:D}/webhooks/{webhookId:D}/test",
            new { },
            ct,
            includeMessage: true);

    public Task<GrantAdminUnlockResponse?> GetAdministratorUnlockAsync(CancellationToken ct = default) =>
        GetAsync<GrantAdminUnlockResponse>("/access/admin-unlock", ct);

    public Task<GrantAdminUnlockResponse?> UnlockAdministratorAsync(GrantAdminUnlockRequest request, CancellationToken ct = default) =>
        SendAsync<GrantAdminUnlockRequest, GrantAdminUnlockResponse>(HttpMethod.Post, "/access/admin-unlock", request, ct);

    public async Task<bool> ExitAdministratorAsync(CancellationToken ct = default)
    {
        using var response = await Client.DeleteAsync("/access/admin-unlock", ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }
    public async Task<AuthSessionResponse?> AcceptInvitationAsync(AcceptAccountInvitationRequest request, CancellationToken ct = default) =>
        (await AcceptInvitationDetailedAsync(request, ct).ConfigureAwait(false)).Session;

    /// <summary>Uses an invitation code to set a first password. A refused password comes back with the Engine's reason.</summary>
    public async Task<DashboardSessionAttempt> AcceptInvitationDetailedAsync(AcceptAccountInvitationRequest request, CancellationToken ct = default)
    {
        using var response = await Client.PostAsJsonAsync("/auth/invitations/accept", request, ct).ConfigureAwait(false);
        return await ReadSessionAttemptAsync(response, ct).ConfigureAwait(false);
    }

    /// <summary>Sign in with a sign-in name and password; keeps the Engine's reason so an expired temporary password can be explained.</summary>
    public async Task<DashboardSessionAttempt> LoginDetailedAsync(LocalLoginRequest request, CancellationToken ct = default)
    {
        using var response = await Client.PostAsJsonAsync("/auth/login", request, ct).ConfigureAwait(false);
        return await ReadSessionAttemptAsync(response, ct).ConfigureAwait(false);
    }

    /// <summary>Looks at an invitation code without using it; <c>null</c> when it is wrong, used, expired or not allowed from here.</summary>
    public async Task<AccountInvitationPreviewResponse?> PreviewInvitationAsync(PreviewAccountInvitationRequest request, CancellationToken ct = default)
    {
        using var response = await Client.PostAsJsonAsync("/auth/invitations/preview", request, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<AccountInvitationPreviewResponse>(cancellationToken: ct).ConfigureAwait(false)
            : null;
    }

    /// <summary>Replaces a temporary password with the person's own; the Engine answers with a fresh session.</summary>
    public async Task<DashboardSessionAttempt> ChangeTemporaryPasswordAsync(ChangeTemporaryPasswordRequest request, CancellationToken ct = default)
    {
        using var response = await Client.PostAsJsonAsync("/auth/password/change-temporary", request, ct).ConfigureAwait(false);
        return await ReadSessionAttemptAsync(response, ct).ConfigureAwait(false);
    }

    /// <summary>Sets a new password for a person. By default it is temporary; <c>MustChangePassword = false</c> sets an ordinary one.</summary>
    public Task<DashboardAccessMutationResult<UserTemporaryPasswordResponse>> SetTemporaryPasswordResultAsync(Guid accountId, SetTemporaryPasswordRequest request, CancellationToken ct = default) =>
        SendMutationAsync<SetTemporaryPasswordRequest, UserTemporaryPasswordResponse>(HttpMethod.Post, $"/access/accounts/{accountId:D}/temporary-password", request, ct);

    /// <summary>Finishes a password sign-in that asked for a code from the authenticator app (or a recovery code).</summary>
    public async Task<DashboardSessionAttempt> CompleteTwoStepSignInAsync(CompleteTwoStepSignInRequest request, CancellationToken ct = default)
    {
        using var response = await Client.PostAsJsonAsync("/auth/two-step/verify", request, ct).ConfigureAwait(false);
        return await ReadSessionAttemptAsync(response, ct).ConfigureAwait(false);
    }

    /// <summary>Starts setting up two-step codes: the key to show as a QR code and as text.</summary>
    public Task<DashboardAccessMutationResult<TwoStepSetupResponse>> BeginTwoStepSetupResultAsync(CancellationToken ct = default) =>
        SendMutationAsync<object, TwoStepSetupResponse>(HttpMethod.Post, "/auth/two-step/setup", new { }, ct);

    /// <summary>Turns two-step codes on once the first code from the app matches; the Engine answers with new recovery codes.</summary>
    public Task<DashboardAccessMutationResult<RecoveryCodesResponse>> EnableTwoStepResultAsync(string code, CancellationToken ct = default) =>
        SendMutationAsync<EnableTwoStepRequest, RecoveryCodesResponse>(HttpMethod.Post, "/auth/two-step/enable", new EnableTwoStepRequest { Code = code }, ct);

    /// <summary>Turns two-step codes off with a current code or a recovery code.</summary>
    public Task<DashboardAccessMutationResult> DisableTwoStepResultAsync(string code, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Post, "/auth/two-step/disable", new DisableTwoStepRequest { Code = code }, ct);

    /// <summary>An administrator turns two-step codes off for someone who lost their phone and recovery codes.</summary>
    public Task<DashboardAccessMutationResult<UserSummaryResponse>> ResetAccountTwoStepResultAsync(Guid accountId, CancellationToken ct = default) =>
        SendMutationAsync<object, UserSummaryResponse>(HttpMethod.Post, $"/access/accounts/{accountId:D}/two-step/reset", new { }, ct, includeMessage: true);

    private static async Task<DashboardSessionAttempt> ReadSessionAttemptAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode == HttpStatusCode.Accepted)
        {
            var pending = await response.Content.ReadFromJsonAsync<TwoStepRequiredResponse>(cancellationToken: ct).ConfigureAwait(false);
            return new DashboardSessionAttempt(null, response.StatusCode, null, pending?.PendingToken);
        }

        if (response.IsSuccessStatusCode)
        {
            return new DashboardSessionAttempt(
                await response.Content.ReadFromJsonAsync<AuthSessionResponse>(cancellationToken: ct).ConfigureAwait(false),
                response.StatusCode,
                null);
        }

        string? detail = null;
        try
        {
            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("detail", out var value)
                && value.ValueKind == JsonValueKind.String)
            {
                detail = value.GetString();
            }
        }
        catch (JsonException)
        {
            // The answer was not a problem document; the caller shows its own generic message instead.
        }

        return new DashboardSessionAttempt(null, response.StatusCode, detail);
    }

    public async Task<ExternalIdentityTransactionResponse?> BeginExternalIdentityTransactionAsync(
        BeginExternalIdentityTransactionRequest request,
        CancellationToken ct = default)
    {
        using var response = await Client.PostAsJsonAsync("/auth/external-transactions", request, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<ExternalIdentityTransactionResponse>(cancellationToken: ct).ConfigureAwait(false)
            : null;
    }

    /// <summary>Starts a Tuvima ID sign-in. Null means the Engine could not answer; a refusal still carries a typed outcome.</summary>
    public async Task<BeginTuvimaIdSignInResponse?> BeginTuvimaIdSignInAsync(BeginTuvimaIdSignInRequest request, CancellationToken ct = default)
    {
        using var response = await Client.PostAsJsonAsync(TuvimaIdSignInRoutes.Begin, request, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<BeginTuvimaIdSignInResponse>(cancellationToken: ct).ConfigureAwait(false)
            : null;
    }

    /// <summary>Starts linking Tuvima ID to the signed-in profile, through its own Engine action that always checks the live session and recent sign-in.</summary>
    public async Task<BeginTuvimaIdSignInResponse?> BeginTuvimaIdLinkAsync(BeginTuvimaIdSignInRequest request, CancellationToken ct = default)
    {
        using var response = await Client.PostAsJsonAsync(TuvimaIdSignInRoutes.BeginLink, request, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<BeginTuvimaIdSignInResponse>(cancellationToken: ct).ConfigureAwait(false)
            : null;
    }

    /// <summary>Starts a Tuvima ID sign-in from an invitation. The Engine looks the invited profile up itself; nothing is used up. Null means the Engine could not answer.</summary>
    public async Task<BeginTuvimaIdSignInResponse?> BeginTuvimaIdInvitationAsync(BeginTuvimaIdInvitationRequest request, CancellationToken ct = default)
    {
        using var response = await Client.PostAsJsonAsync(TuvimaIdSignInRoutes.BeginInvitation, request, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<BeginTuvimaIdSignInResponse>(cancellationToken: ct).ConfigureAwait(false)
            : null;
    }

    /// <summary>
    /// Links the person's Tuvima ID to the invited profile's household, uses the invitation up and opens their session. A refusal that has plain words for
    /// the person (an administrator without two-step, a sign-in from outside the home network that is not allowed, a household that already has another
    /// Tuvima ID) comes back in <see cref="TuvimaIdSessionAttempt.RefusalMessage"/>.
    /// </summary>
    public async Task<TuvimaIdSessionAttempt> AcceptTuvimaIdInvitationAsync(ExternalSessionRequest request, CancellationToken ct = default)
    {
        using var response = await Client.PostAsJsonAsync(TuvimaIdSignInRoutes.AcceptInvitation, request, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return new TuvimaIdSessionAttempt(await response.Content.ReadFromJsonAsync<AuthSessionResponse>(cancellationToken: ct).ConfigureAwait(false), null);
        }

        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Conflict)
        {
            var failure = response.StatusCode == HttpStatusCode.Conflict ? DashboardAccessMutationFailure.Conflict : DashboardAccessMutationFailure.Forbidden;
            var (message, code) = await ReadPlainProblemAsync(response, failure, ct, readAnyEngineSentence: true).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                // The Engine's sentence for a refused link says what to do and never whose identity it is.
                return new TuvimaIdSessionAttempt(null, string.IsNullOrWhiteSpace(message) ? null : message);
            }

            if (TuvimaIdMessages.ForRefusal(code, message) is { } plain)
            {
                return new TuvimaIdSessionAttempt(null, plain);
            }
        }

        return new TuvimaIdSessionAttempt(null, null);
    }

    /// <summary>Finishes a Tuvima ID sign-in from what the callback received. Null means the Engine could not answer.</summary>
    public async Task<CompleteTuvimaIdSignInResponse?> CompleteTuvimaIdSignInAsync(CompleteTuvimaIdSignInRequest request, CancellationToken ct = default)
    {
        using var response = await Client.PostAsJsonAsync(TuvimaIdSignInRoutes.Complete, request, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<CompleteTuvimaIdSignInResponse>(cancellationToken: ct).ConfigureAwait(false)
            : null;
    }

    public async Task<AccountExternalLoginDto?> LinkExternalLoginAsync(LinkAccountExternalLoginRequest request, CancellationToken ct = default)
    {
        using var response = await Client.PostAsJsonAsync("/auth/external-link", request, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<AccountExternalLoginDto>(cancellationToken: ct).ConfigureAwait(false)
            : null;
    }

    public async Task<List<AccountExternalLoginDto>> GetExternalLoginsAsync(CancellationToken ct = default) =>
        await GetAsync<List<AccountExternalLoginDto>>("/access/self-service/external-logins", ct).ConfigureAwait(false) ?? [];

    /// <summary>The reminders the signed-in account chose "Not now" for. Null means the Engine could not answer.</summary>
    public Task<AccountNoticesResponse?> GetAccountNoticesAsync(CancellationToken ct = default) =>
        GetAsync<AccountNoticesResponse>("/access/self-service/notices", ct);

    public Task<DashboardAccessMutationResult> DismissAccountNoticeAsync(string noticeKey, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Post, $"/access/self-service/notices/{Uri.EscapeDataString(noticeKey)}/dismiss", ct);

    public async Task<bool> UnlinkExternalLoginAsync(Guid id, CancellationToken ct = default) =>
        (await UnlinkExternalLoginResultAsync(id, ct).ConfigureAwait(false)).Succeeded;

    public Task<DashboardAccessMutationResult> UnlinkExternalLoginResultAsync(Guid id, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Delete, $"/access/self-service/external-logins/{id:D}", ct);

    public Task<PasskeyOptionsResponse?> GetPasskeyLoginOptionsAsync(string? signInName, string clientIngress, bool isHttps, CancellationToken ct = default) =>
        SendPasskeyAsync<BeginPasskeyLoginRequest, PasskeyOptionsResponse>("/auth/passkeys/login/options", new(signInName, clientIngress, isHttps), ct);
    public Task<AuthSessionResponse?> CompletePasskeyLoginAsync(CompletePasskeyLoginRequest body, CancellationToken ct = default) =>
        SendPasskeyAsync<CompletePasskeyLoginRequest, AuthSessionResponse>("/auth/passkeys/login/complete", body, ct);
    public async Task<PasskeyOptionsResponse?> GetPasskeyRegistrationOptionsAsync(CancellationToken ct = default) =>
        (await GetPasskeyRegistrationOptionsResultAsync(ct).ConfigureAwait(false)).Value;
    public Task<DashboardAccessMutationResult<PasskeyOptionsResponse>> GetPasskeyRegistrationOptionsResultAsync(CancellationToken ct = default)
    {
        var original = GetOriginalClientContext();
        return SendMutationAsync<BeginPasskeyRegistrationRequest, PasskeyOptionsResponse>(
            HttpMethod.Post, "/auth/passkeys/registration/options", new(original.Ingress, original.IsHttps), ct);
    }
    public async Task<bool> CompletePasskeyRegistrationAsync(CompletePasskeyRegistrationRequest body, CancellationToken ct = default) =>
        (await CompletePasskeyRegistrationResultAsync(body, ct).ConfigureAwait(false)).Succeeded;
    public Task<DashboardAccessMutationResult> CompletePasskeyRegistrationResultAsync(CompletePasskeyRegistrationRequest body, CancellationToken ct = default)
    {
        var original = GetOriginalClientContext();
        body = body with { OriginalClientIngress = original.Ingress, OriginalClientIsHttps = original.IsHttps };
        return SendMutationAsync(HttpMethod.Post, "/auth/passkeys/registration/complete", body, ct);
    }
    public async Task<List<PasskeyCredentialResponse>> GetPasskeysAsync(CancellationToken ct = default) => await GetAsync<List<PasskeyCredentialResponse>>("/auth/passkeys", ct).ConfigureAwait(false) ?? [];
    public async Task<bool> RemovePasskeyAsync(string id, CancellationToken ct = default) =>
        (await RemovePasskeyResultAsync(id, ct).ConfigureAwait(false)).Succeeded;
    public Task<DashboardAccessMutationResult> RemovePasskeyResultAsync(string id, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Delete, $"/auth/passkeys/{Uri.EscapeDataString(id)}", ct);

    private async Task<TResponse?> SendPasskeyAsync<TRequest, TResponse>(string path, TRequest body, CancellationToken ct)
    { using var request = PasskeyRequest(HttpMethod.Post, path, body); using var response = await Client.SendAsync(request, ct).ConfigureAwait(false); return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<TResponse>(cancellationToken: ct).ConfigureAwait(false) : default; }
    // The Engine answers only to its own loopback name and takes the passkey domain and origin from the
    // public address, so the visitor's Host and Origin are deliberately not forwarded.
    internal static HttpRequestMessage PasskeyRequest<T>(HttpMethod method, string path, T body) =>
        new(method, path) { Content = JsonContent.Create(body) };

    // Prefer the place the session was last seen; with neither that nor a request context the caller is treated as
    // remote, the stricter side.
    private bool IsRemoteCaller(string? knownIngress) =>
        IngressClassifierExtensions.FromWireValue(
            string.IsNullOrEmpty(knownIngress) ? CurrentIngress(contextAccessor?.HttpContext) : knownIngress) == IngressKind.Remote;

    // No classifier or no request means the caller cannot be placed, so it is treated as remote (fail closed). A forwarded
    // request, or one the classifier finds clearly outside, is sent as "outside" so the Engine's off switch can turn it away.
    private string CurrentIngress(HttpContext? context) =>
        context is null
            ? ClientIngressValues.Remote
            : ingress is not null
                ? ingress.ToWirePlace(context)
                : context.WasForwarded() ? ClientIngressValues.Outside : ClientIngressValues.Remote;

    private (string Ingress, bool IsHttps) GetOriginalClientContext()
    {
        var context = contextAccessor?.HttpContext;
        if (context is null)
        {
            return (ClientIngressValues.Remote, false);
        }

        return (CurrentIngress(context), context.Request.IsHttps);
    }

    private async Task<DashboardAccessMutationResult<TResponse>> SendMutationAsync<TRequest, TResponse>(
        HttpMethod method,
        string path,
        TRequest body,
        CancellationToken ct,
        bool includeMessage = false,
        bool readAnyEngineSentence = false)
    {
        try
        {
            using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
            using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return await ReadMutationFailureAsync<TResponse>(response, ct, includeMessage, readAnyEngineSentence).ConfigureAwait(false);
            }

            try
            {
                var value = await response.Content.ReadFromJsonAsync<TResponse>(cancellationToken: ct).ConfigureAwait(false);
                return value is null
                    ? DashboardAccessMutationResult<TResponse>.FailureResult(DashboardAccessMutationFailure.InvalidResponse, response.StatusCode)
                    : DashboardAccessMutationResult<TResponse>.Success(value);
            }
            catch (JsonException)
            {
                return DashboardAccessMutationResult<TResponse>.FailureResult(DashboardAccessMutationFailure.InvalidResponse, response.StatusCode);
            }
            catch (NotSupportedException)
            {
                return DashboardAccessMutationResult<TResponse>.FailureResult(DashboardAccessMutationFailure.InvalidResponse, response.StatusCode);
            }
            catch (IOException)
            {
                return DashboardAccessMutationResult<TResponse>.FailureResult(DashboardAccessMutationFailure.Transient, response.StatusCode);
            }
        }
        catch (HttpRequestException)
        {
            return DashboardAccessMutationResult<TResponse>.FailureResult(DashboardAccessMutationFailure.Transient);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return DashboardAccessMutationResult<TResponse>.FailureResult(DashboardAccessMutationFailure.Transient);
        }
    }

    private async Task<DashboardAccessMutationResult<TResponse>> SendDeleteResponseAsync<TResponse>(
        string path,
        CancellationToken ct)
    {
        try
        {
            using var response = await Client.DeleteAsync(path, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return await ReadMutationFailureAsync<TResponse>(response, ct).ConfigureAwait(false);
            }

            var value = await response.Content.ReadFromJsonAsync<TResponse>(cancellationToken: ct).ConfigureAwait(false);
            return value is null
                ? DashboardAccessMutationResult<TResponse>.FailureResult(
                    DashboardAccessMutationFailure.InvalidResponse, response.StatusCode)
                : DashboardAccessMutationResult<TResponse>.Success(value);
        }
        catch (JsonException)
        {
            return DashboardAccessMutationResult<TResponse>.FailureResult(DashboardAccessMutationFailure.InvalidResponse);
        }
        catch (NotSupportedException)
        {
            return DashboardAccessMutationResult<TResponse>.FailureResult(DashboardAccessMutationFailure.InvalidResponse);
        }
        catch (HttpRequestException)
        {
            return DashboardAccessMutationResult<TResponse>.FailureResult(DashboardAccessMutationFailure.Transient);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return DashboardAccessMutationResult<TResponse>.FailureResult(DashboardAccessMutationFailure.Transient);
        }
    }

    private async Task<DashboardAccessMutationResult> SendMutationAsync(
        HttpMethod method,
        string path,
        object body,
        CancellationToken ct,
        bool includeMessage = false)
    {
        try
        {
            using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
            using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? DashboardAccessMutationResult.Success()
                : await ReadMutationFailureAsync(response, ct, includeMessage).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return DashboardAccessMutationResult.FailureResult(DashboardAccessMutationFailure.Transient);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return DashboardAccessMutationResult.FailureResult(DashboardAccessMutationFailure.Transient);
        }
    }

    private async Task<DashboardAccessMutationResult> SendMutationAsync(
        HttpMethod method,
        string path,
        CancellationToken ct,
        bool includeMessage = false)
    {
        try
        {
            using var request = new HttpRequestMessage(method, path);
            using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? DashboardAccessMutationResult.Success()
                : await ReadMutationFailureAsync(response, ct, includeMessage).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return DashboardAccessMutationResult.FailureResult(DashboardAccessMutationFailure.Transient);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return DashboardAccessMutationResult.FailureResult(DashboardAccessMutationFailure.Transient);
        }
    }

    private async Task<DashboardAccessMutationResult<T>> ReadMutationFailureAsync<T>(HttpResponseMessage response, CancellationToken ct, bool includeMessage = false, bool readAnyEngineSentence = false)
    {
        if (await ApprovalResponses.TryReadAsync(response, logger, ct).ConfigureAwait(false) is { } approval)
        {
            return DashboardAccessMutationResult<T>.FailureResult(
                DashboardAccessMutationFailure.ApprovalRequired, response.StatusCode, approval: approval);
        }

        var failure = await ClassifyFailureAsync(response, ct).ConfigureAwait(false);
        // The body can be read once. Calls that opt in want the Engine's sentence, not the names of fields.
        var fields = failure == DashboardAccessMutationFailure.Validation && !readAnyEngineSentence
            ? await ReadValidationFieldNamesAsync(response, ct).ConfigureAwait(false)
            : [];
        var (message, code) = includeMessage ? await ReadPlainProblemAsync(response, failure, ct, readAnyEngineSentence).ConfigureAwait(false) : (null, null);
        return DashboardAccessMutationResult<T>.FailureResult(failure, response.StatusCode, fields, message, code: code);
    }

    private async Task<DashboardAccessMutationResult> ReadMutationFailureAsync(HttpResponseMessage response, CancellationToken ct, bool includeMessage = false, bool readAnyEngineSentence = false)
    {
        if (await ApprovalResponses.TryReadAsync(response, logger, ct).ConfigureAwait(false) is { } approval)
        {
            return DashboardAccessMutationResult.FailureResult(
                DashboardAccessMutationFailure.ApprovalRequired, response.StatusCode, approval: approval);
        }

        var failure = await ClassifyFailureAsync(response, ct).ConfigureAwait(false);
        var fields = failure == DashboardAccessMutationFailure.Validation && !readAnyEngineSentence
            ? await ReadValidationFieldNamesAsync(response, ct).ConfigureAwait(false)
            : [];
        var (message, code) = includeMessage ? await ReadPlainProblemAsync(response, failure, ct, readAnyEngineSentence).ConfigureAwait(false) : (null, null);
        return DashboardAccessMutationResult.FailureResult(failure, response.StatusCode, fields, message, code: code);
    }

    // The Engine's own sentence for a rule refusal (a bad name, a household that still holds people), with the problem body's stable
    // `code` (for example `secure_administrators_first`) next to it so a screen can react to the code instead of the words. Only calls
    // that opt in read it, and only for those two classes of refusal (plus a missing item, a refusal and a failure for calls that
    // opt in), so submitted values are never replayed. A server error's text (a 5xx) is never read: the screen's own plain
    // sentence is shown instead.
    private static async Task<(string? Message, string? Code)> ReadPlainProblemAsync(
        HttpResponseMessage response, DashboardAccessMutationFailure failure, CancellationToken ct, bool readAnyEngineSentence = false)
    {
        var readable = failure is DashboardAccessMutationFailure.Conflict or DashboardAccessMutationFailure.Validation
            || (readAnyEngineSentence
                && failure is DashboardAccessMutationFailure.NotFound or DashboardAccessMutationFailure.Forbidden or DashboardAccessMutationFailure.Failed);
        if (!readable || (int)response.StatusCode >= 500)
        {
            return (null, null);
        }

        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (null, null);
            }

            var message = document.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String
                ? detail.GetString()
                : null;
            var code = document.RootElement.TryGetProperty("code", out var codeElement) && codeElement.ValueKind == JsonValueKind.String
                ? codeElement.GetString()
                : null;
            return (message, code);
        }
        catch (JsonException)
        {
            return (null, null);
        }
        catch (NotSupportedException)
        {
            return (null, null);
        }
        catch (IOException)
        {
            return (null, null);
        }
    }

    // A 403 can mean "not allowed" or "confirm it's you first"; only the second one has a way forward in the UI.
    private static async Task<DashboardAccessMutationFailure> ClassifyFailureAsync(HttpResponseMessage response, CancellationToken ct) =>
        await ConfirmItsYouRequests.IsConfirmItsYouRefusalAsync(response, ct).ConfigureAwait(false)
            ? DashboardAccessMutationFailure.ConfirmItsYou
            : MutationFailure(response.StatusCode);

    private static DashboardAccessMutationFailure MutationFailure(HttpStatusCode statusCode) => statusCode switch
    {
        HttpStatusCode.BadRequest => DashboardAccessMutationFailure.Validation,
        HttpStatusCode.Unauthorized => DashboardAccessMutationFailure.Unauthorized,
        HttpStatusCode.Forbidden => DashboardAccessMutationFailure.Forbidden,
        HttpStatusCode.Conflict => DashboardAccessMutationFailure.Conflict,
        HttpStatusCode.NotFound => DashboardAccessMutationFailure.NotFound,
        HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout => DashboardAccessMutationFailure.Transient,
        _ => DashboardAccessMutationFailure.Failed,
    };

    private static async Task<IReadOnlyList<string>> ReadValidationFieldNamesAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("errors", out var errors)
                || errors.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            return errors.EnumerateObject()
                .Select(property => property.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
        catch (NotSupportedException)
        {
            return [];
        }
        catch (IOException)
        {
            return [];
        }
    }

    private async Task<TResponse?> SendAsync<TRequest, TResponse>(HttpMethod method, string path, TRequest body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<TResponse>(cancellationToken: ct).ConfigureAwait(false)
            : default;
    }

    public async Task<List<DeviceSessionResponse>> GetSessionsAsync(CancellationToken ct = default) =>
        await GetAsync<List<DeviceSessionResponse>>("/auth/sessions", ct).ConfigureAwait(false) ?? [];

    public async Task<bool> RevokeSessionAsync(Guid sessionId, CancellationToken ct = default) =>
        (await RevokeSessionResultAsync(sessionId, ct).ConfigureAwait(false)).Succeeded;

    public async Task<DashboardAccessMutationResult> RevokeSessionResultAsync(Guid sessionId, CancellationToken ct = default)
    {
        var result = await SendMutationAsync(HttpMethod.Delete, $"/auth/sessions/{sessionId:D}", ct).ConfigureAwait(false);
        if (result.Succeeded)
        {
            openScreens?.CloseWhere(screen => screen.SessionId == sessionId);
        }

        return result;
    }

    /// <summary>Signs out every other session of the account; screens open on the kept session stay open.</summary>
    public async Task<DashboardAccessMutationResult<RevokeOtherSessionsResponse>> RevokeOtherSessionsAsync(Guid? accountId, Guid? keepSessionId, CancellationToken ct = default)
    {
        var result = await SendDeleteResponseAsync<RevokeOtherSessionsResponse>("/auth/sessions/others", ct).ConfigureAwait(false);
        // Without both ids the filter would be wider than "my other sessions", so close nothing; the minute check covers it.
        if (result.Succeeded && accountId is { } account && keepSessionId is { } keep)
        {
            openScreens?.CloseWhere(screen => screen.AccountId == account && screen.SessionId != keep);
        }

        return result;
    }

    public async Task<bool> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct = default) =>
        (await ChangePasswordResultAsync(request, ct).ConfigureAwait(false)).Succeeded;

    public Task<DashboardAccessMutationResult> ChangePasswordResultAsync(ChangePasswordRequest request, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Post, "/auth/password/change", request, ct);

    public async Task<IReadOnlyList<string>?> RegenerateRecoveryCodesAsync(CancellationToken ct = default) =>
        (await RegenerateRecoveryCodesResultAsync(ct).ConfigureAwait(false)).Value?.RecoveryCodes;

    public Task<DashboardAccessMutationResult<RecoveryCodesResponse>> RegenerateRecoveryCodesResultAsync(CancellationToken ct = default) =>
        SendMutationAsync<object, RecoveryCodesResponse>(HttpMethod.Post, "/auth/password/recovery-codes", new { }, ct);

    /// <summary>Asks the Engine whether the person signed in or confirmed recently; <c>ConfirmItsYou</c> when they did not.</summary>
    public Task<DashboardAccessMutationResult> CheckRecentSignInAsync(CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Get, "/auth/confirm/recent", ct);

    /// <summary>"Confirm it's you" with the password.</summary>
    public Task<DashboardAccessMutationResult> ConfirmItsYouAsync(ConfirmItsYouRequest request, CancellationToken ct = default) =>
        SendMutationAsync(HttpMethod.Post, "/auth/confirm", request, ct);

    /// <summary>Starts "Confirm it's you" with a passkey: the options the browser needs to ask for it.</summary>
    public Task<DashboardAccessMutationResult<PasskeyOptionsResponse>> GetConfirmPasskeyOptionsAsync(CancellationToken ct = default) =>
        SendMutationAsync<object, PasskeyOptionsResponse>(HttpMethod.Post, "/auth/confirm/passkey-options", new { }, ct);

    /// <summary>Turns the this-computer-only account into a normal one. The Engine answers with the new session.</summary>
    public Task<DashboardAccessMutationResult<AuthSessionResponse>> SecureAccountAsync(SecureAccountRequest request, CancellationToken ct = default) =>
        SendMutationAsync<SecureAccountRequest, AuthSessionResponse>(HttpMethod.Post, "/auth/account/secure", request, ct);

    /// <summary>Wrong-PIN guesses allowed per minute for one target profile, from one kind of place.</summary>
    public const int ProfilePinAttemptsPerMinute = 10;

    /// <param name="request">The profile to switch to and, when it has one, its PIN.</param>
    /// <param name="knownIngress">
    /// Where the signed-in session was last seen (<see cref="DashboardSessionAccessor.LastIngress"/>). Interactive
    /// circuits often have no HttpContext, and without this the caller would be counted as remote.
    /// </param>
    public async Task<DashboardProfileSwitchResult> SwitchProfileAsync(SwitchProfileRequest request, CancellationToken ct = default, string? knownIngress = null)
    {
        // A PIN attempt (the request carries a secret) counts against the target profile, separately for remote and
        // home callers: the Engine locks a profile for remote guessers, and that lock (or a remote guess run) must
        // never use up the allowance home users need to switch into the same profile. Home sessions are not locked
        // out by the Engine, so this is what stops a quick guess run from a signed-in home device.
        if (!string.IsNullOrEmpty(request.Secret)
            && signInLimiter is not null
            && !signInLimiter.TryAcquireKey(
                $"switch-pin:{(IsRemoteCaller(knownIngress) ? "remote" : "home")}:{request.ProfileId:N}",
                ProfilePinAttemptsPerMinute,
                out _))
        {
            return new DashboardProfileSwitchResult(DashboardProfileSwitchStatus.TooManyAttempts);
        }

        using var response = await Client.PostAsJsonAsync("/auth/session/switch-profile", request, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            var session = await response.Content.ReadFromJsonAsync<SessionValidationResponse>(cancellationToken: ct).ConfigureAwait(false);
            return session is null
                ? new DashboardProfileSwitchResult(DashboardProfileSwitchStatus.Failed)
                : new DashboardProfileSwitchResult(DashboardProfileSwitchStatus.Succeeded, session);
        }

        return response.StatusCode switch
        {
            HttpStatusCode.PreconditionRequired => new DashboardProfileSwitchResult(DashboardProfileSwitchStatus.PinRequired),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new DashboardProfileSwitchResult(DashboardProfileSwitchStatus.Forbidden),
            HttpStatusCode.NotFound => new DashboardProfileSwitchResult(DashboardProfileSwitchStatus.NotFound),
            HttpStatusCode.TooManyRequests => new DashboardProfileSwitchResult(DashboardProfileSwitchStatus.TooManyAttempts),
            _ => new DashboardProfileSwitchResult(DashboardProfileSwitchStatus.Failed),
        };
    }

    public async Task<AuthSessionResponse?> CreateExternalSessionAsync(ExternalSessionRequest request, CancellationToken ct = default)
    {
        using var response = await Client.PostAsJsonAsync("/auth/external-session", request, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<AuthSessionResponse>(cancellationToken: ct).ConfigureAwait(false)
            : null;
    }

    /// <summary>
    /// Turns a verified Tuvima ID ticket into a session. Like <see cref="CreateExternalSessionAsync"/>, but an administrator's sign-in without
    /// two-step is refused with plain words the person can act on, which come back in <see cref="TuvimaIdSessionAttempt.RefusalMessage"/>.
    /// </summary>
    public async Task<TuvimaIdSessionAttempt> CreateTuvimaIdSessionAsync(ExternalSessionRequest request, CancellationToken ct = default)
    {
        using var response = await Client.PostAsJsonAsync("/auth/external-session", request, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return new TuvimaIdSessionAttempt(await response.Content.ReadFromJsonAsync<AuthSessionResponse>(cancellationToken: ct).ConfigureAwait(false), null);
        }

        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            var (message, code) = await ReadPlainProblemAsync(response, DashboardAccessMutationFailure.Forbidden, ct, readAnyEngineSentence: true).ConfigureAwait(false);
            if (TuvimaIdMessages.ForRefusal(code, message) is { } plain)
            {
                return new TuvimaIdSessionAttempt(null, plain);
            }
        }

        return new TuvimaIdSessionAttempt(null, null);
    }

    /// <summary>Mints a short-lived live-updates token; a refusal carries the Engine's status and any Retry-After wait.</summary>
    public async Task<IntercomTokenAttempt> GetIntercomTokenAsync(CancellationToken ct = default)
    {
        using var response = await Client.PostAsync("/auth/intercom-token", null, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var retryAfter = response.Headers.RetryAfter is { } header
                ? header.Delta ?? (header.Date - DateTimeOffset.UtcNow)
                : null;
            return new IntercomTokenAttempt(null, response.StatusCode, retryAfter);
        }

        var token = await response.Content.ReadFromJsonAsync<IntercomTokenResponse>(cancellationToken: ct).ConfigureAwait(false);
        return new IntercomTokenAttempt(token, response.StatusCode, null);
    }

    private async Task<TResponse?> GetAsync<TResponse>(string path, CancellationToken ct)
    {
        try
        {
            using var response = await Client.GetAsync(path, ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<TResponse>(cancellationToken: ct).ConfigureAwait(false)
                : default;
        }
        catch (HttpRequestException exception)
        {
            logger?.LogWarning(exception, "Dashboard identity request {Path} could not reach the Engine", path);
            return default;
        }
        catch (OperationCanceledException exception) when (!ct.IsCancellationRequested)
        {
            logger?.LogWarning(exception, "Dashboard identity request {Path} timed out", path);
            return default;
        }
    }
}

public enum DashboardProfileSwitchStatus
{
    Succeeded,
    PinRequired,
    Forbidden,
    NotFound,
    TooManyAttempts,
    Failed,
}

public sealed record DashboardProfileSwitchResult(
    DashboardProfileSwitchStatus Status,
    SessionValidationResponse? Session = null);

/// <summary>How an open screen's sign-in stands after an Engine check.</summary>
public enum SessionCheckStatus
{
    /// <summary>The Engine confirmed the sign-in.</summary>
    Valid,

    /// <summary>The sign-in was revoked, expired or its account was removed or disabled.</summary>
    Revoked,

    /// <summary>A home sign-in seen from outside the home: kept, but unusable from here.</summary>
    WrongPlace,

    /// <summary>The Engine could not say (restart, throttling); nothing is concluded.</summary>
    Unknown,

    /// <summary>The screen has no sign-in to check.</summary>
    NoSession,
}

public sealed record AuthorityRevalidation(DashboardAuthorityResponse? Authority, SessionCheckStatus Status);
