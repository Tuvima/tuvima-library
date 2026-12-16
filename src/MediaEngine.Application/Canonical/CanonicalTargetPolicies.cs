using MediaEngine.Application.ReadModels;
using MediaEngine.Contracts.Matching;
using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;

namespace MediaEngine.Application.Canonical;

/// <summary>
/// The rules that say which field group a request is about for a kind of media, and which record each of its fields belongs to (the
/// item itself, its container, or its work). Used by the item search, apply and match services and by the candidate builder. Moved out
/// of <c>ItemCanonicalEndpoints</c> unchanged (health pass WP19 file 3).
/// </summary>
internal static class CanonicalTargetPolicies
{
    internal static CanonicalTargetPolicy? ResolveTargetPolicy(string mediaType, string targetKind, string targetFieldGroup) =>
        (mediaType.Trim(), targetFieldGroup.Trim().ToLowerInvariant()) switch
        {
            ("Music", "album") => new CanonicalTargetPolicy(mediaType, "container", "album",
                [MetadataFieldConstants.Artist, MetadataFieldConstants.Album],
                [MetadataFieldConstants.Year, MetadataFieldConstants.Genre, MetadataFieldConstants.Description, "album_artist"],
                [BridgeIdKeys.AppleArtistId, BridgeIdKeys.AppleMusicCollectionId, BridgeIdKeys.MusicBrainzId, BridgeIdKeys.MusicBrainzReleaseId, BridgeIdKeys.MusicBrainzReleaseGroupId],
                [BridgeIdKeys.WikidataQid],
                [MetadataFieldConstants.Artist, MetadataFieldConstants.Album],
                true, true, true),
            ("Music", "track") => new CanonicalTargetPolicy(mediaType, "item", "track",
                [MetadataFieldConstants.Title, MetadataFieldConstants.Artist, MetadataFieldConstants.Album],
                [MetadataFieldConstants.TrackNumber, MetadataFieldConstants.DurationField, MetadataFieldConstants.Composer, MetadataFieldConstants.Year, "disc_number"],
                // Keep the parent album IDs in the selected result as well. The
                // hierarchy transaction remaps parent-scoped IDs to the album
                // chosen for this one track, which lets a track rematch move it
                // without relabelling the album it came from.
                [BridgeIdKeys.AppleMusicId, BridgeIdKeys.AppleMusicCollectionId, BridgeIdKeys.MusicBrainzRecordingId, BridgeIdKeys.MusicBrainzWorkId, BridgeIdKeys.MusicBrainzReleaseId, BridgeIdKeys.MusicBrainzReleaseGroupId, BridgeIdKeys.Isrc],
                [BridgeIdKeys.WikidataQid],
                [MetadataFieldConstants.Title, MetadataFieldConstants.Artist, MetadataFieldConstants.Album],
                true, true, true),
            ("Music", "artist") => new CanonicalTargetPolicy(mediaType, "person", "artist",
                [MetadataFieldConstants.Artist],
                [MetadataFieldConstants.Genre],
                [BridgeIdKeys.AppleArtistId, BridgeIdKeys.MusicBrainzId],
                ["artist_qid"],
                [MetadataFieldConstants.Artist],
                true, true, true),
            ("Audiobooks", "narrator") => new CanonicalTargetPolicy(mediaType, "person", "narrator",
                [MetadataFieldConstants.Narrator],
                [MetadataFieldConstants.Title, MetadataFieldConstants.Author, MetadataFieldConstants.Series, MetadataFieldConstants.SeriesPosition],
                [],
                ["narrator_qid"],
                [MetadataFieldConstants.Narrator, MetadataFieldConstants.Title, MetadataFieldConstants.Author],
                false, true, true),
            ("Audiobooks", "series") => new CanonicalTargetPolicy(mediaType, "container", "series",
                [MetadataFieldConstants.Series],
                [MetadataFieldConstants.SeriesPosition, MetadataFieldConstants.Title, MetadataFieldConstants.Author, MetadataFieldConstants.Year],
                // Current retail providers expose an audiobook/work ID, not a
                // stable series ID. Keep retail identity unavailable here until
                // a provider contract can identify the series itself.
                [],
                ["series_qid"],
                [MetadataFieldConstants.Series, MetadataFieldConstants.Author],
                false, true, true),
            ("Audiobooks", "audiobook_identity") => new CanonicalTargetPolicy(mediaType, string.IsNullOrWhiteSpace(targetKind) ? "item" : targetKind, "audiobook_identity",
                [MetadataFieldConstants.Title, MetadataFieldConstants.Author],
                [MetadataFieldConstants.Narrator, MetadataFieldConstants.Series, MetadataFieldConstants.SeriesPosition, MetadataFieldConstants.Year, MetadataFieldConstants.PublisherField, MetadataFieldConstants.DurationField, MetadataFieldConstants.Genre],
                [BridgeIdKeys.AudibleId, BridgeIdKeys.Isbn, BridgeIdKeys.Asin],
                [BridgeIdKeys.WikidataQid],
                [MetadataFieldConstants.Title, MetadataFieldConstants.Author],
                true, true, true),
            ("Books", "series") => new CanonicalTargetPolicy(mediaType, "container", "series",
                [MetadataFieldConstants.Series],
                [MetadataFieldConstants.SeriesPosition, MetadataFieldConstants.Title, MetadataFieldConstants.Author, MetadataFieldConstants.Year],
                // ISBN and ASIN identify an edition/work, not a book series.
                [],
                ["series_qid"],
                [MetadataFieldConstants.Series, MetadataFieldConstants.Author],
                false, true, true),
            ("Books", "book_identity") => new CanonicalTargetPolicy(mediaType, string.IsNullOrWhiteSpace(targetKind) ? "item" : targetKind, "book_identity",
                [MetadataFieldConstants.Title, MetadataFieldConstants.Author],
                [MetadataFieldConstants.Series, MetadataFieldConstants.SeriesPosition, MetadataFieldConstants.Year, MetadataFieldConstants.PublisherField, MetadataFieldConstants.Genre, MetadataFieldConstants.Language],
                [BridgeIdKeys.Isbn, BridgeIdKeys.Asin, BridgeIdKeys.AppleBooksId, BridgeIdKeys.OpenLibraryId],
                [BridgeIdKeys.WikidataQid],
                [MetadataFieldConstants.Title, MetadataFieldConstants.Author, MetadataFieldConstants.Series],
                true, true, true),
            ("Movies", "movie_identity") => new CanonicalTargetPolicy(mediaType, string.IsNullOrWhiteSpace(targetKind) ? "item" : targetKind, "movie_identity",
                [MetadataFieldConstants.Title, MetadataFieldConstants.Year],
                [MetadataFieldConstants.Director, MetadataFieldConstants.OriginalTitle, MetadataFieldConstants.Runtime, MetadataFieldConstants.Genre, MetadataFieldConstants.Composer, MetadataFieldConstants.CastMember],
                [BridgeIdKeys.TmdbId, BridgeIdKeys.ImdbId],
                [BridgeIdKeys.WikidataQid],
                [MetadataFieldConstants.Title, MetadataFieldConstants.Year, MetadataFieldConstants.Director],
                true, true, true),
            ("TV", "show") => new CanonicalTargetPolicy(mediaType, "container", "show",
                [MetadataFieldConstants.ShowName],
                [MetadataFieldConstants.Year, MetadataFieldConstants.Network],
                [BridgeIdKeys.TvdbId, BridgeIdKeys.TmdbId, BridgeIdKeys.ImdbId],
                [BridgeIdKeys.WikidataQid],
                [MetadataFieldConstants.ShowName, MetadataFieldConstants.Year],
                true, true, true),
            ("TV", "show_episode") => new CanonicalTargetPolicy(mediaType, string.IsNullOrWhiteSpace(targetKind) ? "item" : targetKind, "show_episode",
                [MetadataFieldConstants.ShowName, MetadataFieldConstants.SeasonNumber, MetadataFieldConstants.EpisodeNumber],
                [MetadataFieldConstants.EpisodeTitle, MetadataFieldConstants.Year, MetadataFieldConstants.Runtime, MetadataFieldConstants.Director, MetadataFieldConstants.CastMember],
                [BridgeIdKeys.TvdbId, BridgeIdKeys.TvdbEpisodeId, BridgeIdKeys.ImdbId],
                [BridgeIdKeys.WikidataQid],
                [MetadataFieldConstants.ShowName, MetadataFieldConstants.SeasonNumber, MetadataFieldConstants.EpisodeNumber, MetadataFieldConstants.EpisodeTitle],
                true, true, true),
            ("Comics", "series") => new CanonicalTargetPolicy(mediaType, "container", "series",
                [MetadataFieldConstants.Series],
                [MetadataFieldConstants.SeriesPosition, MetadataFieldConstants.Title, MetadataFieldConstants.Year, MetadataFieldConstants.Author, MetadataFieldConstants.Illustrator, MetadataFieldConstants.PublisherField, MetadataFieldConstants.Genre],
                [BridgeIdKeys.ComicVineVolumeId],
                ["series_qid"],
                [MetadataFieldConstants.Series, MetadataFieldConstants.SeriesPosition, MetadataFieldConstants.Title],
                true, true, true),
            ("Comics", "issue") => new CanonicalTargetPolicy(mediaType, string.IsNullOrWhiteSpace(targetKind) ? "item" : targetKind, "issue",
                [MetadataFieldConstants.Series, MetadataFieldConstants.SeriesPosition],
                [MetadataFieldConstants.Title, MetadataFieldConstants.Year, MetadataFieldConstants.Author, MetadataFieldConstants.Illustrator, MetadataFieldConstants.PublisherField, MetadataFieldConstants.Genre],
                [BridgeIdKeys.ComicVineId, BridgeIdKeys.ComicVineVolumeId, BridgeIdKeys.Isbn],
                [BridgeIdKeys.WikidataQid],
                [MetadataFieldConstants.Series, MetadataFieldConstants.SeriesPosition, MetadataFieldConstants.Title],
                true, true, true),
            _ => null,
        };

