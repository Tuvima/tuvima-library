using Dapper;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Application.ReadServices;
using MediaEngine.Storage;
using MediaEngine.TestSupport;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins the rows (and their order) that read services return from a real temporary data store, so the query text can
/// move into the data store module (WP18) without changing what is shown. These tests were written against the services
/// before their query text moved and pass unchanged after it.
/// </summary>
public sealed class ReadBlueprintCharacterizationTests : IDisposable
{
    private readonly string _dbPath;
    private readonly DatabaseConnection _db;

    public ReadBlueprintCharacterizationTests()
    {
        DapperConfiguration.Configure();
        _dbPath = Path.Combine(Path.GetTempPath(), $"tuvima_read_blueprints_{Guid.NewGuid():N}.db");
        _db = new DatabaseConnection(_dbPath);
        _db.InitializeSchema();
        _db.RunStartupChecks();
        ReadyWorks.TreatEveryWorkAsReady(_db);
    }

    public void Dispose()
    {
        try { _db.Dispose(); } catch { }
        TestTemp.ReleaseSqlitePool(_dbPath);
        try { File.Delete(_dbPath); } catch { }
    }

    [Fact]
    public async Task Journey_ListsPartlyPlayedItemsNewestFirstWithTheirDisplayFacts()
    {
        var userId = Guid.NewGuid();
        var collectionId = Guid.NewGuid();
        var older = SeedPlayed(userId, "Older Book", "Books", progress: 10, minutesAgo: 120, collectionId: collectionId, series: "Dune Novels", author: "Frank Herbert");
        var newer = SeedPlayed(userId, "Newer Movie", "Movies", progress: 55.5, minutesAgo: 5, collectionId: null, series: null, author: null);
        SeedPlayed(userId, "Finished", "Movies", progress: 99.7, minutesAgo: 1, collectionId: null, series: null, author: null);
        SeedPlayed(userId, "Not Started", "Movies", progress: 0, minutesAgo: 1, collectionId: null, series: null, author: null);
        SeedPlayed(Guid.NewGuid(), "Someone Else's", "Movies", progress: 30, minutesAgo: 1, collectionId: null, series: null, author: null);

        var all = await new JourneyReadService(_db).GetJourneyAsync(userId, null, 10, CancellationToken.None);

        Assert.Equal(["Newer Movie", "Older Book"], all.Select(item => item.Title).ToArray());
        Assert.Equal(newer, all[0].AssetId);
        Assert.Equal(55.5, all[0].ProgressPct);
        Assert.Equal("Movies", all[0].MediaType);
        Assert.Null(all[0].Author);
        Assert.Equal(older, all[1].AssetId);
        Assert.Equal("Frank Herbert", all[1].Author);
        Assert.Equal("Dune Novels", all[1].Series);
        Assert.Equal(collectionId, all[1].CollectionId);
        Assert.Equal("Dune Collection", all[1].CollectionDisplayName);
        Assert.Equal("Held", all[1].ExtendedProperties["state"]);

        var inCollection = await new JourneyReadService(_db).GetJourneyAsync(userId, collectionId, 10, CancellationToken.None);
        Assert.Equal(["Older Book"], inCollection.Select(item => item.Title).ToArray());

        var limited = await new JourneyReadService(_db).GetJourneyAsync(userId, null, 1, CancellationToken.None);
        Assert.Equal(["Newer Movie"], limited.Select(item => item.Title).ToArray());

        var scoped = await new JourneyReadService(_db).GetAuthorizedJourneyAsync(userId, null, new HashSet<Guid> { older }, 10, CancellationToken.None);
        Assert.Equal(["Older Book"], scoped.Select(item => item.Title).ToArray());
        var none = await new JourneyReadService(_db).GetAuthorizedJourneyAsync(userId, null, new HashSet<Guid>(), 10, CancellationToken.None);
        Assert.Empty(none);
    }

