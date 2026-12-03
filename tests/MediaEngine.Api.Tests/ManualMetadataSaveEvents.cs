using Dapper;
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
        // A real title in the data store, sent by its Work id: that is the id every manual save passes, and the real resolver has to
        // find the library of its file from it.
        var itemId = AddATitleInTheWatchLibrary(database);
        var producer = new ApplicationEventProducer(
            database,
            new ApplicationEventOutboxWriter(),
            new ApplicationEventRegistry(new PermissionRegistry()),
            new VaultLibraryRepository(database));
        var projection = new ApplicationEventProjectionPublisher(
            producer,
            new ApplicationEventResourceResolver(database),
            NullLogger<ApplicationEventProjectionPublisher>.Instance,
            new NoVaultPaths());

        // The same message the manual save endpoints publish.
        await projection.ProjectAsync(
            SignalREvents.MetadataHarvested,
            new MetadataHarvestedEvent(itemId, "user_manual", SavedFields),
            default);
        return itemId;
    }

    private static Guid AddATitleInTheWatchLibrary(IDatabaseConnection database)
    {
        var workId = Guid.NewGuid();
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        using var connection = database.CreateConnection();
        connection.Execute(
            """
            INSERT INTO works (id, collection_id, media_type, work_kind) VALUES (@workId, NULL, 'Movies', 'standalone');
            INSERT INTO editions (id, work_id, format_label) VALUES (@editionId, @workId, 'Edition');
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, library_id)
            VALUES (@assetId, @editionId, @hash, @path, @library);
            """,
            new
            {
                workId,
                editionId,
                assetId,
                hash = Guid.NewGuid().ToString("N"),
                path = Path.Combine(Path.GetTempPath(), "manual-save-events", assetId.ToString("N")),
                library = Guid.NewGuid().ToString("D"),
            });
        return workId;
    }
}
