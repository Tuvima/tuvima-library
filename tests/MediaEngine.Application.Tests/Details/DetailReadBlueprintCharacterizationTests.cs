using System.Reflection;
using Dapper;
using MediaEngine.Application.Details.Internals;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Details;
using MediaEngine.TestSupport;

namespace MediaEngine.Application.Tests;

/// <summary>
/// Pins three detail-page reads that no other test reaches (more albums by the same artist, the fallback manifest rows
/// for a parent container, and the older series member list), so the query text can move into the data store module
/// (WP18 group 2) without changing what is shown. They were written against the reads before they moved and pass
/// unchanged after it.
/// </summary>
public sealed class DetailReadBlueprintCharacterizationTests : IDisposable
{
    private const BindingFlags NonPublic = BindingFlags.Instance | BindingFlags.NonPublic;

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"detail_blueprints_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _db;

    public DetailReadBlueprintCharacterizationTests()
    {
        DapperConfiguration.Configure();
        _db = new DatabaseConnection(_path);
        _db.InitializeSchema();
        _db.RunStartupChecks();
    }

    public void Dispose()
    {
        try { _db.Dispose(); } catch { }
        TestTemp.ReleaseSqlitePool(_path);
        try { File.Delete(_path); } catch { }
    }

    [Fact]
    public async Task MoreByTheArtist_ListsTheAlbumRootOfEveryOwnedMusicWorkByThatArtist_AndNothingElse()
    {
        var artist = SeedPerson("Some Artist");
        var otherArtist = SeedPerson("Another Artist");

        var albumOne = SeedWork("Music", parent: null);
        var trackOne = SeedWork("Music", albumOne);
        var trackOneB = SeedWork("Music", albumOne);
        SeedAsset(trackOne);
        SeedAsset(trackOneB);
        SeedArtist(trackOne, "Some Artist");
        SeedArtist(trackOneB, "Some Artist");

        var standaloneTrack = SeedWork("Music", parent: null);
        SeedAsset(standaloneTrack);
        SeedArtist(standaloneTrack, "some artist");

        var otherAlbum = SeedWork("Music", parent: null);
        var otherTrack = SeedWork("Music", otherAlbum);
        SeedAsset(otherTrack);
        SeedArtist(otherTrack, "Another Artist");

        var audiobook = SeedWork("Audiobooks", parent: null);
        SeedAsset(audiobook);
        SeedArtist(audiobook, "Some Artist");

        var pending = SeedWork("Music", parent: null, ready: false);
        SeedAsset(pending);
        SeedArtist(pending, "Some Artist");

        var composer = SeedWork("Music", SeedWork("Music", parent: null));
        SeedAsset(composer);
        SeedArray(composer, "composer", "Some Artist");

        using var connection = _db.CreateConnection();
        var credits = await DetailCollectionReadRepository.FindOwnedMusicAlbumCreditsAsync(connection, artist, default);
        Assert.Equal(new HashSet<(Guid, Guid)> { (albumOne, trackOne), (albumOne, trackOneB), (standaloneTrack, standaloneTrack) },
            credits.Select(c => (c.RootId, c.WorkId)).ToHashSet());
        var others = await DetailCollectionReadRepository.FindOwnedMusicAlbumCreditsAsync(connection, otherArtist, default);
        var other = Assert.Single(others);
        Assert.Equal((otherAlbum, otherTrack), (other.RootId, other.WorkId));
    }

    [Fact]
    public async Task SameTrackWithTwoAssetsKeepsTheCreditedFileAndFollowsEdits()
    {
        var person = SeedPerson("Solo");
        var album = SeedWork("Music", null);
        var work = SeedWork("Music", album);
        var credited = SeedAsset(work);
        var alternate = SeedAsset(work);
        SeedArtist(credited, "Solo");
        SeedArray(alternate, "performer", "Solo");
        using var db = _db.CreateConnection();
        async Task<Guid[]> Proofs() =>
            (await DetailCollectionReadRepository.FindOwnedMusicAlbumCreditsAsync(db, person, default))
                .Select(c => c.AssetId).ToArray();
        Assert.Equal([credited], await Proofs());
        db.Execute("UPDATE canonical_value_arrays SET value = 'Changed' WHERE entity_id = @credited", new { credited });
        Assert.Empty(await Proofs());
        SeedArtist(alternate, "Solo");
        Assert.Equal([alternate], await Proofs());
        db.Execute("UPDATE media_assets SET is_orphaned = 1 WHERE id = @alternate", new { alternate });
        Assert.Empty(await Proofs());
    }

