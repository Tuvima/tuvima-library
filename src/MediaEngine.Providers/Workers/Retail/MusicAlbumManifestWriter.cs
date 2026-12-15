using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaEngine.Contracts.Review;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Jobs;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static MediaEngine.Providers.Workers.Retail.RetailAttemptRules;
using static MediaEngine.Providers.Workers.Retail.RetailCandidateRules;

namespace MediaEngine.Providers.Workers.Retail;

/// <summary>
/// Writes an album's track list (from Apple or MusicBrainz) onto the album Work once an album is accepted.
/// </summary>
public sealed class MusicAlbumManifestWriter
{
    private readonly AppleRetailClient _appleClient;
    private readonly ICanonicalValueRepository _canonicalRepo;
    private readonly MusicBrainzReleaseClient _musicBrainzReleaseClient;
    private readonly IEnumerable<IExternalMetadataProvider> _providers;
    private readonly ILogger<RetailMatchWorker> _logger;

    public MusicAlbumManifestWriter(
        AppleRetailClient appleClient,
        ICanonicalValueRepository canonicalRepo,
        MusicBrainzReleaseClient musicBrainzReleaseClient,
        IEnumerable<IExternalMetadataProvider> providers,
        ILogger<RetailMatchWorker> logger)
    {
        _appleClient = appleClient;
        _canonicalRepo = canonicalRepo;
        _musicBrainzReleaseClient = musicBrainzReleaseClient;
        _providers = providers;
        _logger = logger;
    }

    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> MusicAlbumManifestLocks = new();

    internal async Task PersistAcceptedAppleAlbumManifestAsync(
        WorkLineage lineage,
        IReadOnlyDictionary<string, string> hints,
        IReadOnlyDictionary<string, string> bridgeIds,
        string providerName,
        CancellationToken ct)
    {
        var rootValues = await _canonicalRepo.GetByEntityAsync(lineage.TargetForParentScope, ct)
            .ConfigureAwait(false);
        var collectionId = bridgeIds.GetValueOrDefault(BridgeIdKeys.AppleMusicCollectionId)
            ?? rootValues.FirstOrDefault(value =>
                string.Equals(value.Key, BridgeIdKeys.AppleMusicCollectionId, StringComparison.OrdinalIgnoreCase))?.Value;
        if (string.IsNullOrWhiteSpace(collectionId))
        {
            return;
        }

        var appleProvider = _providers.FirstOrDefault(provider =>
            string.Equals(provider.Name, providerName, StringComparison.OrdinalIgnoreCase));
        if (appleProvider is null)
        {
            return;
        }

        await PersistAppleAlbumManifestAsync(
                lineage,
                collectionId,
                hints.GetValueOrDefault(MetadataFieldConstants.Album),
                GetMusicCreatorHint(hints),
                appleProvider.ProviderId,
                ct)
            .ConfigureAwait(false);
    }