    internal static Guid ResolvePolicyIdentityTarget(
        Guid assetId,
        WorkLineage lineage,
        CanonicalTargetPolicy policy) =>
        IsContainerIdentityPolicy(policy)
            ? lineage.TargetForParentScope
            : assetId;

    internal static Guid ResolvePolicyScopedTarget(
        Guid assetId,
        WorkLineage lineage,
        CanonicalTargetPolicy policy,
        string key) =>
        IsContainerIdentityPolicy(policy) || ClaimScopeCatalog.IsParentScoped(key, lineage.MediaType)
            ? lineage.TargetForParentScope
            : assetId;

    internal static Guid ResolvePolicyWorkTarget(
        WorkLineage lineage,
        CanonicalTargetPolicy policy,
        string key) =>
        IsContainerIdentityPolicy(policy) || ClaimScopeCatalog.IsParentScoped(key, lineage.MediaType)
            ? lineage.TargetForParentScope
            : lineage.TargetForSelfScope;

    internal static bool IsContainerIdentityPolicy(CanonicalTargetPolicy policy) =>
        string.Equals(policy.TargetKind, "container", StringComparison.OrdinalIgnoreCase);

    internal static bool SupportsImmediateRetailArtworkReplacement(CanonicalTargetPolicy policy) =>
        policy.TargetFieldGroup is
            "book_identity" or
            "audiobook_identity" or
            "issue" or
            "movie_identity" or
            "album";