    [Fact]
    public async Task ManifestRowsForAParentContainer_AreTheOnesWhoseParentIsThatContainer_OfTheAskedKind_InSortOrder()
    {
        var collection = SeedCollection();
        SeedManifestItem(collection, "Q-SERIES-A", "Q-SECOND", "Second", sortOrder: 2, mediaType: "Books", parent: "Q-UNIVERSE");
        SeedManifestItem(collection, "Q-SERIES-A", "Q-FIRST", "First", sortOrder: 1, mediaType: "Books", parent: "Q-UNIVERSE");
        SeedManifestItem(collection, "Q-SERIES-B", "Q-UNSORTED-B", "Beta", sortOrder: null, mediaType: "Books", parent: "Q-UNIVERSE");
        SeedManifestItem(collection, "Q-SERIES-B", "Q-UNSORTED-A", "Alpha", sortOrder: null, mediaType: "Books", parent: "Q-UNIVERSE");
        SeedManifestItem(collection, "Q-SERIES-C", "Q-FILM", "A Film", sortOrder: 0, mediaType: "Movies", parent: "Q-UNIVERSE");
        SeedManifestItem(collection, "Q-SERIES-D", "Q-ELSEWHERE", "Elsewhere", sortOrder: 0, mediaType: "Books", parent: "Q-OTHER-UNIVERSE");

        var orchestrator = NewOrchestrator();
        var load = typeof(DetailCompositionOrchestrator).GetMethod("LoadManifestItemsForSequenceContainerAsync", NonPublic)!;

        var books = await (Task<IReadOnlyList<SeriesManifestItemRecord>>)load.Invoke(orchestrator, ["Q-UNIVERSE", "Books", CancellationToken.None])!;
        Assert.Equal(["Q-FIRST", "Q-SECOND", "Q-UNSORTED-A", "Q-UNSORTED-B"], books.Select(item => item.ItemQid).ToArray());
        Assert.Equal(["Q-SERIES-A", "Q-SERIES-A", "Q-SERIES-B", "Q-SERIES-B"], books.Select(item => item.SeriesQid).ToArray());
        Assert.All(books, item => Assert.Equal("Q-UNIVERSE", item.ParentCollectionQid));

        var any = await (Task<IReadOnlyList<SeriesManifestItemRecord>>)load.Invoke(orchestrator, ["Q-UNIVERSE", null, CancellationToken.None])!;
        Assert.Equal(["Q-FILM", "Q-FIRST", "Q-SECOND", "Q-UNSORTED-A", "Q-UNSORTED-B"], any.Select(item => item.ItemQid).ToArray());

        var none = await (Task<IReadOnlyList<SeriesManifestItemRecord>>)load.Invoke(orchestrator, ["Q-NOBODY", "Books", CancellationToken.None])!;
        Assert.Empty(none);
    }

    [Fact]
    public async Task OlderSeriesMembers_AddAPlaceholderForEveryPositionNotOwned_InPositionOrder_WithABookNumberWhenUnlabelled()
    {
        SeedMember("Q-SERIES", "Q-M1", "Owned One", "1");
        SeedMember("Q-SERIES", "Q-M10", "Tenth", "10");
        SeedMember("Q-SERIES", "Q-M2", "Second", "2");
        SeedMember("Q-SERIES", "Q-M3", null, "3");
        SeedMember("Q-SERIES", "Q-MX", "No Position", null);
        SeedMember("Q-OTHER", "Q-M4", "Other Series", "4");

        var owned = new SequenceItemViewModel
        {
            Id = Guid.NewGuid().ToString("D"),
            EntityType = DetailEntityType.Book,
            Title = "Owned One",
            PositionNumber = 1,
            PositionSort = 1d,
            IsOwned = true,
        };

        var merged = await (Task<List<SequenceItemViewModel>>)typeof(DetailCompositionOrchestrator)
            .GetMethod("MergeLegacySequenceMemberPlaceholdersAsync", NonPublic)!
            .Invoke(NewOrchestrator(), [new List<SequenceItemViewModel> { owned }, "Q-SERIES", DetailEntityType.Book, CancellationToken.None])!;

        Assert.Equal(["Owned One", "Second", "Book 3", "Tenth"], merged.Select(item => item.Title).ToArray());
        Assert.Equal([true, false, false, false], merged.Select(item => item.IsOwned).ToArray());
        Assert.Equal([1, 2, 3, 10], merged.Select(item => item.PositionNumber).ToArray());
        Assert.Equal(["missing-Q-SERIES-2", "missing-Q-SERIES-3", "missing-Q-SERIES-10"], merged.Skip(1).Select(item => item.Id).ToArray());
    }

