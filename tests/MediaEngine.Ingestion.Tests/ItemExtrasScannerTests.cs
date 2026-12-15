using System.IO.Compression;
using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Extras;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Ingestion.Tests.Helpers;
using MediaEngine.Storage;
using MediaEngine.Storage.Backup;
using MediaEngine.Storage.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Ingestion.Tests;

public sealed class ItemExtrasScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima_extras_scan_{Guid.NewGuid():N}");
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"tuvima_extras_scan_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _db;
    private readonly ItemExtraRepository _extras;
    private readonly LibraryFolderEntry _library;
    private readonly ItemExtrasScanner _scanner;
    private readonly HashSet<string> _vaultLibraries = [];

    public ItemExtrasScannerTests()
    {
        Directory.CreateDirectory(_root);
        DapperConfiguration.Configure();
        _db = new DatabaseConnection(_dbPath);
        _db.InitializeSchema();
        _db.RunStartupChecks();
        _extras = new ItemExtraRepository(_db);
        _library = new LibraryFolderEntry
        {
            Id = "tv",
            Name = "TV",
            MediaTypes = [MediaType.TV],
            Sources = [new LibrarySourceEntry { Id = "tv-1", Path = _root }],
        };
        var options = new OptionsMonitorStub<IngestionOptions>(new IngestionOptions { LibraryFolders = [_library] });
        _scanner = new ItemExtrasScanner(
            new LibraryFolderResolver(options),
            new MediaTypeExtensionCatalog(),
            _extras,
            new VaultHook(_vaultLibraries),
            options,
            NullLogger<ItemExtrasScanner>.Instance);
    }

    public void Dispose()
    {
        _db.Dispose();
        File.Delete(_dbPath);
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task DocumentIndex_RescansFourFormatsInPlaceWithoutDuplicates()
    {
        Touch("Show/Season 1/Show S01E01.mkv");
        var paths = new[] { "pdf", "txt", "md", "epub" }.Select(extension => Touch($"Show/Extras/Guide.{extension}")).ToList();
        var folder = Path.Combine(_root, "Show");
        await _scanner.SyncItemFolderAsync(folder);
        var profile = Guid.NewGuid();
        var first = await _extras.ListDocumentsAsync(profile);
        await _scanner.SyncItemFolderAsync(folder);
        var second = await _extras.ListDocumentsAsync(profile);

        Assert.Equal(paths.Order(), first.Select(item => item.FilePath).Order());
        Assert.Equal(first.Select(item => item.Id), second.Select(item => item.Id));
        Assert.All(paths, path => Assert.True(File.Exists(path)));
    }

    [Fact]
    public async Task AGuidebookPictureFolderAndClip_AreStoredAsThreeKindsOfExtra_AndNoEpisodeIsClaimed()
    {
        var episode = Touch("Show/Season 1/Show S01E01.mkv");
        Touch("Show/Season 1/Show S01E02.mkv");
        var guide = Touch("Show/Workbook.pdf");
        Touch("Show/Extras/Concept art/a.jpg");
        Touch("Show/Extras/Concept art/b.jpg");
        var clip = Touch("Show/Making of.mkv");

        Assert.True(await _scanner.ClaimsFileAsync(guide, _library));
        Assert.True(await _scanner.ClaimsFileAsync(clip, _library));
        Assert.False(await _scanner.ClaimsFileAsync(episode, _library));

        Assert.True(await _scanner.SyncItemFolderAsync(Path.Combine(_root, "Show")));
        var stored = await _extras.ListByItemFoldersAsync([Path.Combine(_root, "Show")]);

        Assert.Equal(4, stored.Count);
        Assert.Equal(1, stored.Count(extra => extra.Kind == ItemExtraKinds.Document));
        Assert.Equal(2, stored.Count(extra => extra.Kind == ItemExtraKinds.Picture));
        Assert.Equal(1, stored.Count(extra => extra.Kind == ItemExtraKinds.Clip));
    }

    [Fact]
    public async Task AFileTheScanQueued_IsCheckedByTheQueuePass_AndAFileThatLeavesIsKeptAsMissing()
    {
        Touch("Show/Season 1/Show S01E01.mkv");
        var guide = Touch("Show/Workbook.pdf");
        await _scanner.ClaimsFileAsync(guide, _library);
        Assert.Equal(1, await _scanner.SyncQueuedAsync());
        Assert.Single(await _extras.ListByItemFoldersAsync([Path.Combine(_root, "Show")]));

        File.Delete(guide);
        _scanner.NoteFile(guide);
        await _scanner.SyncQueuedAsync();

        // The record stays for a while as "File missing" so a renamed file can be found again (editor v5 D20).
        var kept = Assert.Single(await _extras.ListByItemFoldersAsync([Path.Combine(_root, "Show")]));
        Assert.True(kept.IsMissingFromDisk);
    }

    [Fact]
    public async Task AClipMovedToAnEpisode_IsPlacedInTheShowNamedByItsFolder()
    {
        Touch("Show (2024)/Season 1/Show S01E01.mkv");
        var clip = Touch("Show (2024)/Making of.mkv");

        var described = await _scanner.DescribeAsync(clip, ItemExtraOrigins.UserEpisode, 2, 5);
        Assert.NotNull(described);
        Assert.Equal(ItemExtraKinds.Clip, described.Kind);
        Assert.Equal(Path.Combine(_root, "Show (2024)"), described.ItemFolder);
        await _extras.SetDecisionAsync(described);

        var placement = await _scanner.GetEpisodePlacementAsync(clip);

        Assert.Equal(new ExtraEpisodePlacement("Show", "2024", 2, 5), placement);
        Assert.Null(await _scanner.GetEpisodePlacementAsync(Touch("Show (2024)/Other.mkv")));
    }

    [Fact]
    public async Task AFileOutsideAnyShowFolder_CannotBeDescribedAsAnExtra()
    {
        var loose = Touch("Loose clip.mkv");

        Assert.Null(await _scanner.DescribeAsync(loose, ItemExtraOrigins.UserExtra, null, null));
    }

    [Fact]
    public async Task APersonsDecision_DecidesTheClaim()
    {
        var clip = Touch("Show/Making of.mkv");
        Touch("Show/Season 1/Show S01E01.mkv");
        await _extras.SetDecisionAsync(Decision(clip, ItemExtraOrigins.UserEpisode));

        Assert.False(await _scanner.ClaimsFileAsync(clip, _library));

        var lesson = Touch("Show/Season 1/Show S01E02.mkv");
        await _extras.SetDecisionAsync(Decision(lesson, ItemExtraOrigins.UserExtra));

        Assert.True(await _scanner.ClaimsFileAsync(lesson, _library));
    }

    [Fact]
    public async Task AVaultLibrary_HasNoExtras()
    {
        var guide = Touch("Show/Workbook.pdf");
        Touch("Show/Season 1/Show S01E01.mkv");
        _vaultLibraries.Add(_library.Id);

        Assert.False(await _scanner.ClaimsFileAsync(guide, _library));
        Assert.False(await _scanner.SyncItemFolderAsync(Path.Combine(_root, "Show")));
        Assert.Empty(await _extras.ListByItemFoldersAsync([Path.Combine(_root, "Show")]));
    }

    [Fact]
    public async Task SyncAll_RemovesTheExtrasOfAFolderThatWasDeleted()
    {
        Touch("Show/Season 1/Show S01E01.mkv");
        Touch("Show/Workbook.pdf");
        await _scanner.SyncAllAsync();
        Assert.Single(await _extras.ListByItemFoldersAsync([Path.Combine(_root, "Show")]));

        Directory.Delete(Path.Combine(_root, "Show"), recursive: true);
        await _scanner.SyncAllAsync();

        Assert.Empty(await _extras.ListItemFoldersAsync());
    }

    [Fact]
    public async Task WhenTheShowsEpisodesAreDeleted_ItsExtrasRecordsGoWithIt_AndComeBackIfTheEpisodesReturn()
    {
        var episode = Touch("Show/Season 1/Show S01E01.mkv");
        Touch("Show/Workbook.pdf");
        await _scanner.SyncItemFolderAsync(Path.Combine(_root, "Show"));
        Assert.Single(await _extras.ListByItemFoldersAsync([Path.Combine(_root, "Show")]));

        File.Move(episode, episode + ".away");
        await _scanner.SyncItemFolderAsync(Path.Combine(_root, "Show"));
        Assert.Empty(await _extras.ListByItemFoldersAsync([Path.Combine(_root, "Show")]));

        File.Move(episode + ".away", episode);
        await _scanner.SyncItemFolderAsync(Path.Combine(_root, "Show"));
        Assert.Single(await _extras.ListByItemFoldersAsync([Path.Combine(_root, "Show")]));
    }

    [Fact]
    public async Task AnEpisodeCountIsUntouched_BecauseExtrasNeverEnterThePipeline()
    {
        Touch("Show/Season 1/Show S01E01.mkv");
        Touch("Show/Season 1/Show S01E02.mkv");
        var withoutExtras = Directory.GetFiles(Path.Combine(_root, "Show"), "*", SearchOption.AllDirectories)
            .Count(path => ClaimedAsEpisode(path));

        Touch("Show/Workbook.pdf");
        Touch("Show/Making of.mkv");
        var withExtras = Directory.GetFiles(Path.Combine(_root, "Show"), "*", SearchOption.AllDirectories)
            .Count(path => ClaimedAsEpisode(path));

        Assert.Equal(withoutExtras, withExtras);

        bool ClaimedAsEpisode(string path) =>
            Path.GetExtension(path) is ".mkv" && !_scanner.ClaimsFileAsync(path, _library).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task ResolveScopeFolder_FindsTheTitleFolder_TheSeasonFolder_AndTheFolderOfAnEpisodesOwnFile()
    {
        Touch("Show/Season 1/Show S01E01.mkv");
        Touch("Show/Season 2/Show S02E01.mkv");
        Touch("Show/Workbook.pdf");
        var show = Path.Combine(_root, "Show");

        Assert.Equal(show, await _scanner.ResolveScopeFolderAsync(show, ExtraScope.Root));
        Assert.Equal(Path.Combine(show, "Season 2"), await _scanner.ResolveScopeFolderAsync(show, ExtraScope.ForSeason(2)));
        Assert.Equal(Path.Combine(show, "Season 1"), await _scanner.ResolveScopeFolderAsync(show, ExtraScope.ForEpisode(1, 1)));
        Assert.Null(await _scanner.ResolveScopeFolderAsync(show, ExtraScope.ForSeason(9)));
        Assert.Null(await _scanner.ResolveScopeFolderAsync(show, ExtraScope.ForEpisode(1, 9)));
        Assert.Null(await _scanner.ResolveScopeFolderAsync(Path.Combine(_root, "Not a show"), ExtraScope.Root));
    }

    [Fact]
    public async Task ResolveScopeFolder_IsNullInAVaultLibrary_AndForAFolderOutsideEveryLibrary()
    {
        Touch("Show/Season 1/Show S01E01.mkv");
        var show = Path.Combine(_root, "Show");
        _vaultLibraries.Add(_library.Id);

        Assert.Null(await _scanner.ResolveScopeFolderAsync(show, ExtraScope.Root));
        Assert.Null(await _scanner.ResolveScopeFolderAsync(Path.Combine(Path.GetTempPath(), "somewhere-else"), ExtraScope.Root));
    }

    [Fact]
    public async Task AFileADeletedFromAReadOnlyFolderStayedOn_IsNotListedAgainByTheNextScan()
    {
        Touch("Show/Season 1/Show S01E01.mkv");
        var kept = Touch("Show/Workbook.pdf");
        Touch("Show/Answers.pdf");
        var options = new OptionsMonitorStub<IngestionOptions>(new IngestionOptions { LibraryFolders = [_library] });
        var scanner = new ItemExtrasScanner(
            new LibraryFolderResolver(options),
            new MediaTypeExtensionCatalog(),
            _extras,
            new VaultHook(_vaultLibraries),
            options,
            NullLogger<ItemExtrasScanner>.Instance,
            excluded: new ExcludedPaths(kept));

        Assert.True(await scanner.SyncItemFolderAsync(Path.Combine(_root, "Show")));

        var stored = await _extras.ListByItemFoldersAsync([Path.Combine(_root, "Show")]);
        Assert.Equal(["Answers.pdf"], stored.Select(extra => Path.GetFileName(extra.FilePath)));
    }

    private ItemExtra Decision(string path, string origin) => new(
        Guid.NewGuid(), _library.Id, Path.GetDirectoryName(Path.GetDirectoryName(path)) is { } parent && parent.EndsWith("Show") ? parent : Path.Combine(_root, "Show"),
        path, ItemExtraKinds.Clip, origin, Path.GetFileNameWithoutExtension(path), null, 0, 4, null, null, DateTimeOffset.UtcNow);

    [Fact]
    public async Task PrivateDocumentTags_RoundTripThroughPortableBackupAndRescan()
    {
        var maya = Guid.NewGuid();
        var alex = Guid.NewGuid();
        using (var connection = _db.CreateConnection())
        {
            foreach (var profile in new[] { maya, alex })
            {
                connection.Execute("INSERT INTO profiles (id, display_name, created_at) VALUES (@id, @name, @stamp)",
                    new { id = GuidSql.ToBlob(profile), name = profile.ToString(), stamp = "2026-12-01T00:00:00Z" });
            }
        }

        var original = await ScanDocumentAsync("Signal", "original");
        await _extras.SetDocumentTagAsync(maya, original.Id, "Research", true);
        await _extras.SetDocumentTagAsync(alex, original.Id, "Lessons", true);
        var repository = new PersonalStateBackupRepository(_db);
        var export = RoundTrip(repository.Export(BackupScope.WholeLibrary));
        using var target = new ItemExtrasScannerTests();
        var now = DateTimeOffset.UtcNow;
        var restored = new BackupRestoreRepository(target._db).Import(export, "test.zip", now, null, now);
        var waiting = new WaitingPersonalStateRepository(target._db);
        var other = await target.ScanDocumentAsync("Signal Returns", "unrelated");
        // Even a collision with the archived row id cannot send a private tag to the wrong show.
        using (var connection = target._db.CreateConnection())
        {
            connection.Execute("UPDATE item_extras SET id = @stale WHERE id = @scanned",
                new { stale = GuidSql.ToBlob(original.Id), scanned = GuidSql.ToBlob(other.Id) });
        }

        Assert.Equal(0, waiting.RunPass(now.AddMinutes(1), 100, 90).Attached);
        Assert.Equal(2, waiting.CountWaiting(includeWithheld: false));
        var correct = await target.ScanDocumentAsync("Signal", "original");
        Assert.NotEqual(original.Id, correct.Id);
        var attached = waiting.RunPass(now.AddMinutes(2), 100, 90).Attached;
        Assert.Equal(0, export.Contents.DroppedRows);
        Assert.Equal(2, restored.WaitingRows);
        Assert.Equal(2, attached);
        Assert.Equal(0, waiting.RunPass(now.AddMinutes(3), 100, 90).Attached);
        foreach (var (profile, tag) in new[] { (maya, "Research"), (alex, "Lessons") })
        {
            var documents = await target._extras.ListDocumentsAsync(profile);
            Assert.Empty(documents.Single(item => item.Id == original.Id).TagList);
            Assert.Equal(tag, Assert.Single(documents.Single(item => item.Id == correct.Id).TagList));
        }

        var personal = RoundTrip(repository.Export(BackupScope.ForProfile(maya)));
        var table = personal.Tables.Single(item => item.Table == "profile_document_tags");
        var row = Assert.Single(table.Rows);
        Assert.Contains(row, value => value is BackupValue.Text { Value: "Research" });
        Assert.DoesNotContain(row, value => value is BackupValue.Text { Value: "Lessons" });
        Assert.Contains(row, value => value is BackupValue.TitleRef);
    }

    private static BackupExport RoundTrip(BackupExport export)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            BackupArchiveFormat.Write(archive, export);
        }

        stream.Position = 0;
        using var reader = new ZipArchive(stream, ZipArchiveMode.Read);
        return BackupArchiveFormat.Read(reader);
    }

    private async Task<ItemExtra> ScanDocumentAsync(string show, string identity)
    {
        var video = Touch($"{show}/Season 1/{show} S01E01.mkv");
        File.WriteAllText(video, identity);
        var guide = Touch($"{show}/Extras/Guide.pdf");
        var work = GuidSql.ToBlob(Guid.NewGuid());
        var edition = GuidSql.ToBlob(Guid.NewGuid());
        var asset = GuidSql.ToBlob(Guid.NewGuid());
        using (var connection = _db.CreateConnection())
        {
            connection.Execute("INSERT INTO works (id, media_type) VALUES (@work, 'TV')", new { work });
            connection.Execute("INSERT INTO editions (id, work_id) VALUES (@edition, @work)", new { edition, work });
            connection.Execute(
                "INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, library_id) VALUES (@asset, @edition, @hash, @video, 'tv')",
                new { asset, edition, hash = MediaEngine.Domain.Services.Hashing.Sha256Hex(identity), video });
        }

        await _scanner.SyncItemFolderAsync(Path.Combine(_root, show));
        return (await _extras.ListDocumentsAsync(Guid.NewGuid())).Single(item => item.FilePath == guide);
    }

    private string Touch(string relative)
    {
        var path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[4]);
        return path;
    }

    private sealed class ExcludedPaths(string path) : IExcludedSourceFileFilter
    {
        public Task<bool> ShouldSkipAsync(string fullPath, CancellationToken ct = default) =>
            Task.FromResult(string.Equals(Path.GetFullPath(fullPath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));

        public void Invalidate()
        {
        }
    }

    private sealed class VaultHook(HashSet<string> vaultLibraries) : IVaultIngestionHook
    {
        public Task<bool> IsVaultLibraryAsync(string? libraryId, CancellationToken ct = default) =>
            Task.FromResult(libraryId is not null && vaultLibraries.Contains(libraryId));

        public Task<bool> IsVaultAssetAsync(Guid assetId, CancellationToken ct = default) => Task.FromResult(false);

        public Task OnFileRegisteredAsync(VaultRegisteredFile file, CancellationToken ct = default) => Task.CompletedTask;
    }
}
