using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors;
using MediaEngine.Processors.Models;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>What a file's folder and an online lookup say about it before it is scored: audiobook folders, video series and sections, and YouTube.</summary>
public sealed class VideoHints
{
    private readonly IProviderAudienceGate _audienceGate;
    private readonly IVideoOnlineLookup _videoLookup;
    private readonly IVideoLibraryReader _videoReader;
    private readonly UnmatchedFileMarker _unmatchedMarker;
    private readonly ImportFolderRouting _importRouting;

    public VideoHints(
        IProviderAudienceGate audienceGate,
        IVideoOnlineLookup videoLookup,
        IVideoLibraryReader videoReader,
        UnmatchedFileMarker unmatchedMarker,
        ImportFolderRouting importRouting)
    {
        _audienceGate = audienceGate;
        _videoLookup = videoLookup;
        _videoReader = videoReader;
        _unmatchedMarker = unmatchedMarker;
        _importRouting = importRouting;
    }

    /// <summary>
    /// The normal YouTube lookup for a file whose name or <c>.info.json</c> carries a YouTube ID, under the gates ingestion uses: the
    /// library asks YouTube (the YouTube kind, never a plain kind), and the Vault and adult-content gate allows it. Only the ID leaves the
    /// machine. Returns the result with the lookup merged in, or unchanged when any gate says no or the lookup finds nothing.
    /// </summary>
    internal async Task<ProcessorResult> MergeYoutubeLookupAsync(ProcessorResult result, LibraryFolderEntry? library, CancellationToken ct)
    {
        if (library?.AsksYoutube != true
            || !await _audienceGate.MayAskAboutLibraryAsync("youtube", library.Id, ct).ConfigureAwait(false)
            || result.Claims.FirstOrDefault(claim => claim.Key == MetadataFieldConstants.YoutubeVideoId)?.Value is not { } youtubeId
            || await _videoLookup.LookupAsync(youtubeId, ct).ConfigureAwait(false) is not { } online)
        {
            return result;
        }

        return _videoReader.Merge(result, online);
    }

    /// <summary>
    /// A file in a YouTube library with no YouTube ID, in its name or its <c>.info.json</c>, cannot be matched (Library setup spec D18, D34):
    /// it stays exactly where it is, is marked Unmatched with reason <c>no_youtube_id</c>, and is never looked up. A file that has an ID is
    /// not marked here. A library that is not the YouTube kind never marks anything: a plain kind is never Unmatched (D38).
    /// </summary>
    internal async Task MarkYoutubeFileWithoutIdUnmatchedAsync(IngestionPipelineContext context, CancellationToken ct)
    {
        if (context.IsVault
            || context.ResolvedMediaType != MediaType.Videos
            || context.Library is not { LookupMode: LibraryLookupMode.YouTube, Id: { Length: > 0 } libraryId }
            || context.ProcessorResult is not { } result
            || _importRouting.ResolveVideosRoot(context.Library, context.Candidate.Path) is null
            || result.Claims.Any(claim => claim.Key == MetadataFieldConstants.YoutubeVideoId && !string.IsNullOrWhiteSpace(claim.Value)))
        {
            return;
        }

        await _unmatchedMarker.MarkNoYoutubeIdAsync(context.AssetId, libraryId, context.Candidate.Path, ct).ConfigureAwait(false);
    }

    /// <summary>Applies what the folder says about the file (an audiobook's author and title, a video's series and sections) and, for a YouTube library, the online lookup.</summary>
    internal async Task<Processors.Models.ProcessorResult> ApplyLocalHintsAsync(IngestionPipelineContext context, CancellationToken ct)
    {
        var candidate = context.Candidate;
        var result = context.ProcessorResult!;
        if (_importRouting.ResolveAudiobookHintRoot(context.Library, candidate.Path) is { } audiobookSource)
        {
            result = context.ProcessorResult = Services.AudiobookFolderHints.Apply(result, audiobookSource);
        }
        if (_importRouting.ResolveVideosRoot(context.Library, candidate.Path) is { } videosRoot)
        {
            result = context.ProcessorResult = _videoReader.Apply(result, videosRoot);
            // Stage 1 lookup (D7): only the YouTube ID leaves the machine, and only in a YouTube library (or a library with no kind
            // whose own switch is on). A plain kind (Other videos) never asks, whatever its youtube_lookup field says (Library setup D38).
            if (context.Library?.AsksYoutube == true
                // YouTube is never asked about a Vault file, whatever the library's own switch says (Videos spec D21, D26).
                && await _audienceGate.MayAskAboutLibraryAsync("youtube", context.Library.Id, ct).ConfigureAwait(false)
                && result.Claims.FirstOrDefault(claim => claim.Key == MetadataFieldConstants.YoutubeVideoId)?.Value is { } youtubeId
                && await _videoLookup.LookupAsync(youtubeId, ct).ConfigureAwait(false) is { } online)
            {
                result = context.ProcessorResult = _videoReader.Merge(result, online);
                context.LookupThumbnail = online.Thumbnail is { Length: > 0 } && online.ThumbnailMimeType is { } thumbnailMime
                    ? new FolderCoverImage(online.Thumbnail, thumbnailMime, "youtube")
                    : null;
            }
        }

        return result;
    }
}
