using MediaEngine.Api.Security;
using MediaEngine.Application.Activity;
using MediaEngine.Application.Display;
using MediaEngine.Application.Playback;
using MediaEngine.Application.Security;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Activity;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Playback;
using MediaEngine.Storage.Display;

namespace MediaEngine.Api.Services.Playback;

public sealed class PlaybackTelemetryLifecycleService(
    IHttpContextAccessor http,
    PlayerCatalogueScope catalogue,
    IPlaybackTelemetryRepository repository,
    IClientAuthorizationRepository clients,
    IIdentityRepository identities,
    PersonalActivityRecorder activity,
    TimeProvider clock,
    PlaybackActivityRegistry playing,
    IVaultLibraryRepository vaultLibraries)
{
    public async Task<PlaybackTelemetryTransition?> CloseAsync(
        Guid playerSessionId,
        string reason,
        CancellationToken ct)
    {
        var transition = await repository.CloseAsync(playerSessionId, clock.GetUtcNow(), reason, ct).ConfigureAwait(false);
        if (transition is not null)
        {
            await activity.RecordClosedAsync([transition], ct).ConfigureAwait(false);
        }

        // The session is over, so it no longer counts as someone watching (playing-now spec D6).
        playing.CloseWatch(playerSessionId);

        return transition;
    }

    /// <summary>A player said it closed this film: it stops counting as a viewer at once, so the film's conversions stop.</summary>
    public async Task NotePlayerClosedAsync(Guid profileId, Guid assetId, CancellationToken ct)
    {
        if (http.HttpContext is not { } context)
        {
            return;
        }

        var authority = await context.RequestServices.GetRequiredService<IRequestAuthorityResolver>()
            .ResolveAsync(context, ct).ConfigureAwait(false);
        playing.ClosePlayersOf(profileId, assetId, authority.DeviceId ?? authority.SessionId);
    }

    public async Task<IReadOnlyList<PlaybackTelemetryTransition>> ObserveAsync(
        Guid playerSessionId,
        Guid assetId,
        string state,
        double positionSeconds,
        double? durationSeconds,
        long? sequence,
        double playbackRate,
        bool isExplicitSeek,
        bool hasPlaybackEnded,
        string? completionReason,
        string? client,
        PlaybackConnectionContextDto? connection,
        CancellationToken ct)
    {
        if (http.HttpContext is not { } context)
        {
            throw new PlayerResourceDeniedException();
        }

        var authority = await context.RequestServices.GetRequiredService<IRequestAuthorityResolver>()
            .ResolveAsync(context, ct).ConfigureAwait(false);
        if (AuthorityValidity.ValidateHuman(authority) is not null ||
            authority.AccountId is not { } accountId || authority.ActiveProfileId is not { } profileId)
        {
            throw new PlayerResourceDeniedException();
        }

        var asset = await catalogue.RequireAssetContextAsync(assetId, ct).ConfigureAwait(false);
        if (!Guid.TryParse(asset.LibraryId, out var libraryId) || libraryId == Guid.Empty)
        {
            throw new PlayerResourceDeniedException();
        }

        var feature = FeatureFor(asset.MediaType);
        if (feature == default)
        {
            throw new PlayerResourceDeniedException();
        }

        var clientFacts = await ClientFactsAsync(authority, client, ct).ConfigureAwait(false);
        // The current player heartbeat does not carry a server-attested record of
        // the transport that was actually selected. A manifest recommendation or
        // source probe is not an observed delivery fact, so these values remain
        // explicitly unknown until the stream host supplies trusted telemetry.
        var delivery = new PlaybackDeliveryFacts(
            PlaybackTelemetryDeliveryModes.Unknown,
            ConnectionType: PlaybackConnectionTypes.Unknown);
        var observation = new PlaybackTelemetryObservation(
            playerSessionId, accountId, profileId, authority.ApplicationId, clientFacts.DeviceId,
            authority.SessionId, assetId, libraryId, feature, asset.MediaType, state,
            clock.GetUtcNow(), positionSeconds, durationSeconds, sequence, playbackRate,
            isExplicitSeek, hasPlaybackEnded, completionReason, delivery, clientFacts.Facts);
        var transitions = await repository.ObserveAsync(observation, ct).ConfigureAwait(false);
        // The person's own activity record follows the session; it is best effort and never fails playback.
        // The light asset row above carries ids only; a new session's record keeps the title, so it gets the full row.
        var shown = transitions.Any(transition => transition.WasCreated) ? await catalogue.DisplayContextAsync(asset, ct).ConfigureAwait(false) : asset;
        await activity.RecordPlaybackAsync(transitions, shown, clientFacts.Device, ct).ConfigureAwait(false);
        foreach (var transition in transitions)
        {
            playing.RecordInterval(transition);
        }

        await NoteWatchAsync(transitions, shown, clientFacts.Device.Name, ct).ConfigureAwait(false);
        return transitions;
    }

    /// <summary>
    /// A player asked for this video's manifest: the Engine records who and what from the request itself, so Playing now shows the title,
    /// person and device even when the player's own reports do not arrive. Best effort: it never fails playback.
    /// </summary>
    public async Task NoteManifestRequestAsync(Guid assetId, string? client, CancellationToken ct)
    {
        if (http.HttpContext is not { } context)
        {
            return;
        }

        var authority = await context.RequestServices.GetRequiredService<IRequestAuthorityResolver>()
            .ResolveAsync(context, ct).ConfigureAwait(false);
        if (AuthorityValidity.ValidateHuman(authority) is not null ||
            authority.AccountId is not { } accountId || authority.ActiveProfileId is not { } profileId)
        {
            return;
        }

        var asset = await catalogue.RequireAssetContextAsync(assetId, ct).ConfigureAwait(false);
        if (FeatureFor(asset.MediaType) != AccountFeatureId.Watch)
        {
            return;
        }

        var shown = await catalogue.DisplayContextAsync(asset, ct).ConfigureAwait(false);
        var clientFacts = await ClientFactsAsync(authority, client, ct).ConfigureAwait(false);
        var isVault = !string.IsNullOrWhiteSpace(shown.LibraryId)
            && (await vaultLibraries.GetIdsAsync(ct).ConfigureAwait(false)).Contains(shown.LibraryId);
        var episode = !string.IsNullOrWhiteSpace(shown.ShowName) && !string.IsNullOrWhiteSpace(shown.SeasonNumber) && !string.IsNullOrWhiteSpace(shown.EpisodeNumber)
            ? $"{shown.ShowName} · S{shown.SeasonNumber}E{shown.EpisodeNumber}"
            : null;
        var now = clock.GetUtcNow();
        var clientId = authority.DeviceId ?? authority.SessionId;
        playing.ObserveEngineWatch(new WatchEntry(
            PlaybackActivityRegistry.EngineWatchId(profileId, assetId, clientId), assetId, accountId, profileId, clientFacts.DeviceId, clientFacts.Device.Name,
            shown.Title, episode, shown.CoverSmallUrl ?? shown.CoverUrl, isVault, PlaybackTelemetryStates.Playing,
            0, null, now, now)
        { ClientId = clientId });
    }

    /// <summary>Tells the live Playing now list about this session. Best effort: it never fails playback.</summary>
    private async Task NoteWatchAsync(
        IReadOnlyList<PlaybackTelemetryTransition> transitions,
        DisplayWorkRow shown,
        string? deviceName,
        CancellationToken ct)
    {
        if (FeatureFor(shown.MediaType) != AccountFeatureId.Watch)
        {
            return;
        }

        foreach (var transition in transitions)
        {
            var session = transition.Session;
            if (transition.WasIgnored || session.AssetId is not { } assetId)
            {
                continue;
            }

            if (session.State is PlaybackTelemetryStates.Stopped or PlaybackTelemetryStates.Completed)
            {
                playing.CloseWatch(session.PlayerSessionId);
                continue;
            }

            var isVault = !string.IsNullOrWhiteSpace(shown.LibraryId)
                && (await vaultLibraries.GetIdsAsync(ct).ConfigureAwait(false)).Contains(shown.LibraryId);
            var episode = !string.IsNullOrWhiteSpace(shown.ShowName) && !string.IsNullOrWhiteSpace(shown.SeasonNumber) && !string.IsNullOrWhiteSpace(shown.EpisodeNumber)
                ? $"{shown.ShowName} · S{shown.SeasonNumber}E{shown.EpisodeNumber}"
                : null;
            playing.ObserveWatch(new WatchEntry(
                session.PlayerSessionId, assetId, session.AccountId, session.ProfileId, session.DeviceId, deviceName,
                shown.Title, episode, shown.CoverSmallUrl ?? shown.CoverUrl, isVault, session.State,
                session.LastPositionSeconds, session.DurationSeconds, session.StartedAt, session.LastObservedAt)
            {
                Client = $"{session.Client.Name} {session.Client.Version}".Trim(),
                Connection = session.Delivery.ConnectionType,
                ClientId = session.DeviceId ?? session.AuthoritySessionId,
            });
        }
    }

    private async Task<(PlaybackClientFacts Facts, Guid? DeviceId, PersonalActivityDevice Device)> ClientFactsAsync(
        RequestAuthority authority,
        string? fallbackClient,
        CancellationToken ct)
    {
        if (authority.DeviceId is { } deviceId)
        {
            var device = await clients.GetDeviceAsync(deviceId, ct).ConfigureAwait(false);
            if (device is not null && device.AccountId == authority.AccountId &&
                device.ProfileId == authority.ActiveProfileId && device.ApplicationId == authority.ApplicationId)
            {
                return (new(device.ClientName, device.ClientVersion), device.Id,
                    new PersonalActivityDevice(device.DeviceName, device.DeviceClass));
            }
        }
        if (authority.SessionId is { } sessionId)
        {
            var session = await identities.GetSessionByIdAsync(sessionId, ct).ConfigureAwait(false);
            if (session is not null && session.AccountId == authority.AccountId && session.ActiveProfileId == authority.ActiveProfileId)
            {
                return (new(session.Client, null), null, new PersonalActivityDevice(session.Client, "web"));
            }
        }
        var fallback = string.IsNullOrWhiteSpace(fallbackClient) ? null : fallbackClient;
        return (new(fallback, null), null, new PersonalActivityDevice(fallback, null));
    }

    private static AccountFeatureId FeatureFor(string mediaType) =>
        DisplayMediaRules.IsReadKind(mediaType) ? AccountFeatureId.Read :
        DisplayMediaRules.IsWatchKind(mediaType) ? AccountFeatureId.Watch :
        DisplayMediaRules.IsListenKind(mediaType) ? AccountFeatureId.Listen :
        default;
}