    // Reuse only an exact, still-current release. The album title is a consistency check, never a cache key.
    internal async Task<IReadOnlyList<ProviderClaim>?> TryReadTrackAsync(
        WorkLineage lineage, IReadOnlyDictionary<string, string> hints, CancellationToken ct)
    {
        var taggedRelease = hints.GetValueOrDefault(BridgeIdKeys.MusicBrainzReleaseId);
        var albumValues = await _canonicalRepo.GetByEntityAsync(lineage.TargetForParentScope, ct).ConfigureAwait(false);
        var rootRelease = albumValues.FirstOrDefault(v => v.Key == BridgeIdKeys.MusicBrainzReleaseId)?.Value;
        if (!Guid.TryParse(taggedRelease ?? rootRelease, out var id) || id == Guid.Empty)
        {
            return null;
        }

        if (rootRelease is not null && !string.Equals(rootRelease, id.ToString("D"), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var manifest = albumValues.FirstOrDefault(v => v.Key == MetadataFieldConstants.ChildEntitiesJson
            && v.WinningProviderId == WellKnownProviders.MusicBrainz && !v.IsConflicted);
        var releaseId = id.ToString("D");
        var lifetime = _musicBrainzReleaseClient.CacheHours;
        if (manifest is not null && lifetime > 0 && manifest.LastScoredAt.AddHours(lifetime) > DateTimeOffset.UtcNow)
        {
            return MatchTrack(manifest.Value, releaseId, hints);
        }

        // Recording-only hints cannot authorize an unverified album choice.
        if (taggedRelease is null)
        {
            return null;
        }

        var release = await _musicBrainzReleaseClient.FetchReleaseAsync(releaseId, ct).ConfigureAwait(false);
        return release is null ? null : MatchTrack(release.ManifestJson, releaseId, hints);
    }

    internal static IReadOnlyList<ProviderClaim>? MatchTrack(string manifestJson, string releaseId,
        IReadOnlyDictionary<string, string> hints)
    {
        static string? Value(JsonElement row, string key) =>
            row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        static bool Same(string? a, string? b) =>
            !string.IsNullOrWhiteSpace(a) && string.Equals(a.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
        static bool Conflicts(string? evidence, string? actual) => !string.IsNullOrWhiteSpace(evidence) && !Same(evidence, actual);

        if (!MusicBrainzAlbumManifestJson.IsCompleteForRelease(manifestJson, releaseId)
            || !int.TryParse(hints.GetValueOrDefault(MetadataFieldConstants.TrackNumber), out var position) || position < 1)
        {
            return null;
        }

        using var document = JsonDocument.Parse(manifestJson);
        var album = document.RootElement;
        var albumTitle = Value(album, "album");
        var albumArtist = Value(album, "artist");
        var group = Value(album, "release_group_id");
        var taggedAlbum = hints.GetValueOrDefault(MetadataFieldConstants.Album);
        if (albumTitle is null || albumArtist is null
            || !MusicAlbumIdentity.IsSameTrackList(taggedAlbum, albumTitle)
            || hints.TryGetValue(MetadataFieldConstants.DiscCount, out var discs)
                && int.TryParse(discs, out var expectedDiscs)
                && album.GetProperty("tracks").EnumerateArray().Select(t => t.GetProperty("disc_number").GetInt32()).Distinct().Count() != expectedDiscs
            || Conflicts(hints.GetValueOrDefault("album_artist"), albumArtist)
            || Conflicts(hints.GetValueOrDefault(BridgeIdKeys.MusicBrainzReleaseGroupId), group)
            || Conflicts(hints.GetValueOrDefault(BridgeIdKeys.MusicBrainzReleaseId), releaseId)
            || !string.IsNullOrWhiteSpace(hints.GetValueOrDefault(BridgeIdKeys.Isrc)))
        {
            return null;
        }

        var tracks = album.GetProperty("tracks").EnumerateArray().ToArray();
        var discText = hints.GetValueOrDefault(MetadataFieldConstants.DiscNumber);
        if (discText is null && tracks.All(t => t.TryGetProperty("disc_number", out var number) && number.TryGetInt32(out var n) && n == 1))
        {
            discText = "1";
        }

        if (!int.TryParse(discText, out var disc) || disc < 1)
        {
            return null;
        }

        var matches = tracks.Where(track => track.TryGetProperty("disc_number", out var medium)
            && medium.TryGetInt32(out var d) && d == disc && track.GetProperty("track_number").GetInt32() == position).Take(2).ToArray();
        if (matches.Length != 1)
        {
            return null;
        }

        var track = matches[0];
        var title = Value(track, "title");
        var artist = Value(track, "artist");
        var recording = Value(track, BridgeIdKeys.MusicBrainzRecordingId);
        var taggedRecording = hints.GetValueOrDefault(BridgeIdKeys.MusicBrainzRecordingId);
        var releaseTrack = Value(track, "musicbrainz_release_track_id");
        if (title is null || artist is null || !Guid.TryParse(recording, out _) || !Guid.TryParse(group, out _)
            || !Same(hints.GetValueOrDefault(MetadataFieldConstants.Title), title)
            || !Same(GetMusicCreatorHint(hints), artist)
            || Conflicts(taggedRecording, recording)
            || Conflicts(hints.GetValueOrDefault("musicbrainz_release_track_id"), releaseTrack))
        {
            return null;
        }

        if (TryGetDurationSeconds(hints, out var duration))
        {
            if (!track.TryGetProperty("duration_seconds", out var seconds)
                || !seconds.TryGetDouble(out var length) || Math.Abs(duration - length) > 3)
            {
                return null;
            }
        }
        else if (taggedRecording is null && hints.GetValueOrDefault(BridgeIdKeys.MusicBrainzReleaseId) is null)
        {
            return null;
        }

        // Return only this recording's credits. The regular scoring and acceptance path still decides.
        var claims = new List<ProviderClaim>
        {
            new(MetadataFieldConstants.Title, title, 0.8),
            new(MetadataFieldConstants.Artist, artist, 0.84),
            new(MetadataFieldConstants.Author, artist, 0.8),
            new("album_artist", albumArtist, 0.82),
            new(MetadataFieldConstants.Album, albumTitle, 0.75),
            new(BridgeIdKeys.MusicBrainzRecordingId, recording!, 1),
            new(BridgeIdKeys.MusicBrainzReleaseId, releaseId, 1),
            new(BridgeIdKeys.MusicBrainzReleaseGroupId, group!, 1),
            new(MetadataFieldConstants.TrackNumber, position.ToString(CultureInfo.InvariantCulture), 1),
            new(MetadataFieldConstants.DiscNumber, disc.ToString(CultureInfo.InvariantCulture), 1),
        };
        if (Value(album, "release_date") is { Length: >= 4 } date)
        {
            claims.Add(new(MetadataFieldConstants.Year, date[..4], 0.85));
        }

        if (track.TryGetProperty("duration_seconds", out var time) && time.TryGetDouble(out var measured))
        {
            claims.Add(new("duration_sec", measured.ToString(CultureInfo.InvariantCulture), 1));
        }

        if (Value(track, "artist_mbids") is { Length: > 0 } artists)
        {
            claims.Add(new("artist_mbids", artists, 0.84));
        }

        if (Guid.TryParse(releaseTrack, out _))
        {
            claims.Add(new("musicbrainz_release_track_id", releaseTrack!, 1));
        }

        if (album.TryGetProperty("has_front", out var front) && front.ValueKind == JsonValueKind.True)
        {
            claims.Add(new(MetadataFieldConstants.CoverUrl, $"https://coverartarchive.org/release/{releaseId}/front-1200", 0.9));
        }

        return claims;
    }

    internal async Task PersistAcceptedMusicBrainzAlbumManifestAsync(
        WorkLineage lineage,
        IReadOnlyDictionary<string, string> bridgeIds,
        CancellationToken ct)
    {
        if (!bridgeIds.TryGetValue(BridgeIdKeys.MusicBrainzReleaseId, out var trackReleaseId)
            || string.IsNullOrWhiteSpace(trackReleaseId))
        {
            return;
        }

        var rootWorkId = lineage.TargetForParentScope;
        var albumLock = MusicAlbumManifestLocks.GetOrAdd(rootWorkId, static _ => new SemaphoreSlim(1, 1));
        await albumLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var rootValues = await _canonicalRepo.GetByEntityAsync(rootWorkId, ct).ConfigureAwait(false);

            // The album's agreed release (SharedParentIdentity) can differ from the one this track's own
            // lookup chose, and a sibling may have changed it since this job read it: the manifest follows
            // the album, whichever track gets here last.
            var releaseId = rootValues.FirstOrDefault(value =>
                    string.Equals(value.Key, BridgeIdKeys.MusicBrainzReleaseId, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(value.Value))?.Value
                ?? trackReleaseId;
            var existingManifest = rootValues.FirstOrDefault(value =>
                string.Equals(value.Key, MetadataFieldConstants.ChildEntitiesJson, StringComparison.OrdinalIgnoreCase));
            if (existingManifest is not null && _musicBrainzReleaseClient.CacheHours > 0
                && existingManifest.LastScoredAt.AddHours(_musicBrainzReleaseClient.CacheHours) > DateTimeOffset.UtcNow
                && MusicBrainzAlbumManifestJson.IsCompleteForRelease(existingManifest.Value, releaseId))
            {
                return;
            }

            var release = await _musicBrainzReleaseClient.FetchReleaseAsync(releaseId, ct).ConfigureAwait(false);
            if (release is null)
            {
                return;
            }

            var values = new List<CanonicalValue>
            {
                new()
                {
                    EntityId = rootWorkId,
                    Key = MetadataFieldConstants.ChildEntitiesJson,
                    Value = release.ManifestJson,
                    LastScoredAt = DateTimeOffset.UtcNow,
                    WinningProviderId = WellKnownProviders.MusicBrainz,
                },
                new()
                {
                    EntityId = rootWorkId,
                    Key = MetadataFieldConstants.TrackCount,
                    Value = release.TrackCount.ToString(CultureInfo.InvariantCulture),
                    LastScoredAt = DateTimeOffset.UtcNow,
                    WinningProviderId = WellKnownProviders.MusicBrainz,
                },
                new()
                {
                    EntityId = rootWorkId,
                    Key = BridgeIdKeys.MusicBrainzReleaseId,
                    Value = release.ReleaseId,
                    LastScoredAt = DateTimeOffset.UtcNow,
                    WinningProviderId = WellKnownProviders.MusicBrainz,
                },
            };

            var hasRemoteCover = rootValues.Any(value =>
                (value.Key is MetadataFieldConstants.Cover or MetadataFieldConstants.CoverUrl)
                && Uri.TryCreate(value.Value, UriKind.Absolute, out var address)
                && address.Scheme is "http" or "https");
            // Keep a local display URL intact while making the release art available to the cover pass.
            if (!hasRemoteCover && !string.IsNullOrWhiteSpace(release.CoverUrl))
            {
                values.Add(new CanonicalValue
                {
                    EntityId = rootWorkId,
                    Key = rootValues.Any(row => row.Key == MetadataFieldConstants.CoverUrl)
                        ? MetadataFieldConstants.Cover
                        : MetadataFieldConstants.CoverUrl,
                    Value = release.CoverUrl,
                    LastScoredAt = DateTimeOffset.UtcNow,
                    WinningProviderId = WellKnownProviders.MusicBrainz,
                });
            }

            await _canonicalRepo.UpsertBatchAsync(values, ct).ConfigureAwait(false);
            _logger.LogInformation(
                "Music: persisted exact {TrackCount}-track MusicBrainz release manifest {ReleaseId} on root work {RootWorkId}",
                release.TrackCount,
                release.ReleaseId,
                rootWorkId);
        }
        finally
        {
            albumLock.Release();
        }
    }

    internal async Task PersistAppleAlbumManifestAsync(
        WorkLineage lineage,
        string collectionId,
        string? album,
        string? artist,
        Guid providerId,
        CancellationToken ct,
        IReadOnlyList<JsonNode>? knownTracks = null)
    {
        var rootWorkId = lineage.TargetForParentScope;
        var albumLock = MusicAlbumManifestLocks.GetOrAdd(rootWorkId, static _ => new SemaphoreSlim(1, 1));
        await albumLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var rootValues = await _canonicalRepo.GetByEntityAsync(rootWorkId, ct).ConfigureAwait(false);
            var existingManifest = rootValues.FirstOrDefault(value =>
                string.Equals(value.Key, MetadataFieldConstants.ChildEntitiesJson, StringComparison.OrdinalIgnoreCase))?.Value;
            if (AppleAlbumManifestJson.IsCompleteForCollection(existingManifest, collectionId))
            {
                return;
            }

            var tracks = knownTracks
                ?? await _appleClient.FetchAlbumTracksAsync(collectionId, "us", "en", ct).ConfigureAwait(false);
            if (tracks.Count == 0)
            {
                return;
            }

            var manifest = AppleAlbumManifestJson.Build(tracks, collectionId, album, artist);
            var trackCount = tracks.Count(track => !string.IsNullOrWhiteSpace(track["trackName"]?.GetValue<string>()));
            if (trackCount == 0)
            {
                return;
            }

            await _canonicalRepo.UpsertBatchAsync(
                [
                    new CanonicalValue
                    {
                        EntityId = rootWorkId,
                        Key = MetadataFieldConstants.ChildEntitiesJson,
                        Value = manifest,
                        LastScoredAt = DateTimeOffset.UtcNow,
                        WinningProviderId = providerId,
                    },
                    new CanonicalValue
                    {
                        EntityId = rootWorkId,
                        Key = MetadataFieldConstants.TrackCount,
                        Value = trackCount.ToString(CultureInfo.InvariantCulture),
                        LastScoredAt = DateTimeOffset.UtcNow,
                        WinningProviderId = providerId,
                    },
                    new CanonicalValue
                    {
                        EntityId = rootWorkId,
                        Key = BridgeIdKeys.AppleMusicCollectionId,
                        Value = collectionId,
                        LastScoredAt = DateTimeOffset.UtcNow,
                        WinningProviderId = providerId,
                    },
                ],
                ct).ConfigureAwait(false);

            _logger.LogInformation(
                "Music: persisted {TrackCount}-track Apple album manifest for '{Artist}' / '{Album}' on root work {RootWorkId}",
                trackCount,
                artist ?? "(unknown artist)",
                album ?? "(unknown album)",
                rootWorkId);
        }
        finally
        {
            albumLock.Release();
        }
    }
}
