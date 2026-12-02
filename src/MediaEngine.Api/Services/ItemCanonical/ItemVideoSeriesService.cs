using MediaEngine.Contracts.Items;
using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Api.Services.ItemCanonical;

/// <summary>
/// Whether the caller may change a series, asked when the answer is needed: the connection point answers it with the request's own
/// rights check, so a series the caller cannot see looks exactly like one that is gone.
/// </summary>
internal delegate ValueTask<bool> ItemSeriesChangeCheck(Guid seriesId, CancellationToken ct);

/// <summary>
/// Whether a video stands alone or belongs to a series, the series it could join, joining and leaving one, and whether it has been
/// matched online. Joining or leaving changes how Library shows the video; nothing on disk moves. Moved out of
/// <c>ItemCanonicalEndpoints</c> unchanged (health pass WP19 file 3).
/// </summary>
internal sealed class ItemVideoSeriesService(
    IVideoSeriesRepository series,
    ISystemActivityRepository activityRepo,
    IItemCanonicalRepository itemCanonicalData,
    ICanonicalValueRepository canonicalRepo,
    IMediaAssetRepository assets,
    ILibraryFolderResolver libraries)
{
    public async Task<VideoSeriesStateResponse> GetStateAsync(Guid entityId, ItemSeriesChangeCheck mayChange, CancellationToken ct)
    {
        var workId = await itemCanonicalData.ResolveWorkIdForAssetAsync(entityId, ct) ?? entityId;
        var membership = await series.GetMembershipAsync(workId, ct);
        if (membership is null)
        {
            return new VideoSeriesStateResponse { Supported = false };
        }

        // Only series of the video's own library, and only ones this caller may change. A video already in a series is offered the
        // others too (it can move to another series); its own is left out, since that is the "stay" choice.
        var targets = new List<VideoSeriesTarget>();
        foreach (var candidate in await series.ListTargetsAsync(workId, ct))
        {
            if (candidate.ParentWorkId != membership.ParentWorkId
                && await mayChange(candidate.ParentWorkId, ct))
            {
                targets.Add(candidate);
            }
        }

        return new VideoSeriesStateResponse
        {
            Supported = true,
            InSeries = membership.ParentWorkId is not null,
            SeriesTitle = membership.SeriesTitle,
            FromFolder = membership.ParentWorkId is not null && !await series.IsSeriesChosenByUserAsync(workId, ct),
            Targets = targets.Select(target => new VideoSeriesTargetDto { Id = target.ParentWorkId, Title = target.Title, VideoCount = target.VideoCount }).ToList(),
        };
    }

    // Joining or leaving a series changes how Library shows the video. Nothing on disk moves, and the choice is saved as
    // locked claims (in the same transaction as the move) so a re-scan does not undo it.
    public async Task<ItemCanonicalOutcome<ItemCanonicalDone>> PromoteAsync(
        Guid entityId,
        VideoSeriesPromoteRequest request,
        ItemSeriesChangeCheck mayChange,
        CancellationToken ct)
    {
        var workId = await itemCanonicalData.ResolveWorkIdForAssetAsync(entityId, ct) ?? entityId;
        // A chosen series is checked like any other item the caller edits; a hidden one looks exactly like one that is gone.
        if (request.ParentId is { } chosenId && !await mayChange(chosenId, ct))
        {
            return ItemCanonicalOutcome.Conflict("That series is no longer available. Reload the page and try again.");
        }

        // The repository saves the move and the locked series fields together, so a failure leaves the video as it was.
        var change = request.ParentId is { } parentId
            ? await series.PromoteAsync(workId, parentId, ct)
            : await series.PromoteToNewSeriesAsync(workId, request.NewSeriesName ?? string.Empty, ct);
        if (change.Outcome != VideoSeriesOutcome.Done)
        {
            return change.Outcome switch
            {
                VideoSeriesOutcome.NotAVideo => ItemCanonicalOutcome.NotFound("That is not a video."),
                VideoSeriesOutcome.NameRequired => ItemCanonicalOutcome.BadRequest("Give the new series a name."),
                VideoSeriesOutcome.AlreadyInSeries => ItemCanonicalOutcome.Conflict("This video is already in a series."),
                VideoSeriesOutcome.Conflict => ItemCanonicalOutcome.Conflict("The series changed at the same moment. Reload the page and try again."),
                _ => ItemCanonicalOutcome.Conflict("That series is no longer available. Reload the page and try again."),
            };
        }

        await activityRepo.LogAsync(new SystemActivityEntry
        {
            OccurredAt = DateTimeOffset.UtcNow,
            ActionType = SystemActionType.MetadataManualOverride,
            EntityId = workId,
            EntityType = "Work",
            Detail = $"Put a video in the series {change.SeriesTitle}.",
        }, ct);
        return new ItemCanonicalDone();
    }

    public async Task<ItemCanonicalOutcome<ItemCanonicalDone>> RemoveAsync(Guid entityId, CancellationToken ct)
    {
        var workId = await itemCanonicalData.ResolveWorkIdForAssetAsync(entityId, ct) ?? entityId;
        var change = await series.RemoveAsync(workId, ct);
        if (change.Outcome != VideoSeriesOutcome.Done)
        {
            return change.Outcome switch
            {
                VideoSeriesOutcome.NotAVideo => ItemCanonicalOutcome.NotFound("That is not a video."),
                VideoSeriesOutcome.Conflict => ItemCanonicalOutcome.Conflict("The series changed at the same moment. Reload the page and try again."),
                _ => ItemCanonicalOutcome.Conflict("This video is not in a series."),
            };
        }

        await activityRepo.LogAsync(new SystemActivityEntry
        {
            OccurredAt = DateTimeOffset.UtcNow,
            ActionType = SystemActionType.MetadataManualOverride,
            EntityId = workId,
            EntityType = "Work",
            Detail = "Took a video out of its series.",
        }, ct);
        return new ItemCanonicalDone();
    }

    public async Task<VideoIdentifyStateResponse> GetIdentifyStateAsync(Guid entityId, CancellationToken ct)
    {
        var workId = await itemCanonicalData.ResolveWorkIdForAssetAsync(entityId, ct) ?? entityId;
        var membership = await series.GetMembershipAsync(workId, ct);
        if (membership is null || membership.AssetId == Guid.Empty)
        {
            return new VideoIdentifyStateResponse { Supported = false };
        }

        var values = await canonicalRepo.GetByEntityAsync(membership.AssetId, ct);
        var asset = await assets.FindByIdAsync(membership.AssetId, ct);
        return new VideoIdentifyStateResponse
        {
            Supported = true,
            Matched = values.Any(value => value.Key == MetadataFieldConstants.VideoLookupSource && !string.IsNullOrWhiteSpace(value.Value)),
            LookupEnabled = asset is not null && libraries.ResolveForPath(asset.FilePathRoot)?.YoutubeLookup == true,
        };
    }
}
