using MediaEngine.Api.Services.Events;
using MediaEngine.Application.Events;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Events;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Sends what a manual metadata save publishes through the real step that turns Engine events into the Library's one
/// outside event list (webhooks and plugins both read that list), over a real temporary data store.
/// </summary>
internal static class ManualMetadataSaveEvents
{
    public static readonly string[] SavedFields = ["title", "description"];

    public static async Task<Guid> ProjectAManualSaveAsync(IDatabaseConnection database)
    {
        var itemId = Guid.NewGuid();
        var producer = new ApplicationEventProducer(
            database,
            new ApplicationEventOutboxWriter(),
            new ApplicationEventRegistry(new PermissionRegistry()),
            new VaultLibraryRepository(database));
        var projection = new ApplicationEventProjectionPublisher(
            producer,
            new ItemInTheWatchLibrary(),
            NullLogger<ApplicationEventProjectionPublisher>.Instance,
            new NoVaultPaths());

        // The same message the manual save endpoints publish.
        await projection.ProjectAsync(
            SignalREvents.MetadataHarvested,
            new MetadataHarvestedEvent(itemId, "user_manual", SavedFields),
            default);
        return itemId;
    }

    private sealed class ItemInTheWatchLibrary : IApplicationEventResourceResolver
    {
        public Task<ApplicationEventResourceProvenance?> ResolveAsync(Guid assetId, CancellationToken ct = default) =>
            Task.FromResult<ApplicationEventResourceProvenance?>(new(Guid.NewGuid(), AccountFeatureId.Watch));
    }
}
