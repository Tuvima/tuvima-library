using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Services.ItemCanonical;

/// <summary>The refusals more than one item action makes the same way.</summary>
internal static class ItemCanonicalRefusals
{
    /// <summary>The plain refusal for a retail match on an item whose library never looks anything up, or null when the item may be matched.</summary>
    internal static async Task<ItemCanonicalFailure?> RefuseInLibraryThatNeverLooksAnythingUpAsync(IExternalLookupGuard lookupGuard, Guid assetId, CancellationToken ct) =>
        await lookupGuard.BlocksEntityAsync(assetId, ct)
            ? ItemCanonicalOutcome.Conflict("This item's library never looks anything up, so a retail match can't be applied. Change what this folder is to look it up.")
            : null;
}