    private DetailCompositionOrchestrator NewOrchestrator() =>
        new(_db, null!, null!, null!, null!, new SeriesManifestRepository(_db), null!);

    private Guid SeedPerson(string name)
    {
        var id = Guid.NewGuid();
        using var connection = _db.CreateConnection();
        connection.Execute(
            "INSERT INTO persons (id, name, created_at) VALUES (@id, @name, CURRENT_TIMESTAMP);",
            new { id, name });
        return id;
    }

    private Guid SeedWork(string mediaType, Guid? parent, bool ready = true)
    {
        var id = Guid.NewGuid();
        using var connection = _db.CreateConnection();
        connection.Execute(
            "INSERT INTO works(id, media_type, work_kind, parent_work_id, curator_state, ready_at) VALUES (@id, @mediaType, @kind, @parent, 'accepted', CASE WHEN @ready THEN CURRENT_TIMESTAMP END);",
            new { id, mediaType, parent, ready, kind = parent is null ? "standalone" : "child" });
        return id;
    }

    private Guid SeedAsset(Guid work)
    {
        var edition = Guid.NewGuid();
        var asset = Guid.NewGuid();
        using var connection = _db.CreateConnection();
        connection.Execute("INSERT INTO editions(id, work_id) VALUES (@edition, @work);", new { edition, work });
        connection.Execute(
            "INSERT INTO media_assets(id, edition_id, content_hash, file_path_root, status) VALUES (@asset, @edition, @hash, @path, 'Normal');",
            new { asset, edition, hash = $"hash-{asset:N}", path = $"C:/qa/{asset:N}.flac" });
        return asset;
    }

    private void SeedArtist(Guid work, string name) => SeedArray(work, "artist", name);

    private void SeedArray(Guid entity, string key, string value)
    {
        using var connection = _db.CreateConnection();
        connection.Execute(
            "INSERT INTO canonical_value_arrays(entity_id, key, ordinal, value) VALUES (@entity, @key, 0, @value);",
            new { entity, key, value });
    }

    private Guid SeedCollection()
    {
        var id = Guid.NewGuid();
        using var connection = _db.CreateConnection();
        connection.Execute("INSERT INTO collections (id, created_at) VALUES (@id, datetime('now'));", new { id });
        return id;
    }

    private void SeedManifestItem(Guid collection, string seriesQid, string itemQid, string label, double? sortOrder, string mediaType, string parent)
    {
        using var connection = _db.CreateConnection();
        connection.Execute(
            """
            INSERT INTO series_manifest_items
                (id, collection_id, series_qid, item_qid, item_label, media_type, sort_order, parent_collection_qid, order_source, last_hydrated_at)
            VALUES (@id, @collection, @seriesQid, @itemQid, @label, @mediaType, @sortOrder, @parent, 'test', CURRENT_TIMESTAMP);
            """,
            new { id = Guid.NewGuid(), collection, seriesQid, itemQid, label, mediaType, sortOrder, parent });
    }

    private void SeedMember(string seriesQid, string workQid, string? label, string? position)
    {
        using var connection = _db.CreateConnection();
        connection.Execute(
            "INSERT INTO series_members (series_qid, work_qid, work_label, position) VALUES (@seriesQid, @workQid, @label, @position);",
            new { seriesQid, workQid, label, position });
    }
}
