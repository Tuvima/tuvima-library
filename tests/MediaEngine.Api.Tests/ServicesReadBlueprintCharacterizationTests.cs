using System.Reflection;
using System.Runtime.CompilerServices;
using Dapper;
using MediaEngine.Api.Services;
using MediaEngine.Application.Enrichment;
using MediaEngine.Application.Pipeline;
using MediaEngine.Application.Upkeep;
using MediaEngine.Storage;
using MediaEngine.TestSupport;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins four service reads that no other test reaches (the Wikidata-missing sweep's work list and asset lookup, the Vault file ids
/// the reconciliation skips, and the file a work's artwork sidecar is exported beside), so the query text can move into the data
/// store module (WP18 group 10) without changing what the services see. They were written against the reads before they moved
/// and pass unchanged after it.
/// </summary>
public sealed class ServicesReadBlueprintCharacterizationTests : IDisposable
{
    private const BindingFlags NonPublic = BindingFlags.Instance | BindingFlags.NonPublic;

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"services_blueprints_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _db;

    public ServicesReadBlueprintCharacterizationTests()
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
    public void TheMissingUniverseSweep_ListsWorksWhoseWikidataMatchIsMissing_WithTheTitleAndMediaTypeOfTheirFirstFile()
    {
        var titled = SeedWork("Music", wikidataStatus: "missing");
        var titledAsset = SeedAsset(titled, "C:/qa/titled.flac");
        SeedValue(titledAsset, "title", "Alpha");
        SeedValue(titledAsset, "media_type", "Music");
        var bare = SeedWork("Music", wikidataStatus: "missing");
        SeedAsset(bare, "C:/qa/bare.flac");
        var withoutFile = SeedWork("Book", wikidataStatus: "missing");
        var confirmed = SeedWork("Music", wikidataStatus: "confirmed");
        SeedValue(SeedAsset(confirmed, "C:/qa/confirmed.flac"), "title", "Beta");

        var rows = LoadMissingWorks();

        Assert.Equal(3, rows.Count);
        Assert.Contains((titled, (string?)"Alpha", "Music"), rows);
        Assert.Contains((bare, (string?)null, "Unknown"), rows);
        Assert.Contains((withoutFile, (string?)null, "Unknown"), rows);
    }

    [Fact]
    public void TheMissingUniverseSweep_ReadsAtMostOneHundredWorksPerSweep()
    {
        for (var index = 0; index < 101; index++)
        {
            SeedWork("Music", wikidataStatus: "missing");
        }

        Assert.Equal(100, LoadMissingWorks().Count);
    }

    [Fact]
    public void TheMissingUniverseSweep_FindsTheFileOfAWork_AndNothingForAWorkWithoutOne()
    {
        var work = SeedWork("Music", wikidataStatus: "missing");
        var asset = SeedAsset(work, "C:/qa/one.flac");
        var empty = SeedWork("Music", wikidataStatus: "missing");

        var sweep = Uninitialized<MissingUniverseSweepService>();

        Assert.Equal(asset, (Guid?)typeof(MissingUniverseSweepService).GetMethod("LoadAssetIdForWork", NonPublic)!.Invoke(sweep, [work]));
        Assert.Null((Guid?)typeof(MissingUniverseSweepService).GetMethod("LoadAssetIdForWork", NonPublic)!.Invoke(sweep, [empty]));
    }

    [Fact]
    public void TheReconciliation_ReadsTheIdsOfEveryFileInAVaultLibrary_IgnoringCase_AndNoOthers()
    {
        var work = SeedWork("Photos");
        var inVault = SeedAsset(work, "C:/qa/vault.jpg", libraryId: "ABCDEF00-0000-0000-0000-000000000001");
        var otherLibrary = SeedAsset(work, "C:/qa/other.jpg", libraryId: "ABCDEF00-0000-0000-0000-000000000002");
        var noLibrary = SeedAsset(work, "C:/qa/none.jpg", libraryId: null);
        using (var connection = _db.CreateConnection())
        {
            connection.Execute(
                "INSERT INTO vault_libraries (library_id, adults_confirmed_at, created_at, updated_at) VALUES ('abcdef00-0000-0000-0000-000000000001', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');");
        }

        var reconciliation = Uninitialized<LibraryReconciliationService>();
        var ids = (HashSet<Guid>)typeof(LibraryReconciliationService).GetMethod("ReadVaultAssetIds", NonPublic)!.Invoke(reconciliation, [])!;

        Assert.Equal(new HashSet<Guid> { inVault }, ids);
        Assert.DoesNotContain(otherLibrary, ids);
        Assert.DoesNotContain(noLibrary, ids);
    }

    [Fact]
    public void TheAssetExport_ReadsTheMediaTypeAndTheNearestFileOfAWork_AndNothingForAnUnknownWork()
    {
        var show = SeedWork("TV");
        var season = SeedWork("TV", parent: show);
        var episode = SeedWork("TV", parent: season);
        SeedAsset(episode, "C:/qa/Show/Season 1/episode.mkv");
        SeedAsset(season, "C:/qa/Show/Season 1/season-extra.mkv");

        var ownFile = SeedWork("Movies");
        SeedAsset(ownFile, "C:/qa/Movie/movie.mkv");
        var noFile = SeedWork("Movies");

        var export = Uninitialized<AssetExportService>();
        var resolve = typeof(AssetExportService).GetMethod("ResolveWorkExportContext", NonPublic)!;

        var fromShow = resolve.Invoke(export, [show])!;
        Assert.Equal("TV", Read(fromShow, "MediaType"));
        Assert.Equal(show, Read(fromShow, "WorkId"));
        Assert.Equal("C:/qa/Show/Season 1/season-extra.mkv", Read(fromShow, "RepresentativeMediaFilePath"));

        var fromMovie = resolve.Invoke(export, [ownFile])!;
        Assert.Equal("C:/qa/Movie/movie.mkv", Read(fromMovie, "RepresentativeMediaFilePath"));

        var fromEmpty = resolve.Invoke(export, [noFile])!;
        Assert.Null(Read(fromEmpty, "RepresentativeMediaFilePath"));
        Assert.Null(resolve.Invoke(export, [Guid.NewGuid()]));
    }

    private List<(Guid WorkId, string? Title, string MediaType)> LoadMissingWorks()
    {
        var sweep = Uninitialized<MissingUniverseSweepService>();
        return (List<(Guid WorkId, string? Title, string MediaType)>)typeof(MissingUniverseSweepService)
            .GetMethod("LoadMissingWorks", NonPublic)!.Invoke(sweep, [])!;
    }

    private T Uninitialized<T>() where T : class
    {
        var instance = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        typeof(T).GetField("_db", NonPublic)!.SetValue(instance, _db);
        return instance;
    }

    private static object? Read(object value, string property) => value.GetType().GetProperty(property)!.GetValue(value);

    private Guid SeedWork(string mediaType, Guid? parent = null, string? wikidataStatus = null)
    {
        var id = Guid.NewGuid();
        using var connection = _db.CreateConnection();
        connection.Execute(
            "INSERT INTO works(id, media_type, work_kind, parent_work_id, curator_state, wikidata_status) VALUES (@id, @mediaType, @kind, @parent, 'accepted', COALESCE(@wikidataStatus, 'pending'));",
            new { id, mediaType, parent, wikidataStatus, kind = parent is null ? "standalone" : "child" });
        return id;
    }

    private Guid SeedAsset(Guid work, string path, string? libraryId = null)
    {
        var edition = Guid.NewGuid();
        var asset = Guid.NewGuid();
        using var connection = _db.CreateConnection();
        connection.Execute("INSERT INTO editions(id, work_id) VALUES (@edition, @work);", new { edition, work });
        connection.Execute(
            "INSERT INTO media_assets(id, edition_id, content_hash, file_path_root, status, library_id) VALUES (@asset, @edition, @hash, @path, 'Normal', @libraryId);",
            new { asset, edition, hash = $"hash-{asset:N}", path, libraryId });
        return asset;
    }

    private void SeedValue(Guid entity, string key, string value)
    {
        using var connection = _db.CreateConnection();
        connection.Execute(
            "INSERT INTO canonical_values(entity_id, key, value, last_scored_at) VALUES (@entity, @key, @value, CURRENT_TIMESTAMP);",
            new { entity, key, value });
    }
}
