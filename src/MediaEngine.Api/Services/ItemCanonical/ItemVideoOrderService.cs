using MediaEngine.Domain.Constants;
using MediaEngine.Contracts.Items;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Api.Services.EditSession;
using MediaEngine.Ingestion.Organise;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Api.Services.ItemCanonical;

/// <summary>
/// The order of the videos of a series and the optional rename of their files to match it. The order is Library's own (saved as the
/// videos' positions, never a file name); renaming reuses the organise job's file mover and folder rules. Moved out of
/// <c>ItemCanonicalEndpoints</c> unchanged (health pass WP19 file 3).
/// </summary>
internal sealed class ItemVideoOrderService(
    IVideoOrderRepository order,
    VideoOrderWriter writer,
    VideoOrderRenamer renamer,
    ISystemActivityRepository activityRepo,
    IItemCanonicalRepository itemCanonicalData)
{
    public async Task<VideoOrderResponse> GetAsync(Guid entityId, CancellationToken ct)
    {
        var workId = await itemCanonicalData.ResolveWorkIdForAssetAsync(entityId, ct) ?? entityId;
        var groups = await order.LoadAsync(workId, ct);
        var dtos = new List<VideoOrderGroupDto>();
        foreach (var group in groups)
        {
            dtos.Add(new VideoOrderGroupDto
            {
                ParentId = group.ParentWorkId,
                Title = group.Title,
                Entries = group.Entries.Select(entry => new VideoOrderEntryDto { Id = entry.WorkId, Title = entry.Title, FileName = entry.FileName, AddedAt = entry.AddedAt }).ToList(),
                CanRenameFiles = await renamer.CanRenameAllAsync(group.Entries.Select(entry => entry.AssetId), ct),
            });
        }

        return new VideoOrderResponse { Groups = dtos };
    }

    // The order is Tuvima's own: it is saved as the videos' positions and never renames a file.
    public async Task<ItemCanonicalOutcome<ItemCanonicalDone>> SaveAsync(Guid entityId, VideoOrderRequest request, CancellationToken ct)
    {
        var workId = await itemCanonicalData.ResolveWorkIdForAssetAsync(entityId, ct) ?? entityId;
        var allowed = (await order.LoadAsync(workId, ct)).Any(group => group.ParentWorkId == request.ParentId);
        if (!allowed)
        {
            return ItemCanonicalOutcome.NotFound("These videos are not part of that series.");
        }

        if (await writer.SaveAsync(request.ParentId, request.OrderedIds, ct) is null)
        {
            return ItemCanonicalOutcome.Conflict("The list of videos changed. Reload the page and try again.");
        }

        return new ItemCanonicalDone();
    }

    // Renaming is optional and never part of saving an order. It reuses the organise job's file mover and its folder rules:
    // only Managed folders are touched, and a group with one video in an as-is or read-only folder is refused whole.
    public async Task<ItemCanonicalOutcome<VideoRenameResponse>> RenameAsync(Guid entityId, VideoRenameRequest request, CancellationToken ct)
    {
        var workId = await itemCanonicalData.ResolveWorkIdForAssetAsync(entityId, ct) ?? entityId;
        var series = (await order.LoadAsync(workId, ct)).FirstOrDefault(candidate => candidate.ParentWorkId == request.ParentId);
        if (series is null)
        {
            return ItemCanonicalOutcome.NotFound("These videos are not part of that series.");
        }

        if (!await renamer.CanRenameAllAsync(series.Entries.Select(entry => entry.AssetId), ct))
        {
            return ItemCanonicalOutcome.Conflict("Library can only rename files in a Managed folder. Some of these videos are in a folder it only reads, or a file is missing.");
        }

        var result = await renamer.RenameAsync(series.Entries.Select(entry => new VideoRenameItem(entry.AssetId, entry.Title)).ToList(), ct);
        await activityRepo.LogAsync(new SystemActivityEntry
        {
            OccurredAt = DateTimeOffset.UtcNow,
            ActionType = SystemActionType.PathUpdated,
            EntityId = request.ParentId,
            EntityType = "Work",
            Detail = $"Renamed {result.Renamed} video files to match their order.",
        }, ct);
        return new VideoRenameResponse { Renamed = result.Renamed, Skipped = result.Skipped + result.Failed };
    }
}
