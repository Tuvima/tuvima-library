using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Api.Services.View;

/// <summary>What a person does to an item's place in the library: archive it, move it to Trash, or bring it back.</summary>
internal enum ViewItemLifecycle
{
    Archive,
    Trash,
    Restore,
}

/// <summary>
/// Changing one item's state: favourite, hidden, archive, Trash and restore. Only the item's owner may, and favouring, hiding or moving a
/// document (or an item of a kind the profile may not use) is answered "not found" so a profile never learns the item exists.
/// </summary>
internal sealed class ViewItemStateService(
    IViewRequestProfileContext identity,
    IViewProfileRepository preferences,
    IViewResourceAuthorizationService authorization,
    ILocalAssetRepository assets)
{
    public Task<ViewOutcome<ViewDone>> SetFavoriteAsync(Guid id, bool value, CancellationToken ct) =>
        SetFlagAsync(id, (repo, itemId, token) => repo.SetFlagsAsync(itemId, value, null, token), ct);

    public Task<ViewOutcome<ViewDone>> SetHiddenAsync(Guid id, bool value, CancellationToken ct) =>
        SetFlagAsync(id, (repo, itemId, token) => repo.SetFlagsAsync(itemId, null, value, token), ct);

    private async Task<ViewOutcome<ViewDone>> SetFlagAsync(Guid id,
        Func<ILocalAssetRepository, Guid, CancellationToken, Task<bool>> operation, CancellationToken ct)
    {
        var decision = await ViewAccessChecks.AuthorizeOwnedItemAsync(id, identity, authorization, ct);
        if (!decision.IsAllowed)
        {
            return ViewOutcome.Denied(decision.Outcome);
        }

        // Favouriting or hiding a document would change what the Documents page shows, so it needs Documents.
        if (await ViewAccessChecks.DocumentsBlockedAsync(id, assets, identity, preferences, ct))
        {
            return ViewOutcome.Missing();
        }

        if (await ViewAccessChecks.OtherKindBlockedAsync(id, assets, identity, preferences, ct))
        {
            return ViewOutcome.Missing();
        }

        return await operation(assets, id, ct) ? ViewOutcome.NoContent() : ViewOutcome.Missing();
    }

    public async Task<ViewOutcome<ViewDone>> SetLifecycleAsync(Guid id, ViewItemLifecycle action, CancellationToken ct)
    {
        var state = action switch
        {
            ViewItemLifecycle.Archive => LocalAssetLifecycleState.Archived,
            ViewItemLifecycle.Trash => LocalAssetLifecycleState.Trashed,
            _ => LocalAssetLifecycleState.Active,
        };

        var decision = await ViewAccessChecks.AuthorizeOwnedItemAsync(id, identity, authorization, ct);
        if (!decision.IsAllowed)
        {
            return ViewOutcome.Denied(decision.Outcome);
        }

        // Archive, trash and restore move a document in or out of the Documents page, so they need Documents.
        if (await ViewAccessChecks.DocumentsBlockedAsync(id, assets, identity, preferences, ct))
        {
            return ViewOutcome.Missing();
        }

        if (await ViewAccessChecks.OtherKindBlockedAsync(id, assets, identity, preferences, ct))
        {
            return ViewOutcome.Missing();
        }

        // An item with a file in a linked (read-only) folder cannot go to Trash. Restoring one that is already
        // there, and archiving, stay available.
        if (state == LocalAssetLifecycleState.Trashed && assets.GetReadOnlyItemIds([id], ct).Contains(id))
        {
            return ViewOutcome.Conflict(ViewDocumentBulkReasonCodes.ReadOnlySource, ViewRefusals.ReadOnlyTrash);
        }

        return await assets.SetLifecycleStateAsync(id, state, ct) ? ViewOutcome.NoContent() : ViewOutcome.Missing();
    }
}
