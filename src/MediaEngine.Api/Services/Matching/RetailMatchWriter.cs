using MediaEngine.Api.Http;
using MediaEngine.Api.Services.Collections;
using MediaEngine.Api.Services.EditSession;
using MediaEngine.Api.Services.ItemCanonical;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Contracts.Items;
using MediaEngine.Contracts.Matching;
using MediaEngine.Domain.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Services;
using MediaEngine.Providers.Workers;

namespace MediaEngine.Api.Services.Matching;

/// <summary>What the edit session needs from the shared retail-match write (kept small so the identity handler can be tested with a spy).</summary>
public interface IRetailMatchWriter
{
    /// <summary>Identity and details only: the item stays in its album, season or series (universal editor spec D6).</summary>
    Task<IResult> ReplaceWithoutMovingAsync(Guid entityId, ReplaceRetailMatchRequestDto request, CancellationToken ct);

    /// <summary>The cheap local checks of a retail match, with nothing written and no provider called.</summary>
    Task<IResult> CheckAsync(Guid entityId, ReplaceRetailMatchRequestDto request, CancellationToken ct);
}

/// <summary>
/// The Engine's one way to replace an item's retail match: the services the write needs, gathered so the editor's retail-match
/// action and the edit session's identity change run the very same code (<c>ReplaceRetailMatchCoreAsync</c>).
/// </summary>
public sealed partial class RetailMatchWriter(
    IMetadataClaimRepository claimRepo,
    ICanonicalValueRepository canonicalRepo,
    IBridgeIdRepository bridgeIdRepo,
    ISystemActivityRepository activityRepo,
    IEventPublisher publisher,
    ICollectionRepository collectionRepo,
    IWorkRepository workRepo,
    IReviewQueueRepository reviewRepo,
    IHydrationPipelineService pipeline,
    AlbumTrackManifestService albumTrackManifestService,
    CoverArtWorker coverArtWorker,
    TimelineRecorder timeline,
    IItemCanonicalRepository itemCanonicalData,
    IHierarchyAlignmentService hierarchyAlignment,
    ProviderApiClient tvdb,
    MusicBrainzReleaseClient musicBrainz,
    AppleRetailClient apple,
    IEnumerable<IExternalMetadataProvider> externalProviders,
    ILoggerFactory loggerFactory,
    IExternalLookupGuard lookupGuard,
    EditorProviderNames providerNames) : IRetailMatchWriter
{
    /// <summary>The endpoint's own retail-match action: identity, details and, where the match names a different parent, the move.</summary>
    internal Task<ItemCanonicalOutcome<ItemCanonicalApplyResponseDto>> ReplaceAsync(Guid entityId, ReplaceRetailMatchRequestDto request, CancellationToken ct) =>
        ReplaceRetailMatchCoreAsync(entityId, request, allowParentMove: true, validateOnly: false, ct);

    /// <summary>
    /// The edit session's identity change (universal editor spec D6): identity and details only. The item stays in its album,
    /// season or series; moving it is a separate relationship change.
    /// </summary>
    public async Task<IResult> ReplaceWithoutMovingAsync(Guid entityId, ReplaceRetailMatchRequestDto request, CancellationToken ct) =>
        (await ReplaceRetailMatchCoreAsync(entityId, request, allowParentMove: false, validateOnly: false, ct)).ToResult();

    /// <summary>The cheap local checks of a retail match, with nothing written and no provider called.</summary>
    public async Task<IResult> CheckAsync(Guid entityId, ReplaceRetailMatchRequestDto request, CancellationToken ct) =>
        (await ReplaceRetailMatchCoreAsync(entityId, request, allowParentMove: false, validateOnly: true, ct)).ToResult();
}