    [Fact]
    public async Task OwnedChildren_ListEpisodesBySeasonThenNumberWithMatchStateAndFileSize()
    {
        var showId = Guid.NewGuid();
        var season1 = SeedParent("TV", showId, ordinal: 1, "Show", parentKey: "show|s01");
        var season2 = SeedParent("TV", showId, ordinal: 2, "Show", parentKey: "show|s02");
        var e2 = SeedEpisode(season1, ordinal: 2, "Second", "S01E02.mkv", withIdentity: true, sizeBytes: 2000);
        var e1 = SeedEpisode(season1, ordinal: 1, "First", "S01E01.mkv", withIdentity: false, sizeBytes: 1000);
        var s2e1 = SeedEpisode(season2, ordinal: 1, "Return", "S02E01.mkv", withIdentity: true, sizeBytes: null);

        var service = new MediaEditorOwnedChildReadService(_db);
        var page = await service.SearchAsync(showId, null, 1, 50, null, null, null, null, null, CancellationToken.None);

        Assert.NotNull(page);
        Assert.Equal(3, page!.TotalCount);
        Assert.Equal(["First", "Second", "Return"], page.Items.Select(item => item.Title).ToArray());
        Assert.Equal([e1.AssetId, e2.AssetId, s2e1.AssetId], page.Items.Select(item => item.AssetId).ToArray());
        Assert.Equal(["unmatched", "matched", "matched"], page.Items.Select(item => item.MatchState).ToArray());
        Assert.Equal([1, 1, 2], page.Items.Select(item => item.SeasonNumber).ToArray());
        Assert.Equal([1000L, 2000L, null], page.Items.Select(item => item.FileSizeBytes).ToArray());
        Assert.All(page.Items, item => Assert.Equal(showId, item.RootWorkId));

        var unmatched = await service.SearchAsync(showId, null, 1, 50, null, null, null, "unmatched", null, CancellationToken.None);
        Assert.Equal(["First"], unmatched!.Items.Select(item => item.Title).ToArray());

        var seasonTwo = await service.SearchAsync(showId, "Return", 1, 50, 2, null, null, null, null, CancellationToken.None);
        Assert.Equal(["Return"], seasonTwo!.Items.Select(item => item.Title).ToArray());

        var paged = await service.SearchAsync(showId, null, 2, 2, null, null, null, null, null, CancellationToken.None);
        Assert.Equal(["Return"], paged!.Items.Select(item => item.Title).ToArray());
        Assert.Equal(3, paged.TotalCount);

        var segments = await service.GetAccessSegmentsAsync(showId, CancellationToken.None);
        Assert.Empty(segments);
    }

    [Fact]
    public async Task PersonPreferredHeadshots_UseThePreferredHeadshotPicture_AndNothingElse()
    {
        var withFile = Guid.NewGuid();
        var withoutFile = Guid.NewGuid();
        var notPreferred = Guid.NewGuid();
        var otherPicture = Guid.NewGuid();
        var noPicture = Guid.NewGuid();
        var ownPath = Guid.NewGuid();
        SeedPersonAsset(withFile, "Headshot", preferred: true, localPath: "C:/art/with-file.jpg");
        SeedPersonAsset(withoutFile, "Headshot", preferred: true, localPath: null);
        SeedPersonAsset(notPreferred, "Headshot", preferred: false, localPath: "C:/art/second-choice.jpg");
        SeedPersonAsset(otherPicture, "Background", preferred: true, localPath: "C:/art/background.jpg");
        SeedPersonAsset(ownPath, "Headshot", preferred: true, localPath: "C:/art/preferred.jpg");

        var ids = new[] { withFile, withoutFile, notPreferred, otherPicture, noPicture, ownPath, withFile };
        var headshots = await PersonPreferredHeadshots.LoadAsync(_db, ids);

        // A picture of the person's own wins over the preferred Headshot; otherwise a preferred Headshot gives the person's face address.
        Assert.StartsWith($"/persons/{withFile}/headshot", headshots.BuildUrl(withFile, null, null), StringComparison.Ordinal);
        Assert.StartsWith($"/persons/{withoutFile}/headshot", headshots.BuildUrl(withoutFile, null, null), StringComparison.Ordinal);
        Assert.Null(headshots.BuildUrl(notPreferred, null, null));
        Assert.Null(headshots.BuildUrl(otherPicture, null, null));
        Assert.Null(headshots.BuildUrl(noPicture, null, null));
        Assert.StartsWith($"/persons/{ownPath}/headshot", headshots.BuildUrl(ownPath, "C:/own/path.jpg", null), StringComparison.Ordinal);

        Assert.Same(PersonPreferredHeadshots.None, await PersonPreferredHeadshots.LoadAsync(_db, []));
        Assert.Same(PersonPreferredHeadshots.None, await PersonPreferredHeadshots.LoadAsync(_db, [noPicture]));
    }

    private void SeedPersonAsset(Guid personId, string assetType, bool preferred, string? localPath)
    {
        using var conn = _db.CreateConnection();
        conn.Execute(
            """
            INSERT INTO entity_assets (id, entity_id, entity_type, asset_type, local_image_path, is_preferred)
            VALUES (@id, @personId, 'Person', @assetType, @localPath, @preferred);
            """,
            new { id = Guid.NewGuid(), personId, assetType, localPath, preferred = preferred ? 1 : 0 });
    }

