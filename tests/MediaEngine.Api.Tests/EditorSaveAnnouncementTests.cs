using Dapper;
using MediaEngine.Api.Services.Events;
using MediaEngine.Application.EditSession;
using MediaEngine.Application.Events;
using MediaEngine.Contracts.Editing;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.TestSupport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Save changes in the universal editor tells the rest of the app what was saved, the same way every other manual save does: one
/// "MetadataHarvested" message from "user_manual" naming the item and what changed. The Dashboard windows, webhooks and plugins all read it.
/// A check that saves nothing, and a save that is put back, say nothing.
/// </summary>
public sealed class EditorSaveAnnouncementTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_editor_announce_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly SpyPublisher _published = new();

    public EditorSaveAnnouncementTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
    }

    public void Dispose()
    {
        _database.Dispose();
        TestTemp.DeleteDatabase(_databasePath);
    }

    [Fact]
    public async Task Save_OfADetailsChange_PublishesTheManualMetadataMessage_WithTheItemAndTheChangedFields()
    {
        var itemId = Guid.NewGuid();
        var service = Service(new SpyHandler(EditSessionChangeKinds.Details));

        var result = await service.RunAsync(Request(Details(itemId, "title", "description")), new Dictionary<Guid, string>());

        Assert.True(result.DataSaved);
        var message = Assert.Single(_published.Messages);
        Assert.Equal(SignalREvents.MetadataHarvested, message.Name);
        var payload = Assert.IsType<MetadataHarvestedEvent>(message.Payload);
        Assert.Equal(itemId, payload.EntityId);
        Assert.Equal("user_manual", payload.ProviderName);
        Assert.Equal(["title", "description"], payload.UpdatedFields);
    }

    [Fact]
    public async Task Save_OfSeveralChangesToOneItem_PublishesOneMessageNamingEveryChangedThing()
    {
        var itemId = Guid.NewGuid();
        var service = Service(new SpyHandler(EditSessionChangeKinds.Details), new SpyHandler(EditSessionChangeKinds.Artwork));

        await service.RunAsync(
            Request(Details(itemId, "title"), new EditSessionChange { Id = "art", Kind = EditSessionChangeKinds.Artwork, EntityId = itemId, Slot = "CoverArt" }),
            new Dictionary<Guid, string>());

        var payload = Assert.IsType<MetadataHarvestedEvent>(Assert.Single(_published.Messages).Payload);
        Assert.Equal(itemId, payload.EntityId);
        Assert.Equal(["title", "artwork"], payload.UpdatedFields);
    }

    [Fact]
    public async Task Save_OfChangesToTwoItems_PublishesOneMessageForEach()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var service = Service(new SpyHandler(EditSessionChangeKinds.Details));

        await service.RunAsync(Request(Details(first, "title"), DetailsWithId(second, "title", "d2")), new Dictionary<Guid, string>());

        Assert.Equal(
            new[] { first, second }.Order(),
            _published.Messages.Select(message => ((MetadataHarvestedEvent)message.Payload).EntityId).Order());
    }

    [Fact]
    public async Task Preview_OfAChange_PublishesNothing()
    {
        var service = Service(new SpyHandler(EditSessionChangeKinds.Details));

        await service.RunAsync(Request(preview: true, Details(Guid.NewGuid(), "title")), new Dictionary<Guid, string>());

        Assert.Empty(_published.Messages);
    }

    [Fact]
    public async Task Save_ThatIsPutBackBecauseALaterChangeFailed_PublishesNothing()
    {
        var service = Service(new SpyHandler(EditSessionChangeKinds.Details), new SpyHandler(EditSessionChangeKinds.Artwork, fail: true));
        var itemId = Guid.NewGuid();

        var result = await service.RunAsync(
            Request(Details(itemId, "title"), new EditSessionChange { Id = "art", Kind = EditSessionChangeKinds.Artwork, EntityId = itemId, Slot = "CoverArt" }),
            new Dictionary<Guid, string>());

        Assert.False(result.DataSaved);
        Assert.Empty(_published.Messages);
    }

    [Fact]
    public async Task Save_WhenTheMessageCannotBeSent_StillSavesAndSaysSo()
    {
        _published.Fail = true;
        var service = Service(new SpyHandler(EditSessionChangeKinds.Details));

        var result = await service.RunAsync(Request(Details(Guid.NewGuid(), "title")), new Dictionary<Guid, string>());

        Assert.True(result.DataSaved);
        Assert.All(result.Changes, change => Assert.Equal(EditSessionChangeStatuses.Ok, change.Status));
    }

    [Fact]
    public async Task Save_OfATitleByItsWorkId_IsRecordedAsAMetadataUpdatedEventOfThatTitle()
    {
        var (workId, _) = AddTitle("Movies", Guid.NewGuid());
        var service = Service(new SpyHandler(EditSessionChangeKinds.Details));
        _published.Projection = ProjectionOverTheRealStore();

        await service.RunAsync(Request(Details(workId, "title")), new Dictionary<Guid, string>());

        using var connection = _database.CreateConnection();
        var rows = connection.Query<(string EventType, string SubjectId, string Feature)>(
            "SELECT event_type AS EventType, subject_id AS SubjectId, feature_id AS Feature FROM application_events ORDER BY sequence").ToList();
        Assert.Contains(("metadata.updated", workId.ToString("D"), "watch"), rows);
        Assert.Contains(rows, row => row.EventType == "library.item_updated");
    }

    [Fact]
    public async Task Save_OfATitleWhoseFileHasNoLibrary_RecordsNothingAndLogsAWarning()
    {
        var log = new RecordingLogger<ApplicationEventProjectionPublisher>();
        var service = Service(new SpyHandler(EditSessionChangeKinds.Details));
        _published.Projection = ProjectionOverTheRealStore(log);
        var (workId, assetId) = AddTitle("Movies", library: null);

        await service.RunAsync(Request(Details(workId, "title")), new Dictionary<Guid, string>());

        using var connection = _database.CreateConnection();
        Assert.Equal(0, connection.ExecuteScalar<long>("SELECT COUNT(*) FROM application_events"));
        var warning = Assert.Single(log.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.Contains(workId.ToString("D"), warning.Message);
    }

    [Fact]
    public async Task Save_OfSomethingThatIsNotAFileOrATitleWithFiles_RecordsNothingAndLogsNoWarning()
    {
        // A person, a Series, a Universe or a show with no files of its own has no library to report under; saving one is routine.
        var log = new RecordingLogger<ApplicationEventProjectionPublisher>();
        var service = Service(new SpyHandler(EditSessionChangeKinds.Details));
        _published.Projection = ProjectionOverTheRealStore(log);
        var unknown = Guid.NewGuid();

        await service.RunAsync(Request(Details(unknown, "title")), new Dictionary<Guid, string>());

        using var connection = _database.CreateConnection();
        Assert.Equal(0, connection.ExecuteScalar<long>("SELECT COUNT(*) FROM application_events"));
        Assert.DoesNotContain(log.Entries, entry => entry.Level >= LogLevel.Warning);
        // Not silent: the id is named at Debug.
        Assert.Contains(log.Entries, entry => entry.Level == LogLevel.Debug && entry.Message.Contains(unknown.ToString("D"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Save_OfTheSameItemInSeveralChanges_AnnouncesAndLooksItUpOnce()
    {
        var itemId = Guid.NewGuid();
        var service = Service(new SpyHandler(EditSessionChangeKinds.Details), new SpyHandler(EditSessionChangeKinds.Artwork), new SpyHandler(EditSessionChangeKinds.Identity));

        await service.RunAsync(
            Request(
                Details(itemId, "title"),
                new EditSessionChange { Id = "art", Kind = EditSessionChangeKinds.Artwork, EntityId = itemId, Slot = "CoverArt" },
                new EditSessionChange { Id = "id", Kind = EditSessionChangeKinds.Identity, EntityId = itemId, TargetId = "x" }),
            new Dictionary<Guid, string>());

        Assert.Single(_published.Messages);
    }

    private ApplicationEventProjectionPublisher ProjectionOverTheRealStore(ILogger<ApplicationEventProjectionPublisher>? log = null)
    {
        var producer = new ApplicationEventProducer(
            _database,
            new ApplicationEventOutboxWriter(),
            new ApplicationEventRegistry(new PermissionRegistry()),
            new VaultLibraryRepository(_database));
        return new ApplicationEventProjectionPublisher(
            producer,
            new ApplicationEventResourceResolver(_database),
            log ?? NullLogger<ApplicationEventProjectionPublisher>.Instance,
            new NoVaultPaths());
    }

    private EditSessionService Service(params IEditSessionChangeHandler[] handlers) =>
        new(handlers, NullLogger<EditSessionService>.Instance, _published);

    private static EditSessionRequest Request(params EditSessionChange[] changes) => new() { Changes = [.. changes] };

    private static EditSessionRequest Request(bool preview, params EditSessionChange[] changes) => new() { PreviewOnly = preview, Changes = [.. changes] };

    private static EditSessionChange Details(Guid itemId, params string[] keys) => Details(itemId, keys, "d1");

    private static EditSessionChange DetailsWithId(Guid itemId, string key, string id) => Details(itemId, [key], id);

    private static EditSessionChange Details(Guid itemId, string[] keys, string id) => new()
    {
        Id = id,
        Kind = EditSessionChangeKinds.Details,
        EntityId = itemId,
        Fields = keys.Select(key => new EditSessionFieldChange { Key = key, Value = "x" }).ToList(),
    };

    private (Guid WorkId, Guid AssetId) AddTitle(string mediaType, Guid? library)
    {
        var workId = Guid.NewGuid();
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute(
            """
            INSERT INTO works (id, collection_id, media_type, work_kind) VALUES (@workId, NULL, @mediaType, 'standalone');
            INSERT INTO editions (id, work_id, format_label) VALUES (@editionId, @workId, 'Edition');
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, library_id)
            VALUES (@assetId, @editionId, @hash, @path, @library);
            """,
            new
            {
                workId,
                editionId,
                assetId,
                mediaType,
                hash = Guid.NewGuid().ToString("N"),
                path = Path.Combine(Path.GetTempPath(), "editor-announce", assetId.ToString("N")),
                library = library?.ToString("D"),
            });
        return (workId, assetId);
    }

    /// <summary>A handler that saves every change it is given, or fails them all.</summary>
    private sealed class SpyHandler(string kind, bool fail = false) : IEditSessionChangeHandler
    {
        public string Kind => kind;

        public Task<string?> CheckAsync(EditSessionChange change, CancellationToken ct = default) => Task.FromResult<string?>(null);

        public Task<Func<CancellationToken, Task>?> ApplyAsync(EditSessionChange change, CancellationToken ct = default) =>
            fail
                ? throw new InvalidOperationException("It could not be saved.")
                : Task.FromResult<Func<CancellationToken, Task>?>(_ => Task.CompletedTask);
    }

    /// <summary>
    /// Stands in for the live-update publisher. Like the Engine's, it hands every message to the step that records the outside event list
    /// (when one is given) and keeps a copy for the test to read.
    /// </summary>
    private sealed class SpyPublisher : IEventPublisher
    {
        public List<(string Name, object Payload)> Messages { get; } = [];

        public ApplicationEventProjectionPublisher? Projection { get; set; }

        public bool Fail { get; set; }

        public async Task PublishAsync<TPayload>(string eventName, TPayload payload, CancellationToken ct = default) where TPayload : notnull
        {
            if (Fail)
            {
                throw new InvalidOperationException("The live update could not be sent.");
            }

            Messages.Add((eventName, payload));
            if (Projection is not null)
            {
                await Projection.ProjectAsync(eventName, payload, ct);
            }
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