    internal static Guid ResolveScopedTarget(Guid assetId, WorkLineage? lineage, string key)
    {
        if (lineage is null)
        {
            return assetId;
        }

        return ClaimScopeCatalog.IsParentScoped(key, lineage.MediaType)
            ? lineage.TargetForParentScope
            : assetId;
    }

    internal static MembershipPreviewRequest? BuildHierarchyAlignmentRequest(
        CanonicalTargetPolicy policy,
        IReadOnlyDictionary<string, string> selectedFields,
        ItemCanonicalApplyRequestDto request) =>
        BuildHierarchyAlignmentRequest(
            policy,
            selectedFields,
            request.ProviderName,
            request.ProviderItemId,
            request.BridgeIds);

    internal static MembershipPreviewRequest? BuildHierarchyAlignmentRequest(
        CanonicalTargetPolicy policy,
        IReadOnlyDictionary<string, string> selectedFields,
        string? providerName,
        string? providerItemId,
        IReadOnlyDictionary<string, string> bridgeIds)
    {
        var fields = selectedFields.ToDictionary(
            pair => pair.Key,
            pair => (string?)pair.Value,
            StringComparer.OrdinalIgnoreCase);
        var suggestions = new Dictionary<string, MembershipSuggestionSelection>(StringComparer.OrdinalIgnoreCase);

        if (policy.TargetFieldGroup == "show_episode"
            && fields.TryGetValue(MetadataFieldConstants.ShowName, out var showName)
            && !string.IsNullOrWhiteSpace(showName))
        {
            bridgeIds.TryGetValue(BridgeIdKeys.TmdbId, out var tmdbId);
            bridgeIds.TryGetValue(BridgeIdKeys.TvdbId, out var tvdbId);
            var showIdKey = !string.IsNullOrWhiteSpace(tvdbId)
                && string.Equals(providerName, "tvdb", StringComparison.OrdinalIgnoreCase)
                ? BridgeIdKeys.TvdbId : BridgeIdKeys.TmdbId;
            var showId = showIdKey == BridgeIdKeys.TvdbId ? tvdbId : tmdbId;
            suggestions["show"] = new MembershipSuggestionSelection(
                EntityId: null,
                Source: string.IsNullOrWhiteSpace(showId) ? "local" : "retail",
                LocalExisting: false,
                Kind: "show",
                Label: showName,
                Subtitle: null,
                ProviderName: providerName,
                ProviderItemId: providerItemId,
                ExternalIdKey: string.IsNullOrWhiteSpace(showId) ? null : showIdKey,
                ExternalIdValue: showId);
        }

        if (policy.TargetFieldGroup == "track"
            && fields.TryGetValue(MetadataFieldConstants.Album, out var album)
            && !string.IsNullOrWhiteSpace(album))
        {
            bridgeIds.TryGetValue(BridgeIdKeys.MusicBrainzReleaseGroupId, out var releaseGroupId);
            suggestions["album"] = new MembershipSuggestionSelection(
                EntityId: null,
                Source: string.IsNullOrWhiteSpace(releaseGroupId) ? "local" : "retail",
                LocalExisting: false,
                Kind: "album",
                Label: album,
                Subtitle: fields.GetValueOrDefault(MetadataFieldConstants.Artist),
                ProviderName: providerName,
                ProviderItemId: providerItemId,
                ExternalIdKey: string.IsNullOrWhiteSpace(releaseGroupId) ? null : BridgeIdKeys.MusicBrainzReleaseGroupId,
                ExternalIdValue: releaseGroupId);
        }

        return new MembershipPreviewRequest(
            ScopeId: null,
            FieldValues: fields,
            SelectedTargetIds: null,
            SelectedSuggestions: suggestions);
    }

    internal static bool IsGenericTvChildPolicy(CanonicalTargetPolicy policy) =>
        string.Equals(policy.MediaType, MediaType.TV.ToString(), StringComparison.OrdinalIgnoreCase)
        && string.Equals(policy.TargetFieldGroup, "show_episode", StringComparison.OrdinalIgnoreCase);
}