    private Guid SeedPlayed(Guid userId, string title, string mediaType, double progress, int minutesAgo, Guid? collectionId, string? series, string? author)
    {
        var workId = Guid.NewGuid();
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        using var conn = _db.CreateConnection();
        if (collectionId is { } id && conn.ExecuteScalar<int>("SELECT COUNT(*) FROM collections WHERE id = @id", new { id }) == 0)
        {
            conn.Execute("INSERT INTO collections (id, display_name, collection_type) VALUES (@id, 'Dune Collection', 'Series');", new { id });
        }

        conn.Execute(
            """
            INSERT INTO works (id, media_type, work_kind, ownership, is_catalog_only, collection_id) VALUES (@workId, @mediaType, 'standalone', 'Owned', 0, @collectionId);
            INSERT INTO editions (id, work_id) VALUES (@editionId, @workId);
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root) VALUES (@assetId, @editionId, @hash, @path);
            INSERT INTO user_states (user_id, asset_id, progress_pct, last_accessed, extended_properties)
            VALUES (@userId, @assetId, @progress, @lastAccessed, '{"state":"Held"}');
            INSERT INTO canonical_values (entity_id, key, value, last_scored_at) VALUES (@assetId, 'title', @title, @now);
            """,
            new
            {
                workId,
                editionId,
                assetId,
                mediaType,
                collectionId,
                userId,
                progress,
                title,
                hash = Guid.NewGuid().ToString("N"),
                path = $"C:/library/{title}.bin",
                lastAccessed = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo).ToString("O"),
                now = DateTimeOffset.UtcNow.ToString("O"),
            });
        if (series is not null)
        {
            conn.Execute("INSERT INTO canonical_values (entity_id, key, value, last_scored_at) VALUES (@workId, 'series', @series, @now);",
                new { workId, series, now = DateTimeOffset.UtcNow.ToString("O") });
        }

        if (author is not null)
        {
            conn.Execute("INSERT INTO canonical_value_arrays (entity_id, key, ordinal, value) VALUES (@workId, 'author', 0, @author);", new { workId, author });
        }

        return assetId;
    }

    private Guid SeedParent(string mediaType, Guid showId, int ordinal, string showName, string parentKey)
    {
        using var conn = _db.CreateConnection();
        if (conn.ExecuteScalar<int>("SELECT COUNT(*) FROM works WHERE id = @showId", new { showId }) == 0)
        {
            conn.Execute(
                "INSERT INTO works (id, media_type, work_kind, ownership, is_catalog_only, parent_key) VALUES (@showId, @mediaType, 'parent', 'Owned', 0, 'show');",
                new { showId, mediaType });
        }

        var seasonId = Guid.NewGuid();
        conn.Execute(
            "INSERT INTO works (id, media_type, work_kind, ownership, is_catalog_only, parent_work_id, ordinal, parent_key) VALUES (@seasonId, @mediaType, 'parent', 'Owned', 0, @showId, @ordinal, @parentKey);",
            new { seasonId, mediaType, showId, ordinal, parentKey });
        return seasonId;
    }

    private (Guid WorkId, Guid AssetId) SeedEpisode(Guid seasonId, int ordinal, string title, string fileName, bool withIdentity, long? sizeBytes)
    {
        var workId = Guid.NewGuid();
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var hash = Guid.NewGuid().ToString("N");
        using var conn = _db.CreateConnection();
        conn.Execute(
            """
            INSERT INTO works (id, media_type, work_kind, ownership, is_catalog_only, parent_work_id, ordinal)
            VALUES (@workId, 'TV', 'child', 'Owned', 0, @seasonId, @ordinal);
            INSERT INTO editions (id, work_id) VALUES (@editionId, @workId);
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root) VALUES (@assetId, @editionId, @hash, @fileName);
            INSERT INTO canonical_values (entity_id, key, value, last_scored_at) VALUES (@assetId, 'episode_title', @title, @now);
            """,
            new { workId, seasonId, ordinal, editionId, assetId, hash, fileName, title, now = DateTimeOffset.UtcNow.ToString("O") });
        if (withIdentity)
        {
            conn.Execute("INSERT INTO canonical_values (entity_id, key, value, last_scored_at) VALUES (@assetId, 'tmdb_id', '12345', @now);",
                new { assetId, now = DateTimeOffset.UtcNow.ToString("O") });
        }

        if (sizeBytes is { } size)
        {
            conn.Execute(
                "INSERT INTO file_hash_cache (absolute_path, size_bytes, mtime_utc, sha256, cached_at) VALUES (@path, @size, @now, @hash, @now);",
                new { path = $"C:/library/{hash}.mkv", size, hash, now = DateTimeOffset.UtcNow.ToString("O") });
        }

        return (workId, assetId);
    }
}
