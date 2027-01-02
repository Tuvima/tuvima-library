using System.Security.Claims;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Artwork;
using MediaEngine.Application.Details;
using MediaEngine.Application.Playback;
using MediaEngine.Application.Playback.MobileVersions;
using MediaEngine.Application.PlayerConveniences;
using MediaEngine.Application.Plugins;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using MediaEngine.Processors.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Workers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace MediaEngine.Api.Endpoints;

public static class StreamEndpoints
{
    private static readonly Dictionary<string, string> MimeMap =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [".mp4"] = "video/mp4",
            [".m4v"] = "video/x-m4v",
            [".mkv"] = "video/x-matroska",
            [".webm"] = "video/webm",
            [".avi"] = "video/x-msvideo",
            [".mp3"] = "audio/mpeg",
            [".m4a"] = "audio/mp4",
            [".m4b"] = "audio/mp4",
            [".aac"] = "audio/aac",
            [".flac"] = "audio/flac",
            [".ogg"] = "audio/ogg",
            [".wav"] = "audio/wav",
            [".epub"] = "application/epub+zip",
            [".cbz"] = "application/x-cbz",
            [".cbr"] = "application/x-cbr",
            [".pdf"] = "application/pdf",
        };

    public static IEndpointRouteBuilder MapStreamEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/stream")
                       .WithTags("Streaming");

        group.MapGet("/{assetId:guid}", async (
            Guid assetId,
            HttpContext ctx,
            IMediaAssetRepository assetRepo,
            IByteStreamer streamer,
            [FromServices] PlaybackActivityRegistry activity,
            CancellationToken ct) =>
        {
            var asset = await assetRepo.FindByIdAsync(assetId, ct);
            if (asset is null)
            {
                return ApiErrors.NotFound($"Asset '{assetId}' not found.");
            }

            if (!File.Exists(asset.FilePathRoot))
            {
                return Results.Problem(
                    detail: $"File not found on disk: {asset.FilePathRoot}",
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            var reader = await ctx.RequestServices.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(ctx, ct);
            activity.NoteRead(assetId, reader: reader);
            var ext = Path.GetExtension(asset.FilePathRoot);
            var mimeType = MimeMap.GetValueOrDefault(ext, "application/octet-stream");

            await ByteRangeResponder.WriteFileAsync(ctx, streamer, asset.FilePathRoot, mimeType, headOnly: false, ct);
            if (ctx.Response.StatusCode is 200 or 206 && ctx.Response.ContentLength is { } bytes)
            {
                activity.NoteBytes(bytes);
            }

            return Results.Empty;
        })
        .WithName("StreamAsset")
        .WithSummary("Stream a media asset with HTTP 206 byte-range support.")
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status206PartialContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.PlaybackRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead)
        .RequireRateLimiting("streaming");

        // A film's own smaller copy (Mobile or High), read as it is. Same access as the film itself; only a ready copy that is on disk is served.
        group.MapGet("/{assetId:guid}/version/{label}", async (
            Guid assetId,
            string label,
            HttpContext ctx,
            [FromServices] FilmVersionPlayback filmVersions,
            IByteStreamer streamer,
            CancellationToken ct) =>
        {
            var reader = await ctx.RequestServices.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(ctx, ct);
            var path = await filmVersions.OpenVersionFileAsync(assetId, label, ct, reader);
            if (path is null)
            {
                return ApiErrors.NotFound($"The '{label}' version of '{assetId}' is not ready.");
            }

            await ByteRangeResponder.WriteFileAsync(ctx, streamer, path, MimeMap.GetValueOrDefault(Path.GetExtension(path), "video/mp4"), headOnly: false, ct);
            return Results.Empty;
        })
        .WithName("StreamFilmVersion")
        .WithSummary("Stream a film's Mobile or High version with HTTP 206 byte-range support.")
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status206PartialContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.PlaybackRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead)
        .RequireRateLimiting("streaming");

        group.MapGet("/artwork/{variantId:guid}", async (
            Guid variantId,
            string? size,
            HttpContext httpContext,
            IEntityAssetRepository entityAssetRepo,
            IArtworkRenditionService renditions,
            IHttpClientFactory httpFactory,
            CancellationToken ct) =>
        {
            var variant = await entityAssetRepo.FindByIdAsync(variantId, ct);
            if (variant is null)
            {
                return ApiErrors.NotFound($"Artwork variant '{variantId}' not found.");
            }

            var hasRequestedSize = !string.IsNullOrWhiteSpace(size);
            var normalizedSize = NormalizeArtworkSize(size);
            if (hasRequestedSize && normalizedSize is null)
            {
                return ApiErrors.BadRequest("Artwork size must be one of 't', 's', 'm', or 'l'.");
            }

            var resolved = await renditions.ResolveAsync(variant, normalizedSize, ct);
            var localArtworkResult = resolved is null
                ? null
                : ArtworkFileResults.Local(
                    resolved.Path,
                    ArtworkFileResults.ModeFor(
                        httpContext.Request,
                        ArtworkVersionMarker.ForFile(variant.LocalImagePath),
                        resolved.IsRequestedSize));
            if (localArtworkResult is not null)
            {
                return localArtworkResult;
            }

            if (normalizedSize is not null)
            {
                return CreateArtworkPlaceholderResult();
            }

            if (!string.IsNullOrWhiteSpace(variant.ImageUrl)
                && Uri.TryCreate(variant.ImageUrl, UriKind.Absolute, out var imageUri)
                && (imageUri.Scheme == Uri.UriSchemeHttp || imageUri.Scheme == Uri.UriSchemeHttps))
            {
                using var client = httpFactory.CreateClient("cover_download");
                using var response = await client.GetAsync(imageUri, ct);
                if (!response.IsSuccessStatusCode)
                {
                    return CreateArtworkPlaceholderResult();
                }

                var bytes = await BoundedHttpContent.ReadImageAsync(response.Content, ct);
                var contentType = response.Content.Headers.ContentType?.MediaType ?? "image/jpeg";
                return Results.File(bytes, contentType);
            }

            if (!string.IsNullOrWhiteSpace(variant.ImageUrl)
                && variant.ImageUrl.StartsWith("/", StringComparison.Ordinal))
            {
                return Results.Redirect(variant.ImageUrl);
            }

            return CreateArtworkPlaceholderResult();
        })
        .WithName("GetArtworkVariant")
        .WithSummary("Serve artwork by variant id.")
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status302Found)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.ArtworkRead)
        .RequireCatalogueArtworkAccess(ApplicationPermissionIds.ArtworkRead);

        group.MapGet("/entity/{entityType}/{entityId:guid}/cover", async (
            string entityType,
            Guid entityId,
            string? size,
            IEntityAssetRepository entityAssetRepo,
            IArtworkRenditionService renditions,
            DetailComposerService detailComposer,
            ICanonicalValueRepository canonicalRepo,
            IHttpClientFactory httpFactory,
            CancellationToken ct) =>
        {
            if (!DetailComposerService.TryParseEntityType(entityType, out var parsedEntityType))
            {
                return ApiErrors.BadRequest($"Unsupported detail entity type '{entityType}'.");
            }

            var preferredVariant = await entityAssetRepo.GetPreferredAsync(entityId.ToString(), "CoverArt", ct);
            var localArtworkResult = await ServeStableAsync(renditions, preferredVariant, size, ct);
            if (localArtworkResult is not null)
            {
                return localArtworkResult;
            }

            var imageUrl = preferredVariant?.ImageUrl;
            if (string.IsNullOrWhiteSpace(imageUrl))
            {
                var values = await canonicalRepo.GetByEntityAsync(entityId, ct);
                imageUrl = new[] { "cover_url", "cover", "poster_url", "poster" }
                    .Select(key => values.FirstOrDefault(value => value.Key.Equals(key, StringComparison.OrdinalIgnoreCase))?.Value)
                    .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
            }
            if (string.IsNullOrWhiteSpace(imageUrl))
            {
                var detail = await detailComposer.BuildAsync(
                    parsedEntityType,
                    entityId,
                    DetailPresentationContext.Default,
                    ct);
                imageUrl = detail?.Artwork.CoverUrl
                    ?? detail?.Artwork.PosterUrl
                    ?? detail?.Artwork.HeroArtwork.Url;
            }

            if (!string.IsNullOrWhiteSpace(imageUrl)
                && imageUrl.StartsWith("/", StringComparison.Ordinal)
                && !imageUrl.StartsWith($"/stream/entity/{entityType}/", StringComparison.OrdinalIgnoreCase))
            {
                if (NormalizeArtworkSize(size) is { } rendition && imageUrl.StartsWith("/stream/artwork/", StringComparison.OrdinalIgnoreCase))
                {
                    imageUrl = Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(imageUrl, "size", rendition);
                }
                return Results.Redirect(imageUrl);
            }

            if (!string.IsNullOrWhiteSpace(imageUrl)
                && Uri.TryCreate(imageUrl, UriKind.Absolute, out var imageUri)
                && (imageUri.Scheme == Uri.UriSchemeHttp || imageUri.Scheme == Uri.UriSchemeHttps))
            {
                using var client = httpFactory.CreateClient("cover_download");
                using var response = await client.GetAsync(imageUri, ct);
                if (response.IsSuccessStatusCode)
                {
                    var bytes = await BoundedHttpContent.ReadImageAsync(response.Content, ct);
                    var contentType = response.Content.Headers.ContentType?.MediaType ?? "image/jpeg";
                    return Results.File(bytes, contentType);
                }
            }

            return CreateArtworkPlaceholderResult();
        })
        .WithName("GetEntityCover")
        .WithSummary("Serve the same managed or canonical cover artwork used by a detail page.")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.ArtworkRead)
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.ArtworkRead);

        group.MapGet("/{assetId:guid}/cover", async (
            Guid assetId,
            string? size,
            IMediaAssetRepository assetRepo,
            IWorkRepository workRepo,
            IEntityAssetRepository entityAssetRepo,
            IArtworkRenditionService renditions,
            CancellationToken ct) =>
        {
            var asset = await assetRepo.FindByIdAsync(assetId, ct);
            if (asset is null)
            {
                return ApiErrors.NotFound($"Asset '{assetId}' not found.");
            }

            var ownerEntityId = await ArtworkOwnerResolver.ResolveArtworkOwnerEntityIdAsync(assetId, workRepo, ct);
            var preferredVariant = await entityAssetRepo.GetPreferredAsync(ownerEntityId.ToString(), "CoverArt", ct);
            var localArtworkResult = await ServeStableAsync(renditions, preferredVariant, size, ct);
            if (localArtworkResult is not null)
            {
                return localArtworkResult;
            }

            return CreateArtworkPlaceholderResult();
        })
        .WithName("GetAssetCover")
        .WithSummary("Serve the preferred centrally-managed cover artwork for a media asset.")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.ArtworkRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.ArtworkRead);
        // NOTE: No rate limit — cover art is small, cacheable, and loaded in bulk on
        // Home/category pages (dozens per reload). The streaming policy (100/min) is
        // sized for true media streams, not static thumbnails.

        group.MapGet("/{assetId:guid}/text-tracks", async (
            Guid assetId,
            IMediaAssetRepository assetRepo,
            ITextTrackRepository textTrackRepo,
            CancellationToken ct) =>
        {
            var asset = await assetRepo.FindByIdAsync(assetId, ct);
            if (asset is null)
            {
                return ApiErrors.NotFound($"Asset '{assetId}' not found.");
            }

            var tracks = await textTrackRepo.GetByAssetAsync(assetId, null, ct);
            return Results.Ok(tracks.Select(t => new TextTrackDto
            {
                Id = t.Id,
                Kind = t.Kind.ToString(),
                Language = t.Language,
                Provider = t.Provider,
                Confidence = t.Confidence,
                SourceFormat = t.SourceFormat,
                NormalizedFormat = t.NormalizedFormat,
                TimingMode = t.TimingMode,
                IsHearingImpaired = t.IsHearingImpaired,
                IsPreferred = t.IsPreferred,
                IsUserOwned = t.IsUserOwned,
                IsLocallyExported = t.SidecarPath is not null,
                Url = $"/stream/{assetId}/text-tracks/{t.Id}",
            }));
        })
        .WithName("GetAssetTextTracks")
        .WithSummary("List lyrics and subtitle tracks available for a media asset.")
        .Produces<IReadOnlyList<TextTrackDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.PlaybackRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead);

        group.MapGet("/{assetId:guid}/text-tracks/{trackId:guid}", async (
            Guid assetId,
            Guid trackId,
            ClaimsPrincipal user,
            ITextTrackRepository textTrackRepo,
            [FromServices] PlayerConvenienceService conveniences,
            CancellationToken ct) =>
        {
            var track = await textTrackRepo.FindByIdAsync(trackId, ct);
            if (track is null || track.AssetId != assetId)
            {
                return ApiErrors.NotFound("Text track not found for this asset.");
            }

            if (string.IsNullOrWhiteSpace(track.LocalPath) || !File.Exists(track.LocalPath))
            {
                return ApiErrors.NotFound("The managed text-track file is unavailable.");
            }

            var bytes = await File.ReadAllBytesAsync(track.LocalPath, ct);
            if (track.Kind == TextTrackKind.Subtitles)
            {
                // This person's timing nudge for the file (spec player-conveniences D3); the file on disk is never changed.
                bytes = System.Text.Encoding.UTF8.GetBytes(
                    await conveniences.ApplySubtitleOffsetAsync(ActiveProfileId(user), assetId, System.Text.Encoding.UTF8.GetString(bytes), ct));
            }

            var contentType = track.Kind == TextTrackKind.Lyrics
                ? "text/plain; charset=utf-8"
                : "text/vtt; charset=utf-8";
            return Results.File(bytes, contentType, Path.GetFileName(track.LocalPath));
        })
        .WithName("GetAssetTextTrack")
        .WithSummary("Serve one exact managed lyrics or subtitle variant.")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.PlaybackRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead);

        group.MapPost("/{assetId:guid}/text-tracks/{trackId:guid}/preferred", async (
            Guid assetId,
            Guid trackId,
            ITextTrackRepository textTrackRepo,
            IMediaAssetRepository assetRepo,
            ITextTrackExportService exportService,
            ILogger<ITextTrackExportService> logger,
            CancellationToken ct) =>
        {
            var track = await textTrackRepo.FindByIdAsync(trackId, ct);
            if (track is null || track.AssetId != assetId)
            {
                return ApiErrors.NotFound("Text track not found for this asset.");
            }

            await textTrackRepo.SetPreferredAsync(trackId, ct);

            // A changed lyrics choice replaces the one lyrics file the Library wrote beside the song (only when write-back allows it).
            if (track.Kind == TextTrackKind.Lyrics && await assetRepo.FindByIdAsync(assetId, ct) is { } asset)
            {
                var chosen = await textTrackRepo.FindByIdAsync(trackId, ct) ?? track;
                try
                {
                    if (await exportService.ExportPreferredLyricsAsync(asset, chosen, ct) is { Length: > 0 } written)
                    {
                        chosen.SidecarPath = written;
                        await textTrackRepo.UpsertAsync(chosen, ct);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The choice is saved; the file beside the song is only a copy and is tried again on the next choice.
                    logger.LogWarning(ex, "Could not write the lyrics file for asset {AssetId}", assetId);
                }
            }

            return Results.Ok(new PreferredTextTrackResponse
            {
                asset_id = assetId,
                track_id = trackId,
                preferred = true,
            });
        })
        .WithName("SetPreferredAssetTextTrack")
        .WithSummary("Select one managed lyrics or subtitle variant as preferred for its language.")
        .Produces<PreferredTextTrackResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.PlaybackWrite)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackWrite);

        group.MapGet("/{assetId:guid}/plugin-actions", async (
            Guid assetId,
            HttpContext http,
            [FromServices] PlayerPluginActionService actions,
            IRequestAuthorityResolver authorityResolver,
            CancellationToken ct) =>
        {
            var requester = PluginAccessGate.RequesterOf(await authorityResolver.ResolveAsync(http, ct));
            var offered = await actions.ListAsync(assetId, requester, ct);
            return Results.Ok(offered.Select(action => new PlayerPluginActionDto
            {
                plugin_id = action.PluginId,
                plugin_name = action.PluginName,
                action_id = action.ActionId,
                kind = action.Kind,
                label = action.Label,
                slot = action.Slot,
                priority = action.Priority,
                edits = action.Edits,
            }).ToList());
        })
        .WithName("GetPlayerPluginActions")
        .WithSummary("The actions switched-on plugins and sources offer on the player for this item, to the person asking, in menu order.")
        .Produces<IReadOnlyList<PlayerPluginActionDto>>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.PlaybackRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead);

        group.MapGet("/{assetId:guid}/text-tracks/alternatives", async (
            Guid assetId,
            string? kind,
            string? language,
            string? query,
            HttpContext http,
            [FromServices] TextTrackEnrichmentWorker textTrackWorker,
            IRequestAuthorityResolver authorityResolver,
            CancellationToken ct) =>
        {
            if (!TryParseTextTrackKind(kind, out var textTrackKind))
            {
                return ApiErrors.BadRequest("kind must be either 'lyrics' or 'subtitles'.");
            }

            if (!IsValidSearchLanguage(language))
            {
                return ApiErrors.BadRequest("language must be a language name or code (letters, spaces, hyphens and brackets, at most 40 characters).");
            }

            if (!IsValidSearchText(query))
            {
                return ApiErrors.BadRequest("query must be plain text of at most 200 characters.");
            }

            var requester = PluginAccessGate.RequesterOf(await authorityResolver.ResolveAsync(http, ct));
            var result = await textTrackWorker.FindAlternativesAsync(assetId, textTrackKind, requester, ct, language, query,
                deferSubtitlePreview: http.Request.Query["deferSubtitlePreview"] == "true");
            return Results.Ok(new TextTrackAlternativesResponse
            {
                asset_id = assetId,
                kind = textTrackKind.ToString(),
                status = result.Status,
                message = result.Message,
                source_name = result.SourceName,
                language = result.Language,
                items = result.Items.Select(ToAlternativeDto).ToList(),
            });
        })
        .WithName("GetTextTrackAlternatives")
        .WithSummary("Ask the switched-on lyrics or subtitle sources for other results for one item. Fetched live and never stored. Subtitles accept a language to search in and download nothing. An optional query searches by those words instead of the item's own details.")
        .Produces<TextTrackAlternativesResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireClientScope(ClientApiScopes.PlaybackWrite)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackWrite);

        group.MapGet("/{assetId:guid}/text-tracks/alternatives/preview", async (
            Guid assetId,
            string? kind,
            string? provider,
            string? sourceId,
            string? language,
            string? query,
            HttpContext http,
            [FromServices] TextTrackEnrichmentWorker textTrackWorker,
            IRequestAuthorityResolver authorityResolver,
            CancellationToken ct) =>
        {
            if (!TryParseTextTrackKind(kind, out var textTrackKind) || string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(sourceId))
            {
                return ApiErrors.BadRequest("kind, provider and sourceId are required.");
            }

            if (!IsValidSearchLanguage(language))
            {
                return ApiErrors.BadRequest("language must be a language name or code (letters, spaces, hyphens and brackets, at most 40 characters).");
            }

            if (!IsValidSearchText(query))
            {
                return ApiErrors.BadRequest("query must be plain text of at most 200 characters.");
            }

            var requester = PluginAccessGate.RequesterOf(await authorityResolver.ResolveAsync(http, ct));
            var result = await textTrackWorker.PreviewAlternativeAsync(assetId, textTrackKind, provider, sourceId, requester, ct, language, query);
            return Results.Ok(new TextTrackAlternativePreviewResponse
            {
                asset_id = assetId,
                status = result.Status,
                item = result.Item is null ? null : ToAlternativeDto(result.Item),
            });
        })
        .WithName("PreviewTextTrackAlternative")
        .WithSummary("Read the words of one result of Find another, on request (a subtitle row other than the best match). Nothing is saved.")
        .Produces<TextTrackAlternativePreviewResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireClientScope(ClientApiScopes.PlaybackWrite)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackWrite);

        group.MapGet("/{assetId:guid}/text-tracks/sources", async (
            Guid assetId,
            string? kind,
            HttpContext http,
            [FromServices] TextTrackEnrichmentWorker textTrackWorker,
            IRequestAuthorityResolver authorityResolver,
            CancellationToken ct) =>
        {
            if (!TryParseTextTrackKind(kind, out var textTrackKind))
            {
                return ApiErrors.BadRequest("kind must be either 'lyrics' or 'subtitles'.");
            }

            var requester = PluginAccessGate.RequesterOf(await authorityResolver.ResolveAsync(http, ct));
            var status = await textTrackWorker.GetSourceStatusAsync(assetId, textTrackKind, requester, ct);
            return Results.Ok(new TextTrackSourcesResponse { asset_id = assetId, kind = textTrackKind.ToString(), status = status });
        })
        .WithName("GetTextTrackSources")
        .WithSummary("Whether a lyrics or subtitle source is switched on for one item, answered from settings alone. No source is contacted.")
        .Produces<TextTrackSourcesResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireClientScope(ClientApiScopes.PlaybackWrite)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackWrite);

        group.MapPost("/{assetId:guid}/text-tracks/alternatives/choose", async (
            Guid assetId,
            [Microsoft.AspNetCore.Mvc.FromBody] ChooseTextTrackAlternativeRequest request,
            HttpContext http,
            [FromServices] TextTrackEnrichmentWorker textTrackWorker,
            IRequestAuthorityResolver authorityResolver,
            [FromServices] PluginPeopleActionLog peopleActions,
            CancellationToken ct) =>
        {
            if (!TryParseTextTrackKind(request.kind, out var textTrackKind)
                || string.IsNullOrWhiteSpace(request.provider)
                || string.IsNullOrWhiteSpace(request.source_id))
            {
                return ApiErrors.BadRequest("kind, provider and source_id are required.");
            }

            if (!IsValidSearchLanguage(request.language))
            {
                return ApiErrors.BadRequest("language must be a language name or code (letters, spaces, hyphens and brackets, at most 40 characters).");
            }

            if (!IsValidSearchText(request.query))
            {
                return ApiErrors.BadRequest("query must be plain text of at most 200 characters.");
            }

            var authority = await authorityResolver.ResolveAsync(http, ct);
            var result = await textTrackWorker.ChooseAlternativeAsync(
                assetId, textTrackKind, request.provider, request.source_id, PluginAccessGate.RequesterOf(authority), ct, request.language, request.query);
            if (result.Status == "Updated")
            {
                await peopleActions.RecordAsync(new PluginPeopleAction(
                    authority.ActiveProfileId, request.provider, textTrackKind == TextTrackKind.Lyrics ? "chose-lyrics" : "chose-subtitles",
                    $"Chose other {textTrackKind.ToString().ToLowerInvariant()} from {request.provider}", assetId), ct);
            }

            return Results.Ok(new TextTrackChoiceResponse { asset_id = assetId, status = result.Status, message = result.Message, track_id = result.TrackId });
        })
        .WithName("ChooseTextTrackAlternative")
        .WithSummary("Use one of the results a source offered. The choice is Library-wide; the previous one is kept so Go back works once.")
        .Produces<TextTrackChoiceResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireClientScope(ClientApiScopes.PlaybackWrite)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackWrite);

        group.MapPost("/{assetId:guid}/text-tracks/{trackId:guid}/wrong", async (
            Guid assetId,
            Guid trackId,
            HttpContext http,
            [FromServices] TextTrackEnrichmentWorker textTrackWorker,
            ITextTrackRepository textTrackRepo,
            IRequestAuthorityResolver authorityResolver,
            [FromServices] PluginPeopleActionLog peopleActions,
            CancellationToken ct) =>
        {
            var track = await textTrackRepo.FindByIdAsync(trackId, ct);
            if (track is null || track.AssetId != assetId)
            {
                return ApiErrors.NotFound("Text track not found for this asset.");
            }

            var result = await textTrackWorker.MarkWrongAsync(assetId, trackId, ct);
            if (result.Status == "Updated")
            {
                var authority = await authorityResolver.ResolveAsync(http, ct);
                await peopleActions.RecordAsync(new PluginPeopleAction(
                    authority.ActiveProfileId, track.Provider, track.Kind == TextTrackKind.Lyrics ? "marked-lyrics-wrong" : "marked-subtitles-wrong",
                    $"Marked {track.Kind.ToString().ToLowerInvariant()} from {track.Provider} as wrong", assetId), ct);
            }

            return Results.Ok(new TextTrackChoiceResponse { asset_id = assetId, status = result.Status, message = result.Message, track_id = result.TrackId });
        })
        .WithName("MarkTextTrackWrong")
        .WithSummary("Mark a lyrics or subtitle result as wrong so it is never picked again for this item. A person's own file is never removed.")
        .Produces<TextTrackChoiceResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.PlaybackWrite)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackWrite);

        group.MapPost("/{assetId:guid}/text-tracks/import", async (
            Guid assetId,
            HttpRequest request,
            [FromServices] TextTrackEnrichmentWorker textTrackWorker,
            CancellationToken ct) =>
        {
            if (!request.HasFormContentType)
            {
                return ApiErrors.BadRequest("A multipart form with a text-track file is required.");
            }

            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0)
            {
                return ApiErrors.BadRequest("A non-empty text-track file is required.");
            }

            if (file.Length > 5 * 1024 * 1024)
            {
                return ApiErrors.BadRequest("Text-track files must be 5 MB or smaller.");
            }

            var kindValue = form["kind"].ToString();
            var kind = string.Equals(kindValue, "lyrics", StringComparison.OrdinalIgnoreCase)
                ? TextTrackKind.Lyrics
                : string.Equals(kindValue, "subtitles", StringComparison.OrdinalIgnoreCase)
                    ? TextTrackKind.Subtitles
                    : (TextTrackKind?)null;
            if (kind is null)
            {
                return ApiErrors.BadRequest("kind must be either 'lyrics' or 'subtitles'.");
            }

            await using var input = file.OpenReadStream();
            using var reader = new StreamReader(input, detectEncodingFromByteOrderMarks: true);
            var content = await reader.ReadToEndAsync(ct);
            var result = await textTrackWorker.ImportAsync(assetId, kind.Value, file.FileName, content, form["language"], ct);
            return result.Status == "AssetMissing"
                ? ApiErrors.NotFound(result.Message)
                : Results.Ok(new RefreshTextTracksResponse
                {
                    asset_id = assetId,
                    enrichment_type = kind.Value == TextTrackKind.Lyrics ? EnrichmentType.TimedLyrics.ToString() : EnrichmentType.Subtitles.ToString(),
                    refreshed = result.Status == "Updated",
                    status = result.Status,
                    before_count = result.BeforeCount,
                    after_count = result.AfterCount,
                    track_id = result.TrackId,
                    message = result.Message,
                });
        })
        .WithName("ImportAssetTextTrack")
        .WithSummary("Import a user-owned lyrics or subtitle file into managed text tracks.")
        .Accepts<IFormFile>("multipart/form-data")
        .Produces<RefreshTextTracksResponse>()
        .DisableAntiforgery()
        .RequireClientScope(ClientApiScopes.PlaybackWrite)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackWrite);

        group.MapGet("/{assetId:guid}/lyrics", async (
            Guid assetId,
            ITextTrackRepository textTrackRepo,
            CancellationToken ct) =>
        {
            var track = await textTrackRepo.GetPreferredAsync(assetId, TextTrackKind.Lyrics, null, ct);
            if (track is null || string.IsNullOrWhiteSpace(track.LocalPath) || !File.Exists(track.LocalPath))
            {
                return ApiErrors.NotFound("No synced lyrics found for this asset.");
            }

            var bytes = await File.ReadAllBytesAsync(track.LocalPath, ct);
            return Results.File(bytes, "text/plain; charset=utf-8", Path.GetFileName(track.LocalPath));
        })
        .WithName("GetAssetLyrics")
        .WithSummary("Serve the preferred synchronized lyrics for a media asset.")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.PlaybackRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead);

        group.MapGet("/{assetId:guid}/subtitles", async (
            Guid assetId,
            string? language,
            ClaimsPrincipal user,
            ITextTrackRepository textTrackRepo,
            [FromServices] PlayerConvenienceService conveniences,
            CancellationToken ct) =>
        {
            var track = await textTrackRepo.GetPreferredAsync(assetId, TextTrackKind.Subtitles, language, ct);
            if (track is null || string.IsNullOrWhiteSpace(track.LocalPath) || !File.Exists(track.LocalPath))
            {
                return ApiErrors.NotFound("No subtitles found for this asset.");
            }

            // This person's timing nudge for the file (spec player-conveniences D3) is applied to what is served; the file on disk is never changed.
            var text = await conveniences.ApplySubtitleOffsetAsync(ActiveProfileId(user), assetId, await File.ReadAllTextAsync(track.LocalPath, ct), ct);
            return Results.File(System.Text.Encoding.UTF8.GetBytes(text), "text/vtt; charset=utf-8", Path.GetFileName(track.LocalPath));
        })
        .WithName("GetAssetSubtitles")
        .WithSummary("Serve the preferred normalized WebVTT subtitles for a media asset.")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.PlaybackRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead);

        group.MapGet("/{assetId:guid}/subtitles/embedded/{streamIndex:int}", async (
            Guid assetId,
            int streamIndex,
            ClaimsPrincipal user,
            IMediaAssetRepository assetRepo,
            [FromServices] IFFmpegService ffmpeg,
            [FromServices] PlayerConvenienceService conveniences,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            var asset = await assetRepo.FindByIdAsync(assetId, ct);
            if (asset is null || string.IsNullOrWhiteSpace(asset.FilePathRoot) || !File.Exists(asset.FilePathRoot))
            {
                return ApiErrors.NotFound("The video file was not found.");
            }

            var logger = loggerFactory.CreateLogger("MediaEngine.Api.Endpoints.StreamEndpoints");
            var path = await EmbeddedSubtitleCache.GetOrExtractAsync(ffmpeg, logger, assetId, asset.FilePathRoot, streamIndex, ct);
            return path is null
                ? ApiErrors.NotFound("That subtitle track could not be read as text.")
                : Results.File(System.Text.Encoding.UTF8.GetBytes(
                    await conveniences.ApplySubtitleOffsetAsync(ActiveProfileId(user), assetId, await File.ReadAllTextAsync(path, ct), ct)), "text/vtt; charset=utf-8");
        })
        .WithName("GetAssetEmbeddedSubtitles")
        .WithSummary("Serve one subtitle track that is inside the video file, turned into WebVTT on first use.")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.PlaybackRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead);

        group.MapPost("/{assetId:guid}/text-tracks/refresh", async (
            Guid assetId,
            string? kind,
            HttpContext http,
            HttpRequest request,
            IMediaAssetRepository assetRepo,
            IMediaOperationRepository operationRepo,
            IRequestAuthorityResolver authorityResolver,
            CancellationToken ct) =>
        {
            var asset = await assetRepo.FindByIdAsync(assetId, ct);
            if (asset is null)
            {
                return ApiErrors.NotFound($"Asset '{assetId}' not found.");
            }

            TextTrackKind textTrackKind;
            EnrichmentType type;
            if (string.Equals(kind, "subtitles", StringComparison.OrdinalIgnoreCase))
            {
                textTrackKind = TextTrackKind.Subtitles;
                type = EnrichmentType.Subtitles;
            }
            else if (string.Equals(kind, "lyrics", StringComparison.OrdinalIgnoreCase))
            {
                textTrackKind = TextTrackKind.Lyrics;
                type = EnrichmentType.TimedLyrics;
            }
            else
            {
                return ApiErrors.BadRequest("kind must be either 'lyrics' or 'subtitles'.");
            }

            var requestKey = request.Headers["Idempotency-Key"].ToString().Trim();
            if (string.IsNullOrWhiteSpace(requestKey))
            {
                requestKey = Guid.NewGuid().ToString("N");
            }

            if (requestKey.Length > 200)
            {
                return ApiErrors.BadRequest("Idempotency-Key must be 200 characters or fewer.");
            }

            var operation = await operationRepo.EnsureAsync(new MediaOperation
            {
                OperationType = textTrackKind == TextTrackKind.Lyrics
                    ? MediaOperationType.TextTrackLyrics
                    : MediaOperationType.TextTrackSubtitles,
                OperationKind = MediaOperationKind.TextTrack,
                EntityId = assetId,
                EntityKind = EntityType.MediaAsset.ToString(),
                Status = MediaOperationStatus.Queued,
                Stage = MediaOperationStage.Queued,
                QueueName = "text_track",
                CapabilityId = textTrackKind == TextTrackKind.Lyrics
                    ? CapabilityId.TextTrackLyrics
                    : CapabilityId.TextTrackSubtitles,
                CapabilityVersion = "1",
                // The lookup runs later from the durable queue; who asked is kept so each source is used within its own audience then.
                RequestedAudience = PluginDeclarationRules.AudienceWord(
                    PluginAccessGate.RequesterOf(await authorityResolver.ResolveAsync(http, ct))),
                IdempotencyKey = $"manual-text-track:{assetId:D}:{textTrackKind}:{requestKey}",
            }, ct);

            var alreadyFinished = operation.Status is MediaOperationStatus.Succeeded
                or MediaOperationStatus.NoResult
                or MediaOperationStatus.Blocked
                or MediaOperationStatus.FailedTerminal
                or MediaOperationStatus.DeadLettered
                or MediaOperationStatus.Cancelled;
            return Results.Accepted($"/operations/{operation.Id:D}", new RefreshTextTracksResponse
            {
                operation_id = operation.Id,
                asset_id = assetId,
                enrichment_type = type.ToString(),
                refreshed = operation.Status == MediaOperationStatus.Succeeded,
                status = operation.Status,
                message = alreadyFinished
                    ? operation.ResultSummary ?? operation.LastError ?? "The text-track refresh finished."
                    : "The text-track refresh was queued and will continue if the editor is closed.",
            });
        })
        .WithName("RefreshAssetTextTracks")
        .WithSummary("Queue a durable lyrics or subtitle refresh for one media asset.")
        .Produces<RefreshTextTracksResponse>(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.PlaybackWrite)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackWrite);

        // The narrow read behind "Find lyrics": a profile that may queue a lookup for an asset may ask how that one lookup is going,
        // without the administrator-only operations list. Only a lyrics or subtitle operation of this very asset is ever answered.
        group.MapGet("/{assetId:guid}/text-tracks/refresh/{operationId:guid}", async (
            Guid assetId,
            Guid operationId,
            IMediaOperationRepository operationRepo,
            CancellationToken ct) =>
        {
            var progress = await ReadTextTrackRefreshAsync(operationRepo, assetId, operationId, ct);
            return progress is null
                ? (IResult)ApiErrors.NotFound($"Text-track operation '{operationId}' not found for asset '{assetId}'.")
                : Results.Ok(progress);
        })
        .WithName("GetAssetTextTrackRefreshStatus")
        .WithSummary("Read the progress of one queued lyrics or subtitle refresh for one media asset.")
        .Produces<RefreshTextTracksResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.PlaybackWrite)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackWrite);

        // Whether a lookup (the Library's own automatic one after ingestion, or one a person queued) is still waiting or running for this
        // asset, so the Lyrics panel can say "Looking for lyrics..." instead of "No lyrics found". Same scope and asset access as the action
        // that queues a lookup; 204 when nothing is pending.
        group.MapGet("/{assetId:guid}/text-tracks/refresh", async (
            Guid assetId,
            string? kind,
            IMediaOperationRepository operationRepo,
            CancellationToken ct) =>
        {
            if (!TryParseTextTrackKind(kind, out var textTrackKind))
            {
                return ApiErrors.BadRequest("kind must be either 'lyrics' or 'subtitles'.");
            }

            var pending = await ReadPendingTextTrackRefreshAsync(operationRepo, assetId, textTrackKind, ct);
            return pending is null ? Results.NoContent() : Results.Ok(pending);
        })
        .WithName("GetAssetPendingTextTrackRefresh")
        .WithSummary("Read the newest unfinished lyrics or subtitle refresh of one media asset, or 204 when there is none.")
        .Produces<RefreshTextTracksResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireClientScope(ClientApiScopes.PlaybackWrite)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackWrite);

        group.MapGet("/{assetId:guid}/cover-thumb", async (
            Guid assetId,
            IMediaAssetRepository assetRepo,
            IWorkRepository workRepo,
            IEntityAssetRepository entityAssetRepo,
            IArtworkRenditionService renditions,
            CancellationToken ct) =>
        {
            var asset = await assetRepo.FindByIdAsync(assetId, ct);
            if (asset is null)
            {
                return ApiErrors.NotFound($"Asset '{assetId}' not found.");
            }

            var ownerEntityId = await ArtworkOwnerResolver.ResolveArtworkOwnerEntityIdAsync(assetId, workRepo, ct);
            var preferredVariant = await entityAssetRepo.GetPreferredAsync(ownerEntityId.ToString(), "CoverArt", ct);
            var localArtworkResult = await ServeStableAsync(renditions, preferredVariant, "s", ct);
            if (localArtworkResult is not null)
            {
                return localArtworkResult;
            }

            return CreateArtworkPlaceholderResult();
        })
        .WithName("GetAssetCoverThumb")
        .WithSummary("Serve the centrally-managed derived cover thumbnail for a media asset.")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.ArtworkRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.ArtworkRead);
        // NOTE: No rate limit — thumbnails are loaded in bulk on Home/category pages.
        // The 100/min streaming cap was causing 429s on page reloads with many swimlanes.

        group.MapGet("/{assetId:guid}/background", async (
            Guid assetId,
            string? size,
            IMediaAssetRepository assetRepo,
            IWorkRepository workRepo,
            IEntityAssetRepository entityAssetRepo,
            IArtworkRenditionService renditions,
            CancellationToken ct) =>
        {
            var asset = await assetRepo.FindByIdAsync(assetId, ct);
            if (asset is null)
            {
                return ApiErrors.NotFound($"Asset '{assetId}' not found.");
            }

            var ownerEntityId = await ArtworkOwnerResolver.ResolveArtworkOwnerEntityIdAsync(assetId, workRepo, ct);
            var preferredVariant = await entityAssetRepo.GetPreferredAsync(ownerEntityId.ToString(), "Background", ct);
            var localArtworkResult = await ServeStableAsync(renditions, preferredVariant, size, ct);
            if (localArtworkResult is not null)
            {
                return localArtworkResult;
            }

            return CreateArtworkPlaceholderResult();
        })
        .WithName("GetAssetBackground")
        .WithSummary("Serve uploaded background artwork for a media asset.")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.ArtworkRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.ArtworkRead);

        group.MapGet("/{assetId:guid}/logo", async (
            Guid assetId,
            IMediaAssetRepository assetRepo,
            IWorkRepository workRepo,
            IEntityAssetRepository entityAssetRepo,
            CancellationToken ct) =>
        {
            var asset = await assetRepo.FindByIdAsync(assetId, ct);
            if (asset is null)
            {
                return ApiErrors.NotFound($"Asset '{assetId}' not found.");
            }

            var ownerEntityId = await ArtworkOwnerResolver.ResolveArtworkOwnerEntityIdAsync(assetId, workRepo, ct);
            var preferredVariant = await entityAssetRepo.GetPreferredAsync(ownerEntityId.ToString(), "Logo", ct);
            var localArtworkResult = CreateLocalArtworkResult(preferredVariant?.LocalImagePath);
            if (localArtworkResult is not null)
            {
                return localArtworkResult;
            }

            return CreateArtworkPlaceholderResult();
        })
        .WithName("GetAssetLogo")
        .WithSummary("Serve uploaded logo artwork for a media asset.")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.ArtworkRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.ArtworkRead);

        return app;
    }

    /// <summary>
    /// How one queued lyrics or subtitle lookup is going, for the asset it was queued for. Null (the route answers 404) when the operation does not
    /// exist, belongs to another asset, or is not a text-track operation, so the route can never be used to read any other operation.
    /// </summary>
    internal static async Task<RefreshTextTracksResponse?> ReadTextTrackRefreshAsync(
        IMediaOperationRepository operationRepo, Guid assetId, Guid operationId, CancellationToken ct)
    {
        var operation = await operationRepo.GetByIdAsync(operationId, ct);
        if (operation is null || operation.EntityId != assetId)
        {
            return null;
        }

        var type = operation.OperationType == MediaOperationType.TextTrackLyrics ? EnrichmentType.TimedLyrics
            : operation.OperationType == MediaOperationType.TextTrackSubtitles ? EnrichmentType.Subtitles
            : (EnrichmentType?)null;
        if (type is null)
        {
            return null;
        }

        return ToTextTrackRefreshResponse(operation, assetId, type.Value);
    }

    /// <summary>
    /// The newest lyrics (or subtitle) lookup of this asset that is still queued or running, or null when none is. Reads the operation queue
    /// through the repository and answers with the same shape as the status read, so the Dashboard follows it with the same code.
    /// </summary>
    internal static async Task<RefreshTextTracksResponse?> ReadPendingTextTrackRefreshAsync(
        IMediaOperationRepository operationRepo, Guid assetId, TextTrackKind kind, CancellationToken ct)
    {
        var operationType = kind == TextTrackKind.Lyrics ? MediaOperationType.TextTrackLyrics : MediaOperationType.TextTrackSubtitles;
        var operation = await operationRepo.GetNewestUnfinishedByEntityAsync(assetId, operationType, ct);
        return operation is null
            ? null
            : ToTextTrackRefreshResponse(operation, assetId, kind == TextTrackKind.Lyrics ? EnrichmentType.TimedLyrics : EnrichmentType.Subtitles);
    }

    // The message is the Engine's own wording: a summary the lookup stored, or fixed words. A raw error (which can carry an exception's text)
    // is never sent to the caller.
    private static Guid? ActiveProfileId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(TuvimaClaimTypes.ActiveProfileId), out var value) && value != Guid.Empty ? value : null;

    private static RefreshTextTracksResponse ToTextTrackRefreshResponse(MediaOperation operation, Guid assetId, EnrichmentType type)
    {
        var finished = operation.Status is MediaOperationStatus.Succeeded
            or MediaOperationStatus.NoResult
            or MediaOperationStatus.Blocked
            or MediaOperationStatus.FailedTerminal
            or MediaOperationStatus.Cancelled
            or MediaOperationStatus.MissingConfirmed
            or MediaOperationStatus.NotApplicable
            or MediaOperationStatus.Skipped
            or MediaOperationStatus.DeadLettered;
        return new RefreshTextTracksResponse
        {
            operation_id = operation.Id,
            asset_id = assetId,
            enrichment_type = type.ToString(),
            refreshed = operation.Status == MediaOperationStatus.Succeeded,
            status = operation.Status,
            message = finished
                ? operation.ResultSummary ?? operation.MissingReason ?? "The text-track refresh finished."
                : "The text-track refresh is still running.",
        };
    }

    /// <summary>A language to search in is optional; when given it is a name or a code: letters, spaces and hyphens, at most 40 characters.</summary>
    private static bool IsValidSearchLanguage(string? value) =>
        string.IsNullOrWhiteSpace(value)
        || (value.Length <= 40 && value.All(character => char.IsLetter(character) || character is ' ' or '-' or '(' or ')'));

    /// <summary>Words a person typed to search by: absent, or plain text of at most 200 characters with no control characters.</summary>
    private static TextTrackAlternativeDto ToAlternativeDto(MediaEngine.Providers.Workers.TextTrackAlternative item) => new()
    {
        provider = item.Provider,
        provider_name = item.ProviderName,
        source_id = item.SourceId,
        language = item.Language,
        is_timed = item.IsTimed,
        confidence = item.Confidence,
        duration_match_score = item.DurationMatchScore,
        is_hearing_impaired = item.IsHearingImpaired,
        release_name = item.ReleaseName,
        preview = item.Preview,
        is_current = item.IsCurrent,
        title = item.Title,
        artist = item.Artist,
        album = item.Album,
        length_seconds = item.LengthSeconds,
        item_length_seconds = item.ItemLengthSeconds,
        preview_lines = (item.PreviewLines ?? [])
            .Select(line => new TextTrackPreviewLineDto { at_seconds = line.AtSeconds, text = line.Text })
            .ToList(),
        ends_at_seconds = item.EndsAtSeconds,
        length_check = item.LengthCheck,
        length_difference_seconds = item.LengthDifferenceSeconds,
        speech_overlap_percent = item.SpeechOverlapPercent,
        speech_offset_ms = item.SpeechOffsetMs,
    };

    private static bool IsValidSearchText(string? value) =>
        string.IsNullOrWhiteSpace(value) || (value.Length <= 200 && !value.Any(char.IsControl));

    private static bool TryParseTextTrackKind(string? value, out TextTrackKind kind)
    {
        if (string.Equals(value, "lyrics", StringComparison.OrdinalIgnoreCase))
        {
            kind = TextTrackKind.Lyrics;
            return true;
        }

        if (string.Equals(value, "subtitles", StringComparison.OrdinalIgnoreCase))
        {
            kind = TextTrackKind.Subtitles;
            return true;
        }

        kind = default;
        return false;
    }

    private static string? NormalizeArtworkSize(string? size) =>
        ArtworkVariantHelper.TryParseRenditionSize(size, out var key) ? key : null;

    /// <summary>
    /// Serves the picture at a size for an address that stays the same when the picture changes (an entity's or
    /// a file's current cover, background). These are never kept for a year: the browser checks each use. An
    /// unrecognised size means the original, as it always has on these addresses.
    /// </summary>
    private static async Task<IResult?> ServeStableAsync(
        IArtworkRenditionService renditions,
        EntityAsset? variant,
        string? size,
        CancellationToken ct)
    {
        if (variant is null)
        {
            return null;
        }

        var resolved = await renditions.ResolveAsync(variant, NormalizeArtworkSize(size), ct);
        return resolved is null ? null : ArtworkFileResults.Local(resolved.Path, ArtworkCacheMode.Revalidate);
    }

    private static IResult? CreateLocalArtworkResult(string? path) => ArtworkFileResults.Local(path);

    internal static bool HasRecognizedImageSignature(string path) => ArtworkFileResults.HasRecognizedImageSignature(path);

    internal static string GetArtworkContentType(string path) => ArtworkFileResults.GetArtworkContentType(path);

    internal static IResult CreateArtworkPlaceholderResult() => ArtworkFileResults.Placeholder();
}
