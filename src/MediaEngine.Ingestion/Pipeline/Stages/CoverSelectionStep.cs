using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Detection;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>Picks the picture a newly read file gets.</summary>
public sealed class CoverSelectionStep
{
    private readonly IVaultIngestionHook _vaultHook;
    private readonly VideoStillFrameService _videoFrames;
    private readonly ImportFolderRouting _importRouting;

    public CoverSelectionStep(
        IVaultIngestionHook vaultHook,
        VideoStillFrameService videoFrames,
        ImportFolderRouting importRouting)
    {
        _vaultHook = vaultHook;
        _videoFrames = videoFrames;
        _importRouting = importRouting;
    }

    /// <summary>Picks the file's picture (embedded, in its folder, from an online lookup or a still frame) and records the picture's state.</summary>
    internal async Task ApplyAsync(IngestionPipelineContext context, CancellationToken ct)
    {
        var candidate = context.Candidate;
        var result = context.ProcessorResult!;
        var resolvedMediaType = context.ResolvedMediaType;
        var canonicals = context.Canonicals;
        var assetId = context.AssetId;
        var scored = context.Scored!;
        // A file in a Vault library: its picture is kept with the Vault's own artwork and never in the shared artwork tables (WP12).
        context.IsVault = _vaultHook is not null
            && await _vaultHook.IsVaultLibraryAsync(context.Library?.Id, ct).ConfigureAwait(false);

        // Embedded art always wins; the sibling folder image (cover.jpg, folder.jpg, ...) is only a
        // fallback for Books, Audiobooks and Music files that carry no embedded picture.
        var hasEmbeddedCover = result.CoverImage is { Length: > 0 };
        context.FolderCover = hasEmbeddedCover
            ? null
            : FolderCoverImageReader.AppliesTo(resolvedMediaType)
                ? FolderCoverImageReader.TryRead(candidate.Path)
                : resolvedMediaType == MediaType.Videos && _importRouting.ResolveVideosRoot(context.Library, candidate.Path) is { } coverRoot
                    ? FolderCoverImageReader.TryReadForVideo(candidate.Path, coverRoot)
                    : null;

        // Order of covers for a video (D11): the person's own picture, a picture in its folder, the lookup thumbnail, then a
        // good still frame (never a black tile; the pick is cached).
        if (context.FolderCover is null && !hasEmbeddedCover && resolvedMediaType == MediaType.Videos)
        {
            context.FolderCover = context.LookupThumbnail;
        }

        if (context.FolderCover is null && !hasEmbeddedCover && resolvedMediaType == MediaType.Videos)
        {
            context.FolderCover = await _videoFrames.GetOrCreateAsync(candidate.Path, ct).ConfigureAwait(false);
            context.FolderCoverIsGeneratedFrame = context.FolderCover is not null;
        }

        if (context.IsVault)
        {
            context.VaultStill = hasEmbeddedCover && result.CoverImage is { } embedded
                ? new FolderCoverImage(embedded, result.CoverImageMimeType ?? "image/jpeg", candidate.Path)
                : context.FolderCover;
            context.FolderCover = null;
        }
        else if (hasEmbeddedCover || context.FolderCover is not null)
        {
            canonicals.Add(new CanonicalValue
            {
                EntityId = assetId,
                Key = MetadataFieldConstants.CoverUrl,
                Value = $"/stream/{assetId}/cover",
                LastScoredAt = scored.ScoredAt,
            });

            canonicals.AddRange(ArtworkCanonicalHelper.CreateFlags(
                assetId,
                coverState: "present",
                coverSource: hasEmbeddedCover ? CoverSourceEmbedded : CoverSourceFolder,
                heroState: "missing",
                lastScoredAt: scored.ScoredAt,
                settled: true));
        }
        else
        {
            canonicals.AddRange(ArtworkCanonicalHelper.CreateFlags(
                assetId,
                coverState: "pending",
                coverSource: null,
                heroState: "missing",
                lastScoredAt: scored.ScoredAt,
                settled: false));
        }
    }
}
