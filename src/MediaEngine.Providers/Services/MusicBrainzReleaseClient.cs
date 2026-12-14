using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Providers.Services;

public sealed record MusicBrainzAlbumRelease(
    string ReleaseId,
    string ManifestJson,
    int TrackCount,
    string? CoverUrl);

/// <summary>
/// Resolves the exact MusicBrainz release selected during track identification.
/// Album manifests must use this release identity rather than repeat a looser
/// title search that can drift to a compilation or expanded edition.
/// </summary>
public sealed partial class MusicBrainzReleaseClient(
    IHttpClientFactory httpFactory,
    IProviderRateLimiterCoordinator rateLimiter,
    ILogger<MusicBrainzReleaseClient> logger,
    IProviderResponseCacheRepository responseCache,
    IPipelineExecutionSnapshotProvider? configurationSnapshots = null)
{
    // Fetch the whole release once. Concurrent sibling requests share the same operation.
    // A caller can cancel its wait without discarding another track's response.
    private readonly SharedWalkMemo<JsonNode?> _pending = new(TimeSpan.Zero);

    internal int CacheHours => configurationSnapshots?.Current.Providers
        .FirstOrDefault(provider => string.Equals(provider.Name, "musicbrainz", StringComparison.OrdinalIgnoreCase))?.CacheTtlHours ?? 0;

    private async Task<JsonNode?> ReadReleaseAsync(string id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var url = ReleaseDetailUrl(id);
        var hours = CacheHours;
        if (hours > 0 && _kept.TryGetValue(url, out var kept) && kept.Expires > DateTimeOffset.UtcNow)
        {
            return kept.Json;
        }

        var key = $"{url}|{hours}";
        return await _pending.GetAsync(key, LoadAsync, static _ => false, ct).ConfigureAwait(false);

        async Task<JsonNode?> LoadAsync(CancellationToken token)
        {
            var hash = Hashing.Sha256Hex(url);
            var cacheKey = $"musicbrainz:exact-release:v1:{hours}:{hash}";
            if (hours > 0)
            {
                try
                {
                    var cached = await responseCache.FindAsync(cacheKey, token).ConfigureAwait(false);
                    if (cached?.ExpiresAt is { } expires && expires > DateTimeOffset.UtcNow
                        && JsonNode.Parse(cached.ResponseJson) is { } saved && IsCompleteResponse(saved, id))
                    {
                        KeepRelease(saved, expires);
                        return saved;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "MusicBrainz release cache read failed for {ReleaseId}", id);
                }
            }

            var json = await GetJsonAsync(url, token, keep: false).ConfigureAwait(false);
            if (json is null || hours <= 0 || !IsCompleteResponse(json, id))
            {
                return json;
            }

            token.ThrowIfCancellationRequested();
            KeepRelease(json, DateTimeOffset.UtcNow.AddHours(hours));
            try
            {
                await responseCache.UpsertAsync(cacheKey, WellKnownProviders.MusicBrainz.ToString("D"),
                    hash, json.ToJsonString(), null, hours, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "MusicBrainz release cache write failed for {ReleaseId}", id);
            }
            return json;
        }

        void KeepRelease(JsonNode answer, DateTimeOffset expiry)
        {
            if (_kept.Count >= MaxKeptAnswers)
            {
                _kept.Clear();
            }

            _kept[url] = (expiry, answer);
        }
    }

    private static bool IsCompleteResponse(JsonNode json, string id)
    {
        if (json is not JsonObject || !string.Equals(Text(json, "id"), id, StringComparison.OrdinalIgnoreCase)
            || json["media"] is not JsonArray { Count: > 0 } media)
        {
            return false;
        }

        var count = 0;
        var discs = new HashSet<int>();
        foreach (var medium in media)
        {
            if (medium is not JsonObject || medium["tracks"] is not JsonArray { Count: > 0 } tracks
                || !discs.Add(Whole(medium, "position") ?? 1)
                || Whole(medium, "track-count") is { } expected && expected != tracks.Count)
            {
                return false;
            }

            var positions = new HashSet<int>();
            foreach (var track in tracks)
            {
                if (track is not JsonObject || (Text(track, "title") ?? Text(track["recording"], "title")) is null
                    || Whole(track, "position") is not { } position || position < 1 || !positions.Add(position))
                {
                    return false;
                }
            }
            count += tracks.Count;
        }
        return Whole(json, "track-count") is not { } total || total == count;
    }

    public async Task<MusicBrainzAlbumRelease?> FetchReleaseAsync(string releaseId, CancellationToken ct)
    {
        if (!Guid.TryParse(releaseId, out var parsedReleaseId))
        {
            return null;
        }

        var id = parsedReleaseId.ToString("D", CultureInfo.InvariantCulture);
        var release = await ReadReleaseAsync(id, ct).ConfigureAwait(false);
        return release is not null && IsCompleteResponse(release, id) ? BuildRelease(release, id) : null;
    }

    public static MusicBrainzAlbumRelease? BuildRelease(
        JsonNode? release,
        string expectedReleaseId)
    {
        if (release is null)
        {
            return null;
        }

        var releaseId = release["id"]?.GetValue<string>();
        if (!string.Equals(releaseId, expectedReleaseId, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var tracks = new JsonArray();
        var globalOrdinal = 0;
        var media = release["media"]?.AsArray();
        if (media is null)
        {
            return null;
        }

        foreach (var medium in media
                     .Where(node => node is not null)
                     .OrderBy(node => node!["position"]?.GetValue<int?>() ?? int.MaxValue))
        {
            var discNumber = medium!["position"]?.GetValue<int?>() ?? 1;
            var mediumTracks = medium["tracks"]?.AsArray();
            if (mediumTracks is null)
            {
                continue;
            }

            foreach (var track in mediumTracks
                         .Where(node => node is not null)
                         .OrderBy(node => node!["position"]?.GetValue<int?>() ?? int.MaxValue))
            {
                var title = track!["title"]?.GetValue<string>()
                    ?? track["recording"]?["title"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(title))
                {
                    continue;
                }

                globalOrdinal++;
                var trackNumber = track["position"]?.GetValue<int?>() ?? globalOrdinal;
                var durationMillis = track["length"]?.GetValue<long?>()
                    ?? track["recording"]?["length"]?.GetValue<long?>();
                var item = new JsonObject
                {
                    ["title"] = title,
                    ["ordinal"] = globalOrdinal,
                    ["track_number"] = trackNumber,
                    ["disc_number"] = discNumber,
                    ["source"] = "musicbrainz",
                };

                var credits = track["artist-credit"] as JsonArray ?? track["recording"]?["artist-credit"] as JsonArray;
                item["artist"] = ReadArtistCredit(credits);
                if (credits is not null)
                {
                    item["artist_mbids"] = string.Join("; ", credits.Select(credit => Text(credit?["artist"], "id"))
                        .Where(value => Guid.TryParse(value, out _)));
                }

                // A release Track has its own MBID, distinct from the Recording
                // MBID. Preserve it so reviewed pairing never has to pretend a
                // disc/position tuple is a provider-issued identifier.
                if (Guid.TryParse(track["id"]?.GetValue<string>(), out var trackId))
                {
                    item["musicbrainz_release_track_id"] = trackId.ToString("D", CultureInfo.InvariantCulture);
                }

                if (durationMillis is > 0)
                {
                    item["duration_seconds"] = Math.Round(durationMillis.Value / 1000d, 3);
                }

                var recordingId = track["recording"]?["id"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(recordingId))
                {
                    item["musicbrainz_recording_id"] = recordingId;
                }

                tracks.Add(item);
            }
        }

        if (tracks.Count == 0)
        {
            return null;
        }

        var albumTitle = release["title"]?.GetValue<string>();
        var artist = ReadArtistCredit(release["artist-credit"]?.AsArray());
        var manifest = new JsonObject
        {
            ["schema"] = "music_album_tracks_v1",
            ["source"] = MusicBrainzAlbumManifestJson.Source,
            ["provider_collection_id"] = releaseId,
            ["album"] = albumTitle,
            ["release_group_id"] = Text(release["release-group"], "id"),
            ["release_date"] = Text(release, "date"),
            ["has_front"] = release["cover-art-archive"]?["front"]?.GetValue<bool?>() == true,
            ["artist"] = artist,
            ["tracks"] = tracks,
        }.ToJsonString();

        var hasFrontCover =
            release["cover-art-archive"]?["front"]?.GetValue<bool?>() == true;
        var coverUrl = hasFrontCover
            ? $"https://coverartarchive.org/release/{releaseId}/front-1200"
            : null;

        return new MusicBrainzAlbumRelease(releaseId!, manifest, tracks.Count, coverUrl);
    }

    private static string? ReadArtistCredit(JsonArray? credits)
    {
        if (credits is null)
        {
            return null;
        }

        var parts = credits
            .Where(node => node is not null)
            .Select(node =>
                (node!["name"]?.GetValue<string>()
                 ?? node["artist"]?["name"]?.GetValue<string>()
                 ?? string.Empty)
                + (node["joinphrase"]?.GetValue<string>() ?? string.Empty))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToList();

        return parts.Count == 0 ? null : string.Concat(parts);
    }
}

public static class MusicBrainzAlbumManifestJson
{
    public const string Source = "musicbrainz_release";

    public static bool IsCompleteForRelease(string? json, string? releaseId = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!root.TryGetProperty("source", out var source)
                || !string.Equals(source.GetString(), Source, StringComparison.OrdinalIgnoreCase)
                || !root.TryGetProperty("provider_collection_id", out var providerCollection)
                || string.IsNullOrWhiteSpace(providerCollection.GetString())
                || (!string.IsNullOrWhiteSpace(releaseId)
                    && !string.Equals(
                        providerCollection.GetString(),
                        releaseId,
                        StringComparison.OrdinalIgnoreCase))
                || !root.TryGetProperty("tracks", out var tracks)
                || tracks.ValueKind != JsonValueKind.Array
                || tracks.GetArrayLength() == 0)
            {
                return false;
            }

            return tracks.EnumerateArray().All(track =>
                track.TryGetProperty("title", out var title)
                && !string.IsNullOrWhiteSpace(title.GetString())
                && TryReadPositiveInt(track, "ordinal")
                && TryReadPositiveInt(track, "track_number"));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Returns whether an exact MusicBrainz release manifest contains a recording.
    /// A null result means the manifest is not a usable MusicBrainz release manifest;
    /// callers can distinguish unavailable evidence from a confirmed mismatch.
    /// </summary>
    public static bool? ContainsRecording(string? json, string? recordingId)
    {
        if (string.IsNullOrWhiteSpace(json)
            || string.IsNullOrWhiteSpace(recordingId)
            || !IsCompleteForRelease(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var tracks = document.RootElement.GetProperty("tracks");
            return tracks.EnumerateArray().Any(track =>
                track.TryGetProperty("musicbrainz_recording_id", out var candidate)
                && string.Equals(candidate.GetString(), recordingId, StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryReadPositiveInt(JsonElement element, string propertyName)
        => element.TryGetProperty(propertyName, out var value)
            && value.TryGetInt32(out var number)
            && number > 0;
}

public static class MusicAlbumManifestJson
{
    public static bool IsComplete(string? json)
        => AppleAlbumManifestJson.IsCompleteForCollection(json)
            || MusicBrainzAlbumManifestJson.IsCompleteForRelease(json);
}
