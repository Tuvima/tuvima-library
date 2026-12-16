using System.Net;
using System.Security.Cryptography;
using System.Text;
using MediaEngine.Contracts.Artwork;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage.Artwork;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Application.Artwork;

/// <summary>
/// Canonical artwork boundary: one managed image and rendition set can be
/// linked to any number of entities and semantic roles.
/// </summary>
public sealed class ArtworkAssetService(
    IDatabaseConnection database,
    AssetPathService assetPaths,
    IHttpClientFactory httpClientFactory)
{
    private const int MaximumBytes = 10 * 1024 * 1024;

    public Task<ArtworkAssetPageDto> BrowseAsync(
        string? search,
        string? role,
        string? aspect,
        Guid? targetEntityId,
        int offset,
        int limit,
        CancellationToken ct) => BrowseAsync(new ArtworkAssetQuery(
            Search: search,
            Roles: string.IsNullOrWhiteSpace(role) ? null : [role],
            Aspects: string.IsNullOrWhiteSpace(aspect) ? null : [aspect],
            TargetEntityId: targetEntityId,
            Offset: offset,
            Limit: limit), ct);

    public async Task<ArtworkAssetPageDto> BrowseAsync(ArtworkAssetQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var boundedLimit = Math.Clamp(query.Limit, 1, 100);
        var boundedOffset = Math.Max(0, query.Offset);
        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        var normalizedRoles = (query.Roles ?? [])
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(NormalizeRole)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var aspects = NormalizeValues(query.Aspects);
        var mediaTypes = ExpandMediaTypes(query.MediaTypes);
        var providers = NormalizeValues(query.SourceProviders);
        var years = NormalizeValues(query.Years);
        var entityTypes = NormalizeValues(query.EntityTypes).Select(value => value.ToLowerInvariant()).ToArray();
        var targetRole = NormalizeOptionalRole(query.TargetRole);
        var targetSourceAssetType = string.IsNullOrWhiteSpace(query.TargetSourceAssetType)
            ? null
            : query.TargetSourceAssetType.Trim();

        using var connection = database.CreateConnection();
        var page = ArtworkAssetRepository.QueryBrowse(connection, query, new ArtworkBrowseFilter(
            search,
            normalizedRoles,
            aspects,
            mediaTypes,
            providers,
            years,
            entityTypes,
            targetRole,
            targetSourceAssetType,
            boundedOffset,
            boundedLimit));
        var total = page.Total;
        var assets = page.Assets;
        var contexts = page.Contexts;
        var byAsset = contexts.ToLookup(context => context.ArtworkAssetId);
        var items = assets.Select(asset => ToDto(asset, byAsset[asset.Id], query)).ToList();
        return new ArtworkAssetPageDto(items, boundedOffset, boundedLimit, total);
    }

    private static string[] ExpandMediaTypes(IReadOnlyList<string>? values)
    {
        var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in NormalizeValues(values))
        {
            var normalized = value.ToLowerInvariant();
            expanded.Add(normalized);
            if (normalized is "tv" or "music")
            {
                continue;
            }
            if (normalized.EndsWith('s'))
            {
                expanded.Add(normalized[..^1]);
            }
            else
            {
                expanded.Add($"{normalized}s");
            }
        }
        return expanded.ToArray();
    }

    public async Task<ArtworkEntityWorkspaceDto> GetEntityAsync(
        string entityType,
        Guid entityId,
        string? mediaType,
        string? groupKind,
        IReadOnlyCollection<string>? advertisedAssetTypes,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var rows = ArtworkAssetRepository.QueryEntityVariants(connection, entityId, entityType);

        return new ArtworkEntityWorkspaceDto(entityId, entityType, rows.Select(ToVariantDto).ToList())
        {
            LogoVisible = !ArtworkAssetRepository.LogoHidden(connection, entityId),
            SupportedRoles = ArtworkRoleCatalog.Resolve(entityType, mediaType, groupKind, advertisedAssetTypes),
        };
    }

    public Task SetLogoVisibleAsync(Guid id, bool visible, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            ArtworkAssetRepository.SetLogoVisible(connection, transaction, id, visible);
            return true;
        }, ct);

    public Task<ArtworkEntityWorkspaceDto> GetEntityAsync(string entityType, Guid entityId, CancellationToken ct) =>
        GetEntityAsync(entityType, entityId, null, null, null, ct);

    /// <summary>
    /// Resolves a work's preferred artwork through its stored parent chain.
    /// The ancestry is loaded from owned works, never accepted from a client.
    /// </summary>
    public async Task<EffectiveArtworkSelection?> GetEffectiveWorkArtworkAsync(
        Guid workId,
        string role,
        string? sourceAssetType,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var ids = ArtworkAssetRepository.QueryWorkAncestorIds(connection, workId);
        if (ids.Count == 0)
        {
            return null;
        }

        var child = await GetEntityAsync("Work", ids[0], ct);
        var parents = new List<ArtworkEntityWorkspaceDto>(ids.Count - 1);
        foreach (var id in ids.Skip(1))
        {
            parents.Add(await GetEntityAsync("Work", id, ct));
        }
        return EffectiveArtworkResolver.Resolve(role, sourceAssetType, child, parents);
    }

    public async Task<ArtworkAssetDto> UploadAsync(
        Stream input,
        string extension,
        string entityType,
        Guid entityId,
        ArtworkLinkRequest request,
        string sourceProvider,
        string? sourceUrl,
        CancellationToken ct)
    {
        if (string.Equals(entityType, "Edition", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException("Edition artwork must use a reviewed editor save.");
        }
        await using var buffer = new MemoryStream();
        await input.CopyToAsync(buffer, ct);
        if (buffer.Length == 0 || buffer.Length > MaximumBytes)
        {
            throw new InvalidOperationException("Artwork must be between 1 byte and 10 MB.");
        }

        var bytes = buffer.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var asset = await FindAssetByHashAsync(hash, ct);
        if (asset is null)
        {
            var assetId = Guid.NewGuid();
            var normalizedExtension = string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".jpg";
            var originalPath = assetPaths.GetCentralAssetPath("ArtworkAsset", assetId, request.Role, assetId, normalizedExtension);
            AssetPathService.EnsureDirectory(originalPath);
            await File.WriteAllBytesAsync(originalPath, bytes, ct);

            var legacyShape = new EntityAsset
            {
                Id = assetId,
                EntityId = assetId.ToString("D"),
                EntityType = "ArtworkAsset",
                AssetTypeValue = LegacyAssetType(request.Role, request.SourceAssetType, entityType),
                LocalImagePath = originalPath,
                SourceProvider = sourceProvider,
                ImageUrl = sourceUrl,
                IsUserOverride = true,
                IsPreferred = request.Preferred,
            };
            ArtworkVariantHelper.StampMetadataAndRenditions(legacyShape, assetPaths);
            if (legacyShape.WidthPx is null || legacyShape.HeightPx is null)
            {
                File.Delete(originalPath);
                throw new InvalidOperationException("The uploaded file is not a supported image.");
            }
            await database.ExecuteWriteAsync((connection, transaction, token) =>
            {
                token.ThrowIfCancellationRequested();
                ArtworkAssetRepository.InsertAsset(connection, transaction, new NewArtworkAsset(
                    assetId,
                    hash,
                    originalPath,
                    legacyShape.LocalImagePathSmall,
                    legacyShape.LocalImagePathMedium,
                    legacyShape.LocalImagePathLarge,
                    legacyShape.WidthPx,
                    legacyShape.HeightPx,
                    legacyShape.AspectClass,
                    legacyShape.PrimaryHex,
                    legacyShape.SecondaryHex,
                    legacyShape.AccentHex,
                    sourceProvider,
                    sourceUrl,
                    DateTimeOffset.UtcNow.ToString("O")));
                return true;
            }, ct);
            asset = new ArtworkLibraryAssetRow
            {
                Id = assetId,
                Width = legacyShape.WidthPx,
                Height = legacyShape.HeightPx,
                Aspect = legacyShape.AspectClass,
                SourceProvider = sourceProvider,
                SourceUrl = sourceUrl,
            };
        }

        await LinkAsync(entityType, entityId, request with { ArtworkAssetId = asset.Id }, ct);
        return ToDto(asset, []);
    }

    public async Task<ArtworkAssetDto> AddFromUrlAsync(
        string entityType,
        Guid entityId,
        ArtworkFromUrlRequest request,
        CancellationToken ct,
        string sourceProvider = "url")
    {
        if (string.Equals(entityType, "Edition", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException("Edition artwork must use a reviewed editor save.");
        }
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new InvalidOperationException("Artwork URL must use HTTP or HTTPS.");
        }

        using var message = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await httpClientFactory.CreateClient("cover_download").SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is < HttpStatusCode.OK or >= HttpStatusCode.MultipleChoices)
        {
            throw new InvalidOperationException($"Artwork URL returned {(int)response.StatusCode}.");
        }
        if (response.Content.Headers.ContentLength is > MaximumBytes)
        {
            throw new InvalidOperationException("Artwork must be 10 MB or smaller.");
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        var extension = string.Equals(mediaType, "image/png", StringComparison.OrdinalIgnoreCase)
            || uri.AbsolutePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".jpg";
        var downloaded = await BoundedHttpContent.ReadImageAsync(response.Content, ct);
        await using var stream = new MemoryStream(downloaded, writable: false);
        return await UploadAsync(stream, extension, entityType, entityId,
            new ArtworkLinkRequest(Guid.Empty, request.Role, request.Context, request.Preferred,
                request.EntityLabel, request.MediaType, request.Year, request.SourceAssetType),
            sourceProvider, request.Url, ct);
    }

    public async Task<ProviderArtworkImportResultDto> ImportProviderCandidatesAsync(
        string entityType, Guid entityId, string role, string sourceAssetType, string title, string mediaType,
        IReadOnlyList<ProviderArtworkCandidate> candidates, IReadOnlyList<string> selectedIds, CancellationToken ct)
    {
        var results = new List<ProviderArtworkImportItemDto>();
        foreach (var id in selectedIds.Distinct())
        {
            var candidate = candidates.FirstOrDefault(c => c.Id == id);
            if (candidate is null) { results.Add(new(id, null, "This image is no longer in the provider results.")); continue; }
            try
            {
                var added = await AddFromUrlAsync(entityType, entityId,
                    new ArtworkFromUrlRequest(candidate.Url, role, Preferred: false, EntityLabel: title,
                        MediaType: mediaType, SourceAssetType: sourceAssetType), ct, candidate.Provider);
                results.Add(new(id, added.Id, null));
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException
                || ex is OperationCanceledException && !ct.IsCancellationRequested)
            { results.Add(new(id, null, "The image could not be downloaded. Try again.")); }
        }
        return new(results);
    }

    public Task LinkAsync(string entityType, Guid entityId, ArtworkLinkRequest request, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (string.Equals(entityType, "Edition", StringComparison.OrdinalIgnoreCase))
            {
                throw new NotSupportedException("Edition artwork must use a reviewed editor save.");
            }
            var role = NormalizeRole(request.Role);
            var context = request.Context?.Trim() ?? string.Empty;
            if (request.Preferred)
            {
                ArtworkAssetRepository.ClearPreferredLinks(
                    connection, transaction, entityId, entityType, role, context, DateTimeOffset.UtcNow.ToString("O"));
            }

            var linkId = Guid.NewGuid();
            ArtworkAssetRepository.UpsertLink(connection, transaction, BuildLinkWrite(linkId, entityId, entityType, role, context, request));

            var durableLinkId = ArtworkAssetRepository.QueryLinkId(
                connection, transaction, entityId, entityType, request.ArtworkAssetId, role, context);

            var durablePreferred = ArtworkAssetRepository.QueryLinkIsPreferred(connection, transaction, durableLinkId);
            // Unselected additions stay in the canonical variant store. Mirroring them as
            // user overrides would promote them on older surfaces that rank overrides first.
            if (durablePreferred && entityType is "Work" or "Person" or "Universe" or "FictionalEntity")
            {
                var legacyType = LegacyAssetType(role, request.SourceAssetType, entityType);
                if (request.Preferred)
                {
                    ArtworkAssetRepository.ClearPreferredMirrors(
                        connection, transaction, entityId, entityType, legacyType, DateTimeOffset.UtcNow.ToString("O"));
                }
                ArtworkAssetRepository.UpsertMirror(
                    connection,
                    transaction,
                    durableLinkId,
                    entityId,
                    entityType,
                    legacyType,
                    request.ArtworkAssetId,
                    context,
                    durablePreferred ? 1 : 0,
                    DateTimeOffset.UtcNow.ToString("O"));
            }

            if (request.Preferred && string.Equals(entityType, "Collection", StringComparison.OrdinalIgnoreCase))
            {
                var stored = ArtworkAssetRepository.QueryStoredOriginalPath(connection, transaction, request.ArtworkAssetId);
                if (!string.IsNullOrWhiteSpace(stored?.OriginalPath))
                {
                    var mimeType = Path.GetExtension(stored.OriginalPath).Equals(".png", StringComparison.OrdinalIgnoreCase)
                        ? "image/png" : "image/jpeg";
                    ArtworkAssetRepository.SetCollectionArtwork(connection, transaction, role, stored.OriginalPath, mimeType, entityId);
                }
            }
            return true;
        }, ct);

    public Task RemoveLinkAsync(Guid linkId, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            var removed = ArtworkAssetRepository.QueryLink(connection, transaction, linkId);
            ArtworkAssetRepository.DeleteLink(connection, transaction, linkId);
            ArtworkAssetRepository.DeleteUserMirror(connection, transaction, linkId);
            if (removed is not null)
            {
                ArtworkAssetRepository.DeleteOrphanedContext(connection, transaction, removed);
            }
            if (removed is { IsPreferred: true }
                && string.Equals(removed.EntityType, "Collection", StringComparison.OrdinalIgnoreCase))
            {
                ArtworkAssetRepository.ClearCollectionArtwork(connection, transaction, removed.Role, removed.EntityId);
            }
            return true;
        }, ct);

    /// <summary>
    /// The artwork role a slot name stands for (<c>CoverArt</c> and <c>SeasonPoster</c> are Primary, <c>Background</c> and
    /// <c>SeasonThumb</c> are Background, <c>Headshot</c> is a person's Portrait), or null when the editor does not offer that slot.
    /// </summary>
    public static string? RoleForSlot(string? slot) =>
        slot?.Trim().ToLowerInvariant() switch
        {
            "coverart" or "seasonposter" or "episodestill" => "Primary",
            "background" or "seasonthumb" => "Background",
            "headshot" or "characterportrait" => "Portrait",
            "logo" => "Logo",
            _ => null,
        };

    /// <summary>Whether a canonical image with this id is stored.</summary>
    public async Task<bool> AssetExistsAsync(Guid assetId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return ArtworkAssetRepository.AssetExists(connection, assetId);
    }

    /// <summary>
    /// Whether the picture is already one of the entity's own: linked to it, chosen or not. An upload, a pasted link or a provider picture
    /// is linked to the item it was added for (unchosen) the moment it is stored, so this is also true for a picture just added.
    /// </summary>
    public async Task<bool> AssetBelongsToEntityAsync(Guid assetId, Guid entityId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return ArtworkAssetRepository.AssetBelongsToEntity(connection, assetId, entityId);
    }

    /// <summary>The kind of entity (Work, Person, ...) the stored links of this id belong to, or null when it has none yet.</summary>
    public async Task<string?> FindLinkedEntityTypeAsync(Guid entityId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return ArtworkAssetRepository.QueryLinkedEntityType(connection, entityId);
    }

    /// <summary>The picture currently chosen for a role of an entity, or null when none is chosen.</summary>
    public async Task<ChosenArtwork?> GetChosenAsync(string entityType, Guid entityId, string role, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var chosen = ArtworkAssetRepository.QueryChosen(connection, entityType, entityId, role);
        return chosen is null
            ? null
            : new ChosenArtwork { ArtworkAssetId = chosen.ArtworkAssetId, Context = chosen.Context, SourceAssetType = chosen.SourceAssetType };
    }

    /// <summary>The context an existing link of this image for the entity and role carries (so choosing it again stays in that context).</summary>
    public async Task<string?> GetLinkContextAsync(string entityType, Guid entityId, string role, Guid assetId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return ArtworkAssetRepository.QueryLinkContext(connection, entityType, entityId, role, assetId);
    }

    /// <summary>
    /// Leaves no picture chosen for a role of an entity. The pictures stay saved and linked, so choosing one again brings it back.
    /// </summary>
    public Task ClearChosenAsync(string entityType, Guid entityId, string role, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            var now = DateTimeOffset.UtcNow.ToString("O");
            ArtworkAssetRepository.ClearChosen(connection, transaction, entityId, entityType, role, now);
            if (string.Equals(entityType, "Collection", StringComparison.OrdinalIgnoreCase))
            {
                ArtworkAssetRepository.ClearCollectionArtwork(connection, transaction, role, entityId);
            }

            return true;
        }, ct);

    /// <summary>The picture chosen for a role: which image, in which context, as which kind of source picture.</summary>
    public sealed class ChosenArtwork
    {
        public Guid ArtworkAssetId { get; set; }

        public string? Context { get; set; }

        public string? SourceAssetType { get; set; }
    }
    public string? ResolveContentPath(Guid assetId, string? size)
    {
        using var connection = database.CreateConnection();
        var row = ArtworkAssetRepository.QueryContentPaths(connection, assetId);
        var selected = size?.ToLowerInvariant() switch
        {
            // The editor's artwork library keeps no tiny copy: a tiny request gets the small one.
            "s" or "t" => row?.SmallPath ?? row?.MediumPath ?? row?.OriginalPath,
            "m" => row?.MediumPath ?? row?.LargePath ?? row?.OriginalPath,
            "l" => row?.LargePath ?? row?.OriginalPath,
            _ => row?.OriginalPath ?? row?.LargePath ?? row?.MediumPath,
        };
        return !string.IsNullOrWhiteSpace(selected) && File.Exists(selected) ? selected : null;
    }

    private async Task<ArtworkLibraryAssetRow?> FindAssetByHashAsync(string hash, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return ArtworkAssetRepository.QueryAssetByHash(connection, hash);
    }

    private static ArtworkAssetDto ToDto(
        ArtworkLibraryAssetRow asset,
        IEnumerable<ArtworkLibraryContextRow> contexts,
        ArtworkAssetQuery? query = null)
    {
        var contextList = contexts.Select(context => new ArtworkAssetContextDto(
            context.EntityId, context.EntityType, context.EntityLabel, context.MediaType,
            context.Year, context.Role, context.Provider)
        {
            CanonicalId = context.CanonicalId,
            MatchReason = query?.RelatedEntityId == context.EntityId
                ? $"Related directly to {context.EntityLabel}"
                : null,
        }).ToList();
        var displayContext = contextList
            .OrderByDescending(context => query?.TargetEntityId == context.EntityId)
            .ThenBy(context => context.EntityLabel, StringComparer.OrdinalIgnoreCase)
            .ThenBy(context => context.Role, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        var explanation = displayContext is not null && query?.TargetEntityId == displayContext.EntityId
            ? $"Already linked to {displayContext.EntityLabel}"
            : displayContext is not null && query?.RelatedEntityId == displayContext.EntityId
                ? $"Related to {displayContext.EntityLabel}"
                : null;

        return new ArtworkAssetDto(asset.Id, $"/api/v1/display/artwork/assets/{asset.Id:D}/content?size=l",
            $"/api/v1/display/artwork/assets/{asset.Id:D}/content?size=s",
            asset.Width, asset.Height, asset.Aspect ?? "UnsupportedRect", asset.SourceProvider, asset.SourceUrl,
            contextList, asset.AlreadyLinked)
        {
            CreatedAt = ParseDate(asset.CreatedAt),
            UpdatedAt = ParseDate(asset.UpdatedAt),
            LinkCount = asset.LinkCount,
            PreferredLinkCount = asset.PreferredLinkCount,
            IsPreferredForTarget = asset.IsPreferredForTarget,
            DisplayContext = displayContext,
            MatchExplanation = explanation,
        };
    }

    private static ArtworkEntityVariantDto ToVariantDto(ArtworkLibraryVariantRow row) =>
        new(row.LinkId, row.ArtworkAssetId, row.Role, row.Context, row.SourceAssetType,
            row.IsPreferred, row.IsUserOverride,
            $"/api/v1/display/artwork/assets/{row.ArtworkAssetId:D}/content?size=l",
            $"/api/v1/display/artwork/assets/{row.ArtworkAssetId:D}/content?size=s",
            row.Width, row.Height, row.Aspect ?? "UnsupportedRect", row.SourceProvider, row.SourceUrl)
        {
            FileName = FileNameOf(row.SourceUrl, row.OriginalPath),
            FileSizeBytes = FileSizeOf(row.OriginalPath),
            ContentType = ContentTypeOf(row.OriginalPath),
        };

    private static string? FileNameOf(string? sourceUrl, string? originalPath)
    {
        if (Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri) && Path.GetFileName(uri.AbsolutePath) is { Length: > 0 } fromUrl)
        {
            return Uri.UnescapeDataString(fromUrl);
        }

        return string.IsNullOrWhiteSpace(originalPath) ? null : Path.GetFileName(originalPath);
    }

    private static long? FileSizeOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static string? ContentTypeOf(string? path) => Path.GetExtension(path ?? string.Empty).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".gif" => "image/gif",
        ".avif" => "image/avif",
        _ => null,
    };

    private static string NormalizeRole(string role) => role.Trim().ToLowerInvariant() switch
    {
        "primary" or "poster" or "coverart" or "seasonposter" or "episodestill" => "Primary",
        "background" or "banner" or "seasonthumb" => "Background",
        "portrait" or "headshot" or "characterportrait" => "Portrait",
        "logo" or "networklogo" or "studiologo" => "Logo",
        _ => throw new InvalidOperationException("Artwork role must be Primary, Background, Portrait, or Logo."),
    };

    private static string? NormalizeOptionalRole(string? role) =>
        string.IsNullOrWhiteSpace(role) ? null : NormalizeRole(role);

    private static string[] NormalizeValues(IReadOnlyList<string>? values) =>
        (values ?? [])
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static ArtworkLinkWrite BuildLinkWrite(
        Guid linkId,
        Guid entityId,
        string entityType,
        string role,
        string context,
        ArtworkLinkRequest request) => new(
        linkId,
        entityId,
        entityType,
        request.ArtworkAssetId,
        role,
        context,
        string.IsNullOrWhiteSpace(request.SourceAssetType) ? null : request.SourceAssetType.Trim(),
        request.Preferred ? 1 : 0,
        string.IsNullOrWhiteSpace(request.EntityLabel) ? entityType : request.EntityLabel.Trim(),
        request.MediaType,
        request.Year,
        DateTimeOffset.UtcNow.ToString("O"));

    private static DateTimeOffset? ParseDate(string? value) =>
        DateTimeOffset.TryParse(value, out var parsed) ? parsed : null;

    private static string LegacyAssetType(string role, string? sourceAssetType = null, string? entityType = null)
    {
        if (!string.IsNullOrWhiteSpace(sourceAssetType))
        {
            var normalized = sourceAssetType.Trim();
            if (normalized is "CoverArt" or "Background" or "Logo" or "SeasonPoster" or "SeasonThumb" or "EpisodeStill" or "Headshot" or "CharacterPortrait")
            {
                return normalized;
            }
        }

        return NormalizeRole(role) switch
        {
            "Background" => "Background",
            "Portrait" => string.Equals(entityType, "FictionalEntity", StringComparison.OrdinalIgnoreCase) ? "CharacterPortrait" : "Headshot",
            "Logo" => "Logo",
            _ => "CoverArt",
        };
    }
}
