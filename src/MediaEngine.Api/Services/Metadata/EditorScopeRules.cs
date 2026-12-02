using System.Text.Json.Serialization;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Details.Internals;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using EditorLaunchContext = MediaEngine.Domain.Models.MetadataEditorLaunchContext;
using ProviderArtworkRefreshEnvelope = MediaEngine.Contracts.Metadata.ProviderArtworkRefreshDto;

namespace MediaEngine.Api.Services.Metadata;

/// <summary>
/// The editor's scope rules, moved out of <c>MetadataEndpoints.cs</c> unchanged (health pass WP19): which scopes a launch
/// has, what each scope can do, which canonical values belong to it, and how the editor context is assembled from the stored
/// facts. Pure rules plus the one read that resolves the context; nothing here opens a connection.
/// </summary>
internal static partial class EditorScopeRules
{
    internal static async Task<EditorScopeContext?> ResolveEditorScopeContextAsync(
        Guid entityId,
        ICanonicalValueRepository canonicalRepo,
        ILibraryItemRepository libraryItemRepo,
        IMetadataEditorRepository metadataData,
        CancellationToken ct)
    {
        var launch = await metadataData.ResolveEditorLaunchAsync(entityId, ct);
        if (launch is null)
        {
            return null;
        }

        var launchDetail = await libraryItemRepo.GetDetailAsync(launch.WorkId, ct);
        var launchCanonicals = await canonicalRepo.GetByEntityAsync(launch.WorkId, ct);
        var canonicalMap = BuildLatestCanonicalMap(launchCanonicals);

        var rootDetail = launch.RootWorkId != Guid.Empty && launch.RootWorkId != launch.WorkId
            ? await libraryItemRepo.GetDetailAsync(launch.RootWorkId, ct)
            : launchDetail;

        var rootCanonicals = launch.RootWorkId != Guid.Empty && launch.RootWorkId != launch.WorkId
            ? await canonicalRepo.GetByEntityAsync(launch.RootWorkId, ct)
            : launchCanonicals;

        var rootCanonicalMap = BuildLatestCanonicalMap(rootCanonicals);

        var scopes = BuildEditorScopes(launch, launchDetail, canonicalMap, rootDetail, rootCanonicalMap);
        if (scopes.Count == 0)
        {
            return null;
        }

        var scopeIdentitySummaries = new Dictionary<Guid, MediaEditorIdentitySummaryEnvelope>();
        foreach (var scope in scopes
                     .Where(scope => !string.Equals(scope.ScopeId, "file", StringComparison.OrdinalIgnoreCase))
                     .DistinctBy(scope => scope.FieldEntityId))
        {
            LibraryItemDetail? scopeDetail;
            if (scope.FieldEntityId == launch.WorkId)
            {
                scopeDetail = launchDetail;
            }
            else if (scope.FieldEntityId == launch.RootWorkId)
            {
                scopeDetail = rootDetail;
            }
            else
            {
                scopeDetail = await libraryItemRepo.GetDetailAsync(scope.FieldEntityId, ct);
            }

            var identity = BuildIdentitySummary(scopeDetail);
            if (scope.ScopeId is "episode" or "track")
            {
                var childValues = scope.FieldEntityId == launch.WorkId ? canonicalMap
                    : BuildLatestCanonicalMap(await canonicalRepo.GetByEntityAsync(scope.FieldEntityId, ct));
                var childQid = GetCanonicalValue(childValues, BridgeIdKeys.WikidataQid);
                var parentQid = GetCanonicalValue(rootCanonicalMap, BridgeIdKeys.WikidataQid);
                identity = identity with
                {
                    WikidataQid = string.Equals(childQid, parentQid, StringComparison.OrdinalIgnoreCase)
                        ? null : childQid,
                };
            }
            scopeIdentitySummaries[scope.FieldEntityId] = identity;
        }

        var initialScope = GetDefaultEditorScope(launch, scopes);
        var initialScopeResolution = scopes.FirstOrDefault(scope => string.Equals(scope.ScopeId, initialScope, StringComparison.OrdinalIgnoreCase))
            ?? scopes[0];
        var editorMode = IsContainerEditorLaunch(launch) ? "container" : "singular";
        var displayOverrides = await metadataData.GetDisplayOverridesAsync(initialScopeResolution.FieldEntityId, ct);

        return new EditorScopeContext(
            launch.LaunchEntityId,
            launch.LaunchEntityKind,
            launch.WorkId,
            string.Equals(launch.LaunchEntityKind, "Edition", StringComparison.OrdinalIgnoreCase)
                ? launch.LaunchEntityId
                : null,
            string.Equals(launch.LaunchEntityKind, "MediaAsset", StringComparison.OrdinalIgnoreCase)
                ? launch.LaunchEntityId
                : null,
            launch.MediaType,
            editorMode,
            BuildEditorAvailableTabs(editorMode, launch.MediaType, initialScopeResolution.ScopeId, initialScopeResolution.CanEditArtwork, launch.RepresentativeMediaFilePath),
            null,
            !string.Equals(editorMode, "container", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(launch.RepresentativeMediaFilePath),
            BuildFileMetadataSyncStatus(launch.RepresentativeMediaFilePath, launch.RepresentativeWritebackStatus),
            BuildCurrentTargetSummary(initialScopeResolution),
            scopeIdentitySummaries.TryGetValue(initialScopeResolution.FieldEntityId, out var initialIdentitySummary)
                ? initialIdentitySummary
                : BuildIdentitySummary(launchDetail),
            BuildFieldLockMap(launch.MediaType, initialScopeResolution.ScopeId),
            BuildDisplayOverrideKeys(launch.MediaType),
            displayOverrides,
            initialScope,
            scopes,
            scopeIdentitySummaries,
            // Same producers the detail composer uses, so the editor and the page agree.
            launchDetail is null
                ? null
                : DetailPresentationPolicy.ResolveIdentityStatus(launchDetail.WikidataQid, launchDetail.Status, launchDetail.Confidence).ToString(),
            launchDetail is null
                ? null
                : DetailPresentationPolicy.ResolveArtworkSource(launchDetail.ArtworkSource).ToString());
    }

    internal static bool IsContainerEditorLaunch(EditorLaunchContext launch) =>
        NormalizeEditorMediaType(launch.MediaType) switch
        {
            "TV" or "Music" => !string.Equals(launch.WorkKind, "child", StringComparison.OrdinalIgnoreCase),
            "Books" or "Audiobooks" or "Comics" => string.Equals(launch.WorkKind, "parent", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };

    internal static IReadOnlyList<string> BuildEditorAvailableTabs(
        string editorMode,
        string mediaType,
        string scopeId,
        bool canEditArtwork,
        string? representativeMediaFilePath)
    {
        var syntheticScope = new EditorScopeResolution(
            scopeId,
            scopeId,
            0,
            Guid.Empty,
            "Work",
            canEditArtwork ? Guid.Empty : null,
            canEditArtwork ? "Work" : null,
            string.Empty,
            null,
            string.Empty,
            string.Empty,
            null,
            null,
            CanEditFields: true,
            CanEditArtwork: canEditArtwork,
            MediaType: mediaType,
            ArtworkFolderPath: null,
            RepresentativeMediaFilePath: representativeMediaFilePath);
        return BuildEditorScopeCapabilities(syntheticScope).AvailableTabs;
    }

    internal static EditorTargetCapabilities BuildEditorScopeCapabilities(
        EditorScopeResolution scope,
        string? qidResolutionMethod = null)
    {
        var mediaType = NormalizeEditorMediaType(scope.MediaType);
        var scopeId = scope.ScopeId.Trim().ToLowerInvariant();
        var hasFile = !string.IsNullOrWhiteSpace(scope.RepresentativeMediaFilePath);
        var tabs = new List<string> { "details" };
        string? contentLabel = null;
        var retailMode = "owned";
        var canonicalMode = "owned";
        string? canonicalOwner = null;
        var artworkMode = scope.CanEditArtwork ? "owned" : "none";
        string? artworkOwner = null;
        var filesMode = hasFile ? "item" : "none";
        string? historyOwner = scopeId;

        void AddArtwork()
        {
            if (scope.CanEditArtwork)
            {
                tabs.Add("artwork");
            }
        }

        void AddFiles(bool aggregate = false)
        {
            if (hasFile || aggregate)
            {
                tabs.Add("file");
                filesMode = aggregate ? "aggregate" : "item";
            }
        }

        switch ((mediaType, scopeId))
        {
            case ("TV", "series"):
                AddArtwork();
                tabs.Add("links");
                AddFiles(aggregate: true);
                tabs.Add("history");
                break;
            case ("TV", "season"):
                AddArtwork();
                tabs.Add("links");
                AddFiles(aggregate: true);
                retailMode = "owned";
                canonicalMode = "inherited";
                canonicalOwner = "series";
                historyOwner = "series";
                break;
            case ("TV", "episode"):
                AddArtwork();
                tabs.Add("links");
                AddFiles();
                canonicalMode = "inherited";
                canonicalOwner = "series";
                historyOwner = "series";
                break;
            case ("Music", "album"):
                AddArtwork();
                tabs.Add("links");
                AddFiles(aggregate: true);
                tabs.Add("history");
                break;
            case ("Music", "track"):
                tabs.Add("links");
                AddFiles();
                canonicalMode = "shared";
                canonicalOwner = "album";
                artworkMode = "inherited";
                artworkOwner = "album";
                historyOwner = "album";
                break;
            case ("Audiobooks", "series"):
            case ("Books", "series"):
            case ("Comics", "series"):
                AddArtwork();
                tabs.Add("links");
                AddFiles(aggregate: true);
                tabs.Add("history");
                break;
            case ("Audiobooks", "audiobook"):
            case ("Audiobooks", "item"):
                tabs.Add("chapters");
                contentLabel = "Chapters";
                AddArtwork();
                tabs.Add("links");
                AddFiles();
                tabs.Add("history");
                canonicalMode = "shared";
                break;
            case ("Comics", "issue"):
            case ("Comics", "item"):
                AddArtwork();
                tabs.Add("links");
                AddFiles();
                historyOwner = scopeId == "issue" ? "series" : scopeId;
                if (scopeId == "issue"
                    && string.Equals(qidResolutionMethod, "comic_series_rollup", StringComparison.OrdinalIgnoreCase))
                {
                    canonicalMode = "inherited";
                    canonicalOwner = "series";
                }
                if (scopeId == "item")
                {
                    tabs.Add("history");
                }
                break;
            default:
                AddArtwork();
                tabs.Add("links");
                AddFiles();
                tabs.Add("history");
                break;
        }

        return new EditorTargetCapabilities(
            tabs,
            contentLabel,
            retailMode,
            canonicalMode,
            canonicalOwner,
            artworkMode,
            artworkOwner,
            filesMode,
            historyOwner);
    }

    internal static MediaEditorTargetSummaryEnvelope BuildCurrentTargetSummary(EditorScopeResolution scope) =>
        new(
            scope.Label,
            scope.DisplayTitle,
            scope.DisplaySubtitle);

    internal static MediaEditorIdentitySummaryEnvelope BuildIdentitySummary(LibraryItemDetail? detail) =>
        new(
            detail?.RetailProviderName,
            detail?.RetailProviderItemId,
            detail?.MatchSource,
            detail?.MatchMethod,
            detail?.WikidataQid,
            detail?.WikidataStatus,
            detail?.CanonicalValues
                .Where(value => string.Equals(value.Key, MetadataFieldConstants.QidResolutionMethod, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(value => value.LastScoredAt)
                .Select(value => value.Value)
                .FirstOrDefault(),
            detail?.MatchLevel,
            detail?.UniverseSummary?.UniverseName,
            detail?.UniverseSummary?.UniverseQid,
            detail?.UniverseSummary?.Stage3Status);

    internal static string BuildFileMetadataSyncStatus(string? filePath, string? writebackStatus)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return "No file";
        }

        return (writebackStatus ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "ok" => "Synced to canonical",
            "retry" => "Sync retry scheduled",
            "failed" => "Sync failed",
            _ => "Not synced",
        };
    }

    internal static Dictionary<string, bool> BuildFieldLockMap(string mediaType, string scopeId)
    {
        var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in GetLockedFieldKeys(mediaType, scopeId))
        {
            map[key] = true;
        }

        return map;
    }

    internal static IReadOnlyList<string> GetLockedFieldKeys(string mediaType, string scopeId) => [];

    internal static IReadOnlyList<string> BuildDisplayOverrideKeys(string mediaType) =>
        DetailDisplayOverrideCatalog.AllowedKeys;

    internal static IEnumerable<(Guid OwnerEntityId, string OwnerEntityKind, CanonicalValueDto Value)> EnumerateScopedCanonicalValues(
        WorkDetailDto workDetail,
        Guid? selectedEditionId = null,
        Guid? selectedAssetId = null)
    {
        foreach (var value in workDetail.CanonicalValues)
        {
            yield return (workDetail.Id, "Work", value);
        }

        var availableEditions = workDetail.Editions
            .Where(edition => edition.Assets.Count > 0)
            .ToList();

        if (selectedAssetId.HasValue)
        {
            var selectedEdition = availableEditions.FirstOrDefault(edition =>
                edition.Assets.Any(asset => asset.Id == selectedAssetId.Value));
            if (selectedEdition is not null)
            {
                foreach (var value in selectedEdition.CanonicalValues)
                {
                    yield return (selectedEdition.Id, "Edition", value);
                }

                var selectedAsset = selectedEdition.Assets.First(asset => asset.Id == selectedAssetId.Value);
                foreach (var value in selectedAsset.CanonicalValues)
                {
                    yield return (selectedAsset.Id, "MediaAsset", value);
                }
            }

            yield break;
        }

        if (selectedEditionId.HasValue)
        {
            var selectedEdition = availableEditions.FirstOrDefault(edition => edition.Id == selectedEditionId.Value);
            if (selectedEdition is not null)
            {
                foreach (var value in selectedEdition.CanonicalValues)
                {
                    yield return (selectedEdition.Id, "Edition", value);
                }
            }

            yield break;
        }

        if (availableEditions.Count == 1)
        {
            var edition = availableEditions[0];
            foreach (var value in edition.CanonicalValues)
            {
                yield return (edition.Id, "Edition", value);
            }

            if (edition.Assets.Count == 1)
            {
                var asset = edition.Assets[0];
                foreach (var value in asset.CanonicalValues)
                {
                    yield return (asset.Id, "MediaAsset", value);
                }
            }
        }
    }

    internal static IEnumerable<(Guid OwnerEntityId, string OwnerEntityKind)> EnumerateScopedCanonicalOwners(
        WorkDetailDto workDetail,
        Guid? selectedEditionId = null,
        Guid? selectedAssetId = null)
    {
        yield return (workDetail.Id, "Work");

        var availableEditions = workDetail.Editions
            .Where(edition => edition.Assets.Count > 0)
            .ToList();

        if (selectedAssetId.HasValue)
        {
            var selectedEdition = availableEditions.FirstOrDefault(edition =>
                edition.Assets.Any(asset => asset.Id == selectedAssetId.Value));
            if (selectedEdition is not null)
            {
                yield return (selectedEdition.Id, "Edition");
                yield return (selectedAssetId.Value, "MediaAsset");
            }

            yield break;
        }

        if (selectedEditionId.HasValue)
        {
            var selectedEdition = availableEditions.FirstOrDefault(edition => edition.Id == selectedEditionId.Value);
            if (selectedEdition is not null)
            {
                yield return (selectedEdition.Id, "Edition");
            }

            yield break;
        }

        if (availableEditions.Count == 1)
        {
            var edition = availableEditions[0];
            yield return (edition.Id, "Edition");
            if (edition.Assets.Count == 1)
            {
                yield return (edition.Assets[0].Id, "MediaAsset");
            }
        }
    }

    internal static void ApplyCanonicalContributorIds(
        IEnumerable<MediaEditorScopedFieldArrayDto> arrays,
        IReadOnlyDictionary<string, Guid> personIdsByQid)
    {
        ArgumentNullException.ThrowIfNull(arrays);
        ArgumentNullException.ThrowIfNull(personIdsByQid);
        foreach (var field in arrays.Where(field => IsCanonicalContributorKey(field.Key)))
        {
            foreach (var entry in field.Entries)
            {
                entry.LocalPersonId = !string.IsNullOrWhiteSpace(entry.ValueQid)
                    && personIdsByQid.TryGetValue(entry.ValueQid.Trim(), out var personId)
                        ? personId
                        : null;
            }
        }
    }

    internal static bool IsCanonicalContributorKey(string? key) => key?.Trim().ToLowerInvariant() is
        "author" or "narrator" or "director" or "artist" or "performer" or "composer"
            or "illustrator" or "screenwriter" or "cast_member" or "guest_star" or "creator" or "album_artist";

    internal static IEnumerable<(Guid OwnerEntityId, string OwnerEntityKind, CanonicalValueDto Value)> EnumerateAllScopedCanonicalValues(
        WorkDetailDto workDetail)
    {
        foreach (var value in workDetail.CanonicalValues)
        {
            yield return (workDetail.Id, "Work", value);
        }

        foreach (var edition in workDetail.Editions)
        {
            foreach (var value in edition.CanonicalValues)
            {
                yield return (edition.Id, "Edition", value);
            }

            foreach (var asset in edition.Assets)
            {
                foreach (var value in asset.CanonicalValues)
                {
                    yield return (asset.Id, "MediaAsset", value);
                }
            }
        }
    }

    internal static string? ResolveParentFieldScopeId(
        string mediaType,
        string scopeId,
        IReadOnlyList<EditorScopeResolution> scopes)
    {
        var normalizedMediaType = NormalizeEditorMediaType(mediaType);
        var parentScopeId = (normalizedMediaType, scopeId.ToLowerInvariant()) switch
        {
            ("TV", "episode") => "season",
            ("TV", "season") => "series",
            ("Music", "track") => "album",
            ("Movies", "item") => "series",
            ("Books", "book") => "series",
            ("Comics", "issue") => "series",
            ("Audiobooks", "audiobook") => "series",
            _ => null,
        };
        if (parentScopeId is not null && scopes.Any(scope =>
            string.Equals(scope.ScopeId, parentScopeId, StringComparison.OrdinalIgnoreCase))
                )
        {
            return parentScopeId;
        }

        if (normalizedMediaType == "TV" && scopeId.Equals("episode", StringComparison.OrdinalIgnoreCase)
            && scopes.Any(scope => string.Equals(scope.ScopeId, "series", StringComparison.OrdinalIgnoreCase)))
        {
            return "series";
        }

        return null;
    }

    internal static string GetDefaultEditorScope(EditorLaunchContext launch, IReadOnlyList<EditorScopeResolution> scopes)
    {
        var launchWorkKind = launch.WorkKind.Trim().ToLowerInvariant();
        var preferredScopeId = NormalizeEditorMediaType(launch.MediaType) switch
        {
            "TV" when string.Equals(launchWorkKind, "child", StringComparison.OrdinalIgnoreCase) => "episode",
            "TV" when string.Equals(launchWorkKind, "parent", StringComparison.OrdinalIgnoreCase) && launch.ParentWorkId.HasValue => "season",
            "TV" => "series",
            "Music" when string.Equals(launchWorkKind, "child", StringComparison.OrdinalIgnoreCase) => "track",
            "Music" => "album",
            "Comics" when string.Equals(launchWorkKind, "parent", StringComparison.OrdinalIgnoreCase) => "series",
            "Comics" => "issue",
            "Books" when string.Equals(launchWorkKind, "parent", StringComparison.OrdinalIgnoreCase) => "series",
            "Books" => "book",
            "Audiobooks" when string.Equals(launchWorkKind, "parent", StringComparison.OrdinalIgnoreCase) => "series",
            "Audiobooks" => "audiobook",
            "Movies" => "item",
            "Videos" when string.Equals(launchWorkKind, "parent", StringComparison.OrdinalIgnoreCase) => launch.ParentWorkId.HasValue ? "section" : "series",
            "Videos" => "video",
            _ => scopes[0].ScopeId,
        };

        return scopes.FirstOrDefault(scope => string.Equals(scope.ScopeId, preferredScopeId, StringComparison.OrdinalIgnoreCase))?.ScopeId
            ?? scopes[0].ScopeId;
    }

    internal static IReadOnlyDictionary<string, string> BuildLatestCanonicalMap(
        IEnumerable<CanonicalValue> canonicals) =>
        canonicals
            .Where(field => !string.IsNullOrWhiteSpace(field.Key))
            .GroupBy(field => field.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(item => item.LastScoredAt).First().Value,
                StringComparer.OrdinalIgnoreCase);

    internal static string? GetCanonicalValue(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : null;

    internal static string NormalizeEditorMediaType(string? mediaType) =>
        (mediaType ?? string.Empty).Trim() switch
        {
            "Book" => "Books",
            "Comic" => "Comics",
            "" => "Books",
            var value => value,
        };

    internal static string BuildArtworkVariantStreamUrl(Guid variantId) =>
        $"/stream/artwork/{variantId}";

}
