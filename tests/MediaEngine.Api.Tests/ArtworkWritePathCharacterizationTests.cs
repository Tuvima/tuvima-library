using System.Reflection;
using Dapper;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.FileWrites;
using MediaEngine.Application.Artwork;
using MediaEngine.Contracts.Artwork;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins every row the artwork library and the artwork file write-back store, delete or read back, through their own methods and a
/// real temporary data store, so their query text can move into the data store module (WP18 group 11) without changing what they
/// leave behind: uploading and linking a picture, choosing and clearing the chosen one, removing a link, the library browse with
/// each of its filters and sorts, the single-value reads, and the write-back state rows. They were written against the code before
/// it moved and pass unchanged after it.
/// </summary>
public sealed class ArtworkWritePathCharacterizationTests : IDisposable
{
    private const BindingFlags NonPublic = BindingFlags.Instance | BindingFlags.NonPublic;

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima_artwork_writes_{Guid.NewGuid():N}");
    private readonly DatabaseConnection _db;
    private readonly ConfigurationDirectoryLoader _configuration;
    private readonly ArtworkAssetService _service;

    public ArtworkWritePathCharacterizationTests()
    {
        Directory.CreateDirectory(_root);
        DapperConfiguration.Configure();
        _db = new DatabaseConnection(Path.Combine(_root, "library.db"));
        _db.InitializeSchema();
        _db.RunStartupChecks();
        _configuration = new ConfigurationDirectoryLoader(Path.Combine(_root, "config"));
        _service = new ArtworkAssetService(_db, new AssetPathService(_root), new NoHttpFactory());
    }

    public void Dispose()
    {
        _configuration.Dispose();
        _db.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    // ── Upload and link ──────────────────────────────────────────────────────

    [Fact]
    public async Task AnUploadedPicture_IsStoredOnceWithItsCacheRowLinkContextAndMirror_AndTheSamePictureIsReusedTheSecondTime()
    {
        var work = Guid.NewGuid();
        var bytes = PngBytes(40, 60);

        var first = await _service.UploadAsync(
            new MemoryStream(bytes), ".png", "Work", work,
            new ArtworkLinkRequest(Guid.Empty, "Primary", "Poster", true, "Upload Film", "Movies", "2020", "CoverArt"),
            "user-upload", "https://example.test/poster.png", CancellationToken.None);
        var second = await _service.UploadAsync(
            new MemoryStream(bytes), ".png", "Work", work,
            new ArtworkLinkRequest(Guid.Empty, "Primary", "Poster", true, "Upload Film", "Movies", "2020", "CoverArt"),
            "user-upload", "https://example.test/poster.png", CancellationToken.None);

        Assert.Equal(first.Id, second.Id);
        using var connection = _db.CreateConnection();
        var stored = connection.QuerySingle<(string Provider, string? Url, int Width, int Height, string Aspect)>(
            "SELECT source_provider AS Provider, source_url AS Url, width_px AS Width, height_px AS Height, aspect_class AS Aspect FROM artwork_assets WHERE id = @id;",
            new { id = first.Id });
        Assert.Equal(("user-upload", "https://example.test/poster.png", 40, 60), (stored.Provider, stored.Url, stored.Width, stored.Height));
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM artwork_assets;"));
        var cache = connection.QuerySingle<(string Path, int User)>("SELECT file_path AS Path, is_user_override AS User FROM image_cache;");
        Assert.True(File.Exists(cache.Path));
        Assert.Equal(1, cache.User);

        var link = connection.QuerySingle<(string Role, string Context, string? SourceType, int Preferred, int User)>(
            "SELECT role AS Role, context AS Context, source_asset_type AS SourceType, is_preferred AS Preferred, is_user_override AS User FROM entity_artwork_links WHERE entity_id = @work;",
            new { work });
        Assert.Equal(("Primary", "Poster", "CoverArt", 1, 1), (link.Role, link.Context, link.SourceType, link.Preferred, link.User));
        var context = connection.QuerySingle<(string Label, string? MediaType, string? Year, string? Provider)>(
            "SELECT entity_label AS Label, media_type AS MediaType, year AS Year, provider AS Provider FROM artwork_asset_context WHERE artwork_asset_id = @id;",
            new { id = first.Id });
        Assert.Equal(("Upload Film", "Movies", "2020", "user-upload"), (context.Label, context.MediaType, context.Year, context.Provider));
        var mirror = connection.QuerySingle<(string Type, string Scope, int Preferred, int User, string? Original)>(
            "SELECT asset_type AS Type, owner_scope AS Scope, is_preferred AS Preferred, is_user_override AS User, local_image_path AS Original FROM entity_assets WHERE entity_id = @work;",
            new { work });
        Assert.Equal(("CoverArt", "Poster", 1, 1, cache.Path), (mirror.Type, mirror.Scope, mirror.Preferred, mirror.User, mirror.Original));
    }

    [Fact]
    public async Task ChoosingASecondPicture_ClearsTheFirstChoiceOnTheLinkAndTheMirror_AndAnUnchosenOneIsNotMirrored()
    {
        var work = Guid.NewGuid();
        var one = SeedArtwork("one");
        var two = SeedArtwork("two");
        var three = SeedArtwork("three");

        await _service.LinkAsync("Work", work, new ArtworkLinkRequest(one, "Primary", null, true, "Film", "Movies", "2001", "CoverArt"), CancellationToken.None);
        await _service.LinkAsync("Work", work, new ArtworkLinkRequest(two, "Primary", null, true, "Film", "Movies", "2001", "CoverArt"), CancellationToken.None);
        await _service.LinkAsync("Work", work, new ArtworkLinkRequest(three, "Primary", null, false, "Film", "Movies", "2001", "CoverArt"), CancellationToken.None);

        using var connection = _db.CreateConnection();
        var links = connection.Query<(Guid Asset, int Preferred)>(
            "SELECT artwork_asset_id AS Asset, is_preferred AS Preferred FROM entity_artwork_links WHERE entity_id = @work;", new { work })
            .ToDictionary(row => row.Asset, row => row.Preferred);
        Assert.Equal(0, links[one]);
        Assert.Equal(1, links[two]);
        Assert.Equal(0, links[three]);
        var mirrors = connection.Query<(string? Path, int Preferred)>(
            "SELECT local_image_path AS Path, is_preferred AS Preferred FROM entity_assets WHERE entity_id = @work ORDER BY is_preferred DESC;", new { work }).ToList();
        Assert.Equal(2, mirrors.Count);
        Assert.Equal(1, mirrors[0].Preferred);
        Assert.Equal(0, mirrors[1].Preferred);
        Assert.Equal(3, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM artwork_asset_context WHERE entity_id = @work;", new { work }));
    }

    [Fact]
    public async Task LinkingAPersonsPicture_StoresAHeadshotMirror_AndAnEditionIsRefused()
    {
        var person = Guid.NewGuid();
        var picture = SeedArtwork("portrait");

        await _service.LinkAsync("Person", person, new ArtworkLinkRequest(picture, "Portrait", null, true, "Some Actor"), CancellationToken.None);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            _service.LinkAsync("Edition", Guid.NewGuid(), new ArtworkLinkRequest(picture, "Primary"), CancellationToken.None));

        using var connection = _db.CreateConnection();
        Assert.Equal("Headshot", connection.ExecuteScalar<string>("SELECT asset_type FROM entity_assets WHERE entity_id = @person;", new { person }));
        Assert.Equal("Some Actor", connection.ExecuteScalar<string>("SELECT entity_label FROM artwork_asset_context WHERE entity_id = @person;", new { person }));
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM entity_artwork_links;"));
    }

    [Theory]
    [InlineData("Primary", ".png", "cover_artwork_path", "cover_artwork_mime_type", "image/png")]
    [InlineData("Background", ".jpg", "background_artwork_path", "background_artwork_mime_type", "image/jpeg")]
    [InlineData("Logo", ".png", "logo_artwork_path", "logo_artwork_mime_type", "image/png")]
    public async Task ChoosingAPictureForACollection_WritesItsPathAndTypeOntoTheCollection_AndClearingItEmptiesThem(
        string role, string extension, string pathColumn, string mimeColumn, string mime)
    {
        var collection = Guid.NewGuid();
        SeedCollection(collection);
        var picture = SeedArtwork("collection", extension);

        await _service.LinkAsync("Collection", collection, new ArtworkLinkRequest(picture, role, null, true, "Series"), CancellationToken.None);

        using var connection = _db.CreateConnection();
        var stored = connection.QuerySingle<(string? Path, string? Mime)>(
            $"SELECT {pathColumn} AS Path, {mimeColumn} AS Mime FROM collections WHERE id = @collection;", new { collection });
        Assert.EndsWith(extension, stored.Path);
        Assert.Equal(mime, stored.Mime);
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM entity_assets;"));

        await _service.ClearChosenAsync("Collection", collection, role, CancellationToken.None);

        var cleared = connection.QuerySingle<(string? Path, string? Mime)>(
            $"SELECT {pathColumn} AS Path, {mimeColumn} AS Mime FROM collections WHERE id = @collection;", new { collection });
        Assert.Null(cleared.Path);
        Assert.Null(cleared.Mime);
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM entity_artwork_links WHERE is_preferred = 1;"));
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM entity_artwork_links;"));
    }

    [Fact]
    public async Task ClearingTheChosenPictureOfAWork_UnchoosesTheLinkAndItsMirror_ForThatRoleOnly()
    {
        var work = Guid.NewGuid();
        var cover = SeedArtwork("cover");
        var backdrop = SeedArtwork("backdrop");
        await _service.LinkAsync("Work", work, new ArtworkLinkRequest(cover, "Primary", null, true, "Film", "Movies", "2001", "CoverArt"), CancellationToken.None);
        await _service.LinkAsync("Work", work, new ArtworkLinkRequest(backdrop, "Background", null, true, "Film", "Movies", "2001", "Background"), CancellationToken.None);

        await _service.ClearChosenAsync("Work", work, "Primary", CancellationToken.None);

        using var connection = _db.CreateConnection();
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT is_preferred FROM entity_artwork_links WHERE entity_id = @work AND role = 'Primary';", new { work }));
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT is_preferred FROM entity_artwork_links WHERE entity_id = @work AND role = 'Background';", new { work }));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT is_preferred FROM entity_assets WHERE entity_id = @work AND asset_type = 'CoverArt';", new { work }));
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT is_preferred FROM entity_assets WHERE entity_id = @work AND asset_type = 'Background';", new { work }));
        Assert.NotNull(connection.ExecuteScalar<string?>("SELECT updated_at FROM entity_artwork_links WHERE entity_id = @work AND role = 'Primary';", new { work }));
    }

    [Fact]
    public async Task RemovingALink_DeletesTheLinkItsMirrorAndAnOrphanedContext_AndEmptiesACollectionsChosenPicture()
    {
        var work = Guid.NewGuid();
        var picture = SeedArtwork("remove-work");
        await _service.LinkAsync("Work", work, new ArtworkLinkRequest(picture, "Primary", null, true, "Film", "Movies", "2001", "CoverArt"), CancellationToken.None);
        var collection = Guid.NewGuid();
        SeedCollection(collection);
        var shelf = SeedArtwork("remove-collection");
        await _service.LinkAsync("Collection", collection, new ArtworkLinkRequest(shelf, "Primary", null, true, "Series"), CancellationToken.None);

        using var connection = _db.CreateConnection();
        var workLink = connection.ExecuteScalar<Guid>("SELECT id FROM entity_artwork_links WHERE entity_id = @work;", new { work });
        var collectionLink = connection.ExecuteScalar<Guid>("SELECT id FROM entity_artwork_links WHERE entity_id = @collection;", new { collection });

        await _service.RemoveLinkAsync(workLink, CancellationToken.None);
        await _service.RemoveLinkAsync(collectionLink, CancellationToken.None);
        await _service.RemoveLinkAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM entity_artwork_links;"));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM entity_assets;"));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM artwork_asset_context;"));
        Assert.Equal(2, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM artwork_assets;"));
        var stored = connection.QuerySingle<(string? Path, string? Mime)>(
            "SELECT cover_artwork_path AS Path, cover_artwork_mime_type AS Mime FROM collections WHERE id = @collection;", new { collection });
        Assert.Null(stored.Path);
        Assert.Null(stored.Mime);
    }

    // ── Single-value reads ───────────────────────────────────────────────────

    [Fact]
    public async Task TheSingleValueReads_AnswerFromTheStoredLinksAndPictures()
    {
        var work = Guid.NewGuid();
        var chosen = SeedArtwork("chosen");
        var other = SeedArtwork("other");
        var stray = SeedArtwork("stray");
        await _service.LinkAsync("Work", work, new ArtworkLinkRequest(other, "Primary", "Alt", false, "Film"), CancellationToken.None);
        await _service.LinkAsync("Work", work, new ArtworkLinkRequest(chosen, "Primary", "Main", true, "Film", SourceAssetType: "CoverArt"), CancellationToken.None);

        Assert.True(await _service.AssetExistsAsync(chosen, CancellationToken.None));
        Assert.False(await _service.AssetExistsAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.True(await _service.AssetBelongsToEntityAsync(other, work, CancellationToken.None));
        Assert.False(await _service.AssetBelongsToEntityAsync(stray, work, CancellationToken.None));
        Assert.Equal("Work", await _service.FindLinkedEntityTypeAsync(work, CancellationToken.None));
        Assert.Null(await _service.FindLinkedEntityTypeAsync(Guid.NewGuid(), CancellationToken.None));

        var picked = await _service.GetChosenAsync("Work", work, "Primary", CancellationToken.None);
        Assert.Equal((chosen, "Main", "CoverArt"), (picked!.ArtworkAssetId, picked.Context, picked.SourceAssetType));
        Assert.Null(await _service.GetChosenAsync("Work", work, "Logo", CancellationToken.None));
        Assert.Equal("Alt", await _service.GetLinkContextAsync("Work", work, "Primary", other, CancellationToken.None));
        Assert.Null(await _service.GetLinkContextAsync("Work", work, "Primary", stray, CancellationToken.None));
    }

    [Fact]
    public void TheContentPath_FollowsTheRequestedSizeAndFallsBackToTheNextSizeThatExists()
    {
        var id = Guid.NewGuid();
        string Make(string name)
        {
            var path = Path.Combine(_root, name);
            File.WriteAllBytes(path, [1]);
            return path;
        }

        var original = Make("o.jpg");
        var medium = Make("m.jpg");
        var small = Path.Combine(_root, "missing-s.jpg");
        using (var connection = _db.CreateConnection())
        {
            connection.Execute(
                "INSERT INTO artwork_assets (id, content_hash, original_path, small_path, medium_path, large_path, created_at) VALUES (@id, 'h-path', @original, @small, @medium, NULL, @now);",
                new { id, original, small, medium, now = DateTimeOffset.UtcNow.ToString("O") });
        }

        Assert.Equal(original, _service.ResolveContentPath(id, null));
        Assert.Equal(medium, _service.ResolveContentPath(id, "m"));
        Assert.Equal(original, _service.ResolveContentPath(id, "l"));
        Assert.Null(_service.ResolveContentPath(id, "s"));
        Assert.Null(_service.ResolveContentPath(Guid.NewGuid(), null));
    }

    // ── Browse ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheBrowse_FiltersSortsAndPagesByEveryCriterion()
    {
        var target = Guid.NewGuid();
        var alpha = Guid.NewGuid();
        var beta = Guid.NewGuid();
        var gamma = Guid.NewGuid();
        var alphaWork = Guid.NewGuid();
        var betaPerson = Guid.NewGuid();
        var gammaWork = Guid.NewGuid();
        SeedBrowseAsset(alpha, "tmdb", 2000, 3000, "Portrait", "2020-01-01T00:00:00Z", "2020-06-01T00:00:00Z", alphaWork, "Work", "Alpha Film", "Movies", "2001", "Primary");
        SeedBrowseAsset(beta, "fanart", 1000, 1000, "Square", "2020-02-01T00:00:00Z", null, betaPerson, "Person", "Beta Actor", null, "1999", "Portrait");
        SeedBrowseAsset(gamma, "tmdb", 4000, 2000, "Landscape", "2020-03-01T00:00:00Z", "2020-01-15T00:00:00Z", gammaWork, "Work", "Gamma Show", "TV", "2001", "Background");
        SeedBrowseLink(target, "Work", alpha, "Primary", preferred: true, sourceType: "CoverArt");
        SeedBrowseLink(target, "Work", gamma, "Background", preferred: false, sourceType: "Background");

        async Task<Guid[]> Ids(ArtworkAssetQuery query) => (await _service.BrowseAsync(query, CancellationToken.None)).Items.Select(item => item.Id).ToArray();

        Assert.Equal([alpha, beta, gamma], await Ids(new ArtworkAssetQuery()));
        Assert.Equal([gamma, alpha, beta], await Ids(new ArtworkAssetQuery(Sort: ArtworkAssetSort.Resolution)));
        Assert.Equal([gamma, beta, alpha], await Ids(new ArtworkAssetQuery(Sort: ArtworkAssetSort.Newest)));
        Assert.Equal([alpha, beta, gamma], await Ids(new ArtworkAssetQuery(Sort: ArtworkAssetSort.RecentlyUpdated)));
        Assert.Equal([alpha], await Ids(new ArtworkAssetQuery(Roles: ["poster"])));
        Assert.Equal([alpha], await Ids(new ArtworkAssetQuery(Aspects: ["Portrait"])));
        Assert.Equal([gamma], await Ids(new ArtworkAssetQuery(MediaTypes: ["tv"])));
        Assert.Equal([beta], await Ids(new ArtworkAssetQuery(SourceProviders: ["fanart"])));
        Assert.Equal([alpha, gamma], await Ids(new ArtworkAssetQuery(Years: ["2001"])));
        Assert.Equal([beta], await Ids(new ArtworkAssetQuery(EntityTypes: ["Person"])));
        Assert.Equal([alpha], await Ids(new ArtworkAssetQuery(RelatedEntityId: alphaWork)));
        Assert.Equal([alpha], await Ids(new ArtworkAssetQuery(RelatedEntityId: alphaWork, RelatedEntityType: "Work")));
        Assert.Empty(await Ids(new ArtworkAssetQuery(RelatedEntityId: alphaWork, RelatedEntityType: "Person")));
        Assert.Equal([gamma], await Ids(new ArtworkAssetQuery(MinimumWidth: 3000)));
        Assert.Equal([alpha], await Ids(new ArtworkAssetQuery(MinimumHeight: 2500)));
        Assert.Equal([alpha, gamma], await Ids(new ArtworkAssetQuery(Usage: ArtworkUsageFilter.Linked)));
        Assert.Equal([alpha], await Ids(new ArtworkAssetQuery(Usage: ArtworkUsageFilter.Selected)));
        Assert.Equal([beta], await Ids(new ArtworkAssetQuery(Usage: ArtworkUsageFilter.Unlinked)));

        Assert.Equal([alpha, gamma], await Ids(new ArtworkAssetQuery(TargetEntityId: target, Usage: ArtworkUsageFilter.Linked)));
        Assert.Equal([gamma], await Ids(new ArtworkAssetQuery(TargetEntityId: target, TargetRole: "background", Usage: ArtworkUsageFilter.Linked)));
        Assert.Equal([alpha], await Ids(new ArtworkAssetQuery(TargetEntityId: target, TargetEntityType: "Work", Usage: ArtworkUsageFilter.Selected)));
        Assert.Equal([alpha], await Ids(new ArtworkAssetQuery(TargetEntityId: target, TargetSourceAssetType: "CoverArt", Usage: ArtworkUsageFilter.Linked)));
        Assert.Equal([beta], await Ids(new ArtworkAssetQuery(TargetEntityId: target, Usage: ArtworkUsageFilter.Unlinked)));
        Assert.Equal([alpha, gamma], await Ids(new ArtworkAssetQuery(TargetEntityId: target, PickerScope: ArtworkPickerScope.Related)));
        Assert.Equal([alpha, gamma, beta], await Ids(new ArtworkAssetQuery(TargetEntityId: target, PickerScope: ArtworkPickerScope.Recommended)));

        Assert.Equal([beta], await Ids(new ArtworkAssetQuery(Search: "Be")));
        Assert.Equal([gamma], await Ids(new ArtworkAssetQuery(Search: "Gamma")));
        // Quotes typed into the search are escaped into the phrase, so they must match literally and find nothing here.
        Assert.Empty(await Ids(new ArtworkAssetQuery(Search: "\"Gamma\"")));

        var page = await _service.BrowseAsync(new ArtworkAssetQuery(Limit: 1, Offset: 1), CancellationToken.None);
        Assert.Equal(3, page.Total);
        Assert.Equal(beta, Assert.Single(page.Items).Id);
        Assert.True(page.HasMore);

        var flags = (await _service.BrowseAsync(new ArtworkAssetQuery(TargetEntityId: target, TargetRole: "Primary"), CancellationToken.None)).Items;
        var alphaItem = flags.Single(item => item.Id == alpha);
        Assert.True(alphaItem.AlreadyLinked);
        Assert.True(alphaItem.IsPreferredForTarget);
        Assert.Equal(1, alphaItem.LinkCount);
        Assert.Equal(1, alphaItem.PreferredLinkCount);
        Assert.False(flags.Single(item => item.Id == gamma).AlreadyLinked);
        Assert.False(flags.Single(item => item.Id == beta).AlreadyLinked);
        var context = Assert.Single(alphaItem.Contexts);
        Assert.Equal(("Alpha Film", "Work", "Movies", "2001", "Primary"), (context.EntityLabel, context.EntityType, context.MediaType, context.Year, context.Role));
    }

    // ── Artwork write-back state ─────────────────────────────────────────────

    [Fact]
    public async Task TheWritebackStateRow_IsInsertedThenUpdatedInPlace_AndCountsAttemptsOnlyWhenAsked()
    {
        var (service, assetId, desired) = NewWriteback(out _);
        var status = new ArtworkWritebackStatusDto(assetId, "Pending", desired, null, null, null, 0, null) { DesiredVersion = "v1" };

        await Save(service, status, "writing", null, null, incrementAttempt: true);
        await Save(service, status, "embedded", "2026-01-02T03:04:05Z", 1234, incrementAttempt: false);

        using var connection = _db.CreateConnection();
        var row = connection.QuerySingle<(Guid Desired, string? Version, Guid? Embedded, string State, int Attempts, string? Error, string? Modified, long? Size)>(
            "SELECT desired_artwork_asset_id AS Desired, desired_version AS Version, embedded_artwork_asset_id AS Embedded, status AS State, attempts AS Attempts, last_error AS Error, file_modified_utc AS Modified, file_size_bytes AS Size FROM media_artwork_writeback WHERE media_asset_id = @assetId;",
            new { assetId });
        Assert.Equal((desired, "v1", (Guid?)desired, "embedded", 1, (string?)null, "2026-01-02T03:04:05Z", (long?)1234), row);

        await Save(service, status, "failed", null, null, incrementAttempt: true, error: "No room");
        var failed = connection.QuerySingle<(string State, int Attempts, string? Error, Guid? Embedded)>(
            "SELECT status AS State, attempts AS Attempts, last_error AS Error, embedded_artwork_asset_id AS Embedded FROM media_artwork_writeback WHERE media_asset_id = @assetId;",
            new { assetId });
        Assert.Equal(("failed", 2, "No room", (Guid?)null), failed);
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM media_artwork_writeback;"));
    }

    [Fact]
    public async Task TheWritebackReads_FindTheFileItsStateAndTheStoredArtworkPath()
    {
        var (service, assetId, desired) = NewWriteback(out var track);
        var status = new ArtworkWritebackStatusDto(assetId, "Pending", desired, null, null, null, 0, null) { DesiredVersion = "v7" };
        await Save(service, status, "pending", null, null, incrementAttempt: false);
        var cover = Path.Combine(_root, "cover.jpg");
        var medium = Path.Combine(_root, "cover-m.jpg");
        File.WriteAllBytes(cover, [1]);
        File.WriteAllBytes(medium, [2]);
        using (var connection = _db.CreateConnection())
        {
            connection.Execute("UPDATE artwork_assets SET original_path = @cover, medium_path = @medium WHERE id = @desired;", new { cover, medium, desired });
        }

        var asset = typeof(ArtworkWritebackService).GetMethod("LoadAsset", NonPublic)!.Invoke(service, [assetId])!;
        Assert.Equal(track, asset.GetType().GetProperty("FilePath")!.GetValue(asset));
        Assert.Equal("Music", asset.GetType().GetProperty("MediaType")!.GetValue(asset));
        Assert.Null(typeof(ArtworkWritebackService).GetMethod("LoadAsset", NonPublic)!.Invoke(service, [Guid.NewGuid()]));

        var state = typeof(ArtworkWritebackService).GetMethod("LoadState", NonPublic)!.Invoke(service, [assetId])!;
        Assert.Equal("pending", state.GetType().GetProperty("Status")!.GetValue(state));
        Assert.Equal("v7", state.GetType().GetProperty("DesiredVersion")!.GetValue(state));
        Assert.Equal(desired, state.GetType().GetProperty("DesiredArtworkAssetId")!.GetValue(state));
        Assert.Null(typeof(ArtworkWritebackService).GetMethod("LoadState", NonPublic)!.Invoke(service, [Guid.NewGuid()]));

        Assert.Equal(medium, typeof(ArtworkWritebackService).GetMethod("LoadArtworkPath", NonPublic)!.Invoke(service, [desired]));
        File.Delete(medium);
        Assert.Equal(cover, typeof(ArtworkWritebackService).GetMethod("LoadArtworkPath", NonPublic)!.Invoke(service, [desired]));
        Assert.Null(typeof(ArtworkWritebackService).GetMethod("LoadArtworkPath", NonPublic)!.Invoke(service, [Guid.NewGuid()]));
    }

    [Fact]
    public async Task TheWritebackSweep_WalksMusicAndAudiobookFilesInIdOrderOneBatchAtATime_ThenStartsOver()
    {
        _configuration.SaveConfig(string.Empty, "writeback", new WriteBackConfiguration { Enabled = true, ArtworkEnabled = true });
        var ids = new List<Guid>();
        for (var index = 0; index < 3; index++)
        {
            ids.Add(SeedMediaFile("Music"));
        }

        SeedMediaFile("Movies");
        var (service, _, _) = NewWriteback(out _, seedFile: false);

        Assert.Equal(2, await service.SweepOnceAsync(2, CancellationToken.None));
        Assert.Equal(1, await service.SweepOnceAsync(2, CancellationToken.None));
        Assert.Equal(0, await service.SweepOnceAsync(2, CancellationToken.None));
        Assert.Equal(2, await service.SweepOnceAsync(2, CancellationToken.None));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await service.SweepOnceAsync(2, cancelled.Token);
        });
    }

    private (ArtworkWritebackService Service, Guid AssetId, Guid Desired) NewWriteback(out string track, bool seedFile = true)
    {
        var assetId = Guid.Empty;
        var desired = Guid.NewGuid();
        track = Path.Combine(_root, "track.mp3");
        if (seedFile)
        {
            File.WriteAllBytes(track, [1, 2, 3]);
            assetId = SeedMediaFile("Music", track);
            using var connection = _db.CreateConnection();
            connection.Execute(
                "INSERT INTO artwork_assets (id, content_hash, original_path, created_at) VALUES (@desired, @hash, @path, @now);",
                new { desired, hash = $"h-{desired:N}", path = Path.Combine(_root, "cover.jpg"), now = DateTimeOffset.UtcNow.ToString("O") });
        }

        var intents = new MediaFileWriteIntentRepository(_db);
        var service = new ArtworkWritebackService(
            _db, _service, _configuration, new NoLibraries(), new SourceMutationPolicyGate(), [], new SystemActivityRepository(_db),
            new FileWriteQueue(intents, _configuration, NullLogger<FileWriteQueue>.Instance), intents,
            NullLogger<ArtworkWritebackService>.Instance);
        return (service, assetId, desired);
    }

    private static Task Save(
        ArtworkWritebackService service, ArtworkWritebackStatusDto status, string state, string? modified, long? size, bool incrementAttempt, string? error = null) =>
        (Task)typeof(ArtworkWritebackService).GetMethod("SaveStateAsync", NonPublic)!.Invoke(
            service, [status, state, modified, size, incrementAttempt, CancellationToken.None, error])!;

    private Guid SeedMediaFile(string mediaType, string? path = null)
    {
        var work = Guid.NewGuid();
        var edition = Guid.NewGuid();
        var asset = Guid.NewGuid();
        using var connection = _db.CreateConnection();
        connection.Execute(
            """
            INSERT INTO works (id, media_type) VALUES (@work, @mediaType);
            INSERT INTO editions (id, work_id) VALUES (@edition, @work);
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root) VALUES (@asset, @edition, @hash, @path);
            """,
            new { work, edition, asset, mediaType, hash = Guid.NewGuid().ToString("N"), path = path ?? Path.Combine(_root, $"{asset:N}.mp3") });
        return asset;
    }

    // ── Seeding ──────────────────────────────────────────────────────────────

    private static byte[] PngBytes(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Teal);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private Guid SeedArtwork(string name, string extension = ".jpg")
    {
        var id = Guid.NewGuid();
        var path = Path.Combine(_root, $"{id:N}{extension}");
        File.WriteAllBytes(path, [1]);
        using var connection = _db.CreateConnection();
        connection.Execute(
            "INSERT INTO artwork_assets (id, content_hash, original_path, width_px, height_px, aspect_class, source_provider, created_at) VALUES (@id, @hash, @path, 100, 150, 'Portrait', 'test', @now);",
            new { id, hash = $"h-{name}-{id:N}", path, now = DateTimeOffset.UtcNow.ToString("O") });
        return id;
    }

    private void SeedCollection(Guid id)
    {
        using var connection = _db.CreateConnection();
        connection.Execute("INSERT INTO collections (id, display_name, collection_type) VALUES (@id, 'Series', 'Series');", new { id });
    }

    private void SeedBrowseAsset(
        Guid id, string provider, int width, int height, string aspect, string created, string? updated,
        Guid contextEntity, string entityType, string label, string? mediaType, string year, string role)
    {
        using var connection = _db.CreateConnection();
        connection.Execute(
            """
            INSERT INTO artwork_assets (id, content_hash, original_path, width_px, height_px, aspect_class, source_provider, created_at, updated_at)
            VALUES (@id, @hash, @path, @width, @height, @aspect, @provider, @created, @updated);
            INSERT INTO artwork_asset_context
                (artwork_asset_id, entity_id, entity_type, entity_label, media_type, year, role, provider, canonical_id, search_text, created_at)
            VALUES (@id, @contextEntity, @entityType, @label, @mediaType, @year, @role, @provider, NULL, @label, @created);
            """,
            new { id, hash = $"h-{id:N}", path = Path.Combine(_root, $"{id:N}.jpg"), width, height, aspect, provider, created, updated, contextEntity, entityType, label, mediaType, year, role });
    }

    private void SeedBrowseLink(Guid entity, string entityType, Guid asset, string role, bool preferred, string sourceType)
    {
        using var connection = _db.CreateConnection();
        connection.Execute(
            "INSERT INTO entity_artwork_links (id, entity_id, entity_type, artwork_asset_id, role, context, source_asset_type, is_preferred, created_at) VALUES (@id, @entity, @entityType, @asset, @role, '', @sourceType, @preferred, @now);",
            new { id = Guid.NewGuid(), entity, entityType, asset, role, sourceType, preferred, now = DateTimeOffset.UtcNow.ToString("O") });
    }

    private sealed class NoHttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class NoLibraries : ILibraryFolderResolver
    {
        public LibraryFolderEntry? ResolveById(string libraryId) => null;

        public LibraryFolderEntry? ResolveForPath(string absolutePath) => null;

        public ResolvedLibrarySource? ResolveSourceForPath(string absolutePath) => null;

        public string? ResolveSourcePath(string absolutePath) => null;
    }
}
