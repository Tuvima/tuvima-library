using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using MediaEngine.Domain;
using MediaEngine.Storage.Backup;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.Tests.Backup;

/// <summary>
/// Version 11 of the kept fixes (spec backup-and-restore D27 to D32): a locked or rejected match on a show or album, kept by a few of the
/// files under it (WP12), and what a restore does with fixes whose file is already in the Library (WP14). Each test builds a real SQLite
/// data store, exports it and reads or restores the result.
/// </summary>
public sealed class KeptFixShowAlbumAndPresentFileTests : IDisposable
{
    private static readonly DateTimeOffset RestoredAt = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
    private const string Stamp = "2026-12-03T08:00:00Z";

    private readonly List<Store> _stores = [];

    // ---------------------------------------------------------------------------------------------------------
    // WP12: what a backup keeps for a show or album
    // ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void Export_ALockedShowAndARejectedAlbum_AreKeptByAFewOfTheFilesUnderThem()
    {
        var store = NewStore();
        var show = SeedShow(store, episodes: 8, qid: "Q900", locked: true);
        SeedAlbum(store, tracks: 3, qid: "Q800", rejected: """["Q801","Q802"]""");

        var export = new PersonalStateBackupRepository(store.Database).Export(BackupScope.WholeLibrary);

        var fixes = export.KeptFixes.Where(fix => fix.Kind == KeptFixKind.ParentMatch).ToList();
        Assert.Equal(2, fixes.Count);

        var showFix = Assert.Single(fixes, fix => fix.Target!.Ids["wikidata_qid"] == "Q900");
        Assert.True(showFix.Locked);
        Assert.Equal(KeptFix.MaxChildFiles, showFix.ChildFingerprints.Count);
        Assert.Contains(show.Hashes[0], showFix.ChildFingerprints); // the first episode
        Assert.Contains(show.Hashes[^1], showFix.ChildFingerprints); // the last episode
        Assert.Contains(show.Hashes[4], showFix.ChildFingerprints); // one from the middle
        Assert.All(showFix.ChildFingerprints, hash => Assert.Contains(hash, show.Hashes));
        Assert.Equal(showFix.ChildFingerprints.Min(StringComparer.Ordinal), showFix.Fingerprint);

        var albumFix = Assert.Single(fixes, fix => fix.Target!.Ids["wikidata_qid"] == "Q800");
        Assert.False(albumFix.Locked);
        Assert.Equal(["Q801", "Q802"], albumFix.RejectedQids);
        Assert.Equal(3, albumFix.ChildFingerprints.Count); // an album with three tracks is kept by all three
    }

    [Fact]
    public void Export_OfAShowAndAnAlbumFix_HoldsNoOtherCatalogueRows_AndNoTitleInTheRawBytes()
    {
        var store = NewStore();
        SeedShow(store, episodes: 3, qid: "Q900", locked: true, title: "SHOW-TITLE-MARKER");
        SeedAlbum(store, tracks: 2, qid: "Q800", rejected: """["Q801"]""", title: "ALBUM-TITLE-MARKER");

        var export = new PersonalStateBackupRepository(store.Database).Export(BackupScope.WholeLibrary);

        Assert.Equal(2, export.KeptFixes.Count);
        Assert.DoesNotContain(export.Tables.Concat(export.Choices).Concat(export.Corrections), table => table.Table is "works" or "editions" or "media_assets");
        var text = ArchiveText(export);
        Assert.DoesNotContain("SHOW-TITLE-MARKER", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ALBUM-TITLE-MARKER", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/media/", text, StringComparison.Ordinal); // no file path
    }

    [Fact]
    public void Export_CountsShowAndAlbumFixes_InTheFixesTheBackupIncludes()
    {
        var store = NewStore();
        SeedShow(store, episodes: 3, qid: "Q900", locked: true);
        SeedAlbum(store, tracks: 2, qid: "Q800", rejected: """["Q801"]""");
        store.AddMovie("Film", qid: "Q111", hash: Hash(900), matchLocked: true);

        var backup = new PersonalStateBackupRepository(store.Database);
        var export = backup.Export(BackupScope.WholeLibrary);

        Assert.Equal(3, backup.CountKeptFixes());
        Assert.Equal(3, export.Contents.KeptFixRows);
    }

    [Fact]
    public void Export_AShowWithNothingLockedOrRejected_HoldsNoFix()
    {
        var store = NewStore();
        SeedShow(store, episodes: 3, qid: "Q900", locked: false);

        Assert.Empty(new PersonalStateBackupRepository(store.Database).Export(BackupScope.WholeLibrary).KeptFixes);
    }

    [Fact]
    public void Export_AShowWhoseFilesAreAllInTheVault_IsLeftOutEntirely()
    {
        var store = NewStore();
        store.AddVaultLibrary("vault-1");
        SeedShow(store, episodes: 3, qid: "Q900", locked: true, libraryId: "vault-1");

        var export = new PersonalStateBackupRepository(store.Database).Export(BackupScope.WholeLibrary);

        Assert.Empty(export.KeptFixes);
        Assert.Equal(1, export.Contents.KeptFixesLeftOut);
    }

    [Fact]
    public void Archive_AThousandShowAndAlbumFixesAddUnderFiveHundredKilobytes()
    {
        var fixes = Enumerable.Range(0, 1000).Select(i => KeptFix.ForParentMatch(
            KeptFixTarget.FromIds(new Dictionary<string, string> { ["wikidata_qid"] = "Q" + (1000000 + i * 7) }),
            locked: true,
            rejectedQids: ["Q" + (5000000 + i)],
            childFingerprints: Enumerable.Range(0, KeptFix.MaxChildFiles).Select(file => Hash(i * 10 + file)))).ToList();
        var export = EmptyExport() with { KeptFixes = fixes };

        var growth = ArchiveBytes(export).Length - ArchiveBytes(EmptyExport()).Length;

        Assert.True(growth < 500 * 1024, $"1,000 show and album fixes added {growth} bytes to the backup.");
        Assert.True(EntryText(export, BackupArchiveFormat.FixesEntry).Length < 500 * 1024, "The fixes are over 500 KB even before the archive compresses them.");
    }

    [Fact]
    public void Archive_RoundTripsAShowFixWithItsFilesExactly()
    {
        var store = NewStore();
        SeedShow(store, episodes: 9, qid: "Q900", locked: true);
        var export = new PersonalStateBackupRepository(store.Database).Export(BackupScope.WholeLibrary);

        var read = RoundTrip(export);

        var written = Assert.Single(export.KeptFixes);
        var back = Assert.Single(read.KeptFixes);
        Assert.Equal(KeptFixJson.ToJson(written), KeptFixJson.ToJson(back));
        Assert.Equal(written.ChildFingerprints, back.ChildFingerprints);
        Assert.Equal(written.Fingerprint, back.ChildFingerprints[0]);
    }

    [Fact]
    public void Read_ABackupMadeBeforeShowAndAlbumFixes_ImportsUnchanged()
    {
        var old = """{"fixes":[{"fingerprint":"FP","kind":"match","target":{"ids":{"wikidata_qid":"Q111"}},"locked":true,"match_source":"User","rejected_qids":["Q222"]}]}""".Replace("FP", Hash('a'), StringComparison.Ordinal);
        using var stream = ArchiveWith(
            ("data/contents.json", ContentsJson),
            ("data/titles.json", """{"titles":[]}"""),
            ("data/fixes.json", old));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

        var export = BackupArchiveFormat.Read(archive);
        var target = NewStore();
        var result = new BackupRestoreRepository(target.Database).Import(export, "old.zip", null, null, RestoredAt);

        var fix = Assert.Single(export.KeptFixes);
        Assert.Equal(KeptFixKind.Match, fix.Kind);
        Assert.Empty(fix.ChildFingerprints);
        Assert.Equal(1, result.KeptFixesStored);
        Assert.Equal(1, target.Scalar("SELECT COUNT(*) FROM kept_fixes"));
    }

    [Theory]
    [InlineData("""{"fixes":[{"fingerprint":"FP","kind":"parent_match","target":{"ids":{"wikidata_qid":"Q1"}},"locked":true,"children":["abc"]}]}""")] // not a fingerprint
    [InlineData("""{"fixes":[{"fingerprint":"FP","kind":"parent_match","target":{"ids":{"wikidata_qid":"Q1"}},"locked":true,"children":["FP"]}]}""")] // the first file named twice
    [InlineData("""{"fixes":[{"fingerprint":"FP","kind":"parent_match","target":{"ids":{"wikidata_qid":"Q1"}}}]}""")] // neither locked nor rejected
    [InlineData("""{"fixes":[{"fingerprint":"FP","kind":"parent_match","locked":true}]}""")] // no target
    [InlineData("""{"fixes":[{"fingerprint":"FP","kind":"match","target":{},"children":["bb"]}]}""")] // other files on a fix that is not a show or album fix
    public void Read_AShowFixThatIsNotWellFormed_IsRefused(string fixesJson)
    {
        var json = fixesJson.Replace("FP", Hash('a'), StringComparison.Ordinal).Replace("\"bb\"", "\"" + Hash('b') + "\"", StringComparison.Ordinal);
        using var stream = ArchiveWith(("data/contents.json", ContentsJson), ("data/titles.json", """{"titles":[]}"""), ("data/fixes.json", json));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

        Assert.Throws<InvalidDataException>(() => BackupArchiveFormat.Read(archive));
    }

    [Fact]
    public async Task Import_StoresAShowFixOncePerFile_SoAnyOfItsFilesFindsIt()
    {
        var source = NewStore();
        var target = NewStore();
        var show = SeedShow(source, episodes: 8, qid: "Q900", locked: true);
        var export = RoundTrip(new PersonalStateBackupRepository(source.Database).Export(BackupScope.WholeLibrary));
        var fix = Assert.Single(export.KeptFixes);

        var result = new BackupRestoreRepository(target.Database).Import(export, "backup.zip", null, null, RestoredAt);

        Assert.Equal(1, result.KeptFixesStored);
        Assert.Equal(5, target.Scalar("SELECT COUNT(*) FROM kept_fixes WHERE kind = 'parent_match'"));
        var repository = new KeptFixRepository(target.Database);
        foreach (var file in fix.ChildFingerprints)
        {
            var found = Assert.Single(await repository.FindByFingerprintAsync(file));
            Assert.Equal(KeptFixKind.ParentMatch, found.Kind);
            Assert.Equal(file, found.Fingerprint); // it reads as this file's, so every later step is keyed by it
            Assert.Equal("Q900", found.Target!.Ids["wikidata_qid"]);
        }

        Assert.Empty(await repository.FindByFingerprintAsync(show.Hashes[1])); // a file the fix is not pinned to finds nothing
    }

    [Fact]
    public async Task AShowFixPinnedToFiveFiles_CountsAsOneFixWaiting_UntilAnyOfItsFilesReturns()
    {
        var source = NewStore();
        var target = NewStore();
        SeedShow(source, episodes: 8, qid: "Q900", locked: true);
        Restore(source, target);
        var repository = new KeptFixRepository(target.Database);

        Assert.Equal(5, target.Scalar("SELECT COUNT(*) FROM kept_fixes"));
        var waiting = await repository.GetCountsAsync();
        Assert.Equal(1, waiting.Waiting);
        Assert.Equal(0, waiting.BeingApplied);

        target.AddMovie("Back", qid: null, hash: Hash(2)); // one of the pinned files comes back
        var back = await repository.GetCountsAsync();
        Assert.Equal(0, back.Waiting); // the fix is no longer waiting for its files; it is the one file's to apply
    }

    [Fact]
    public async Task ApplyingAShowFix_DropsEveryCopy_SoTheNextFileFindsItDone()
    {
        var source = NewStore();
        var target = NewStore();
        SeedShow(source, episodes: 8, qid: "Q900", locked: true);
        var export = RoundTrip(new PersonalStateBackupRepository(source.Database).Export(BackupScope.WholeLibrary));
        new BackupRestoreRepository(target.Database).Import(export, "backup.zip", null, null, RestoredAt);
        var repository = new KeptFixRepository(target.Database);
        var files = export.KeptFixes[0].ChildFingerprints;

        await repository.ConsumeParentFixAsync(files[2]);

        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM kept_fixes"));
    }

    [Fact]
    public async Task GivingUpOnAShowFixForOneFile_LeavesTheOtherFilesCopies()
    {
        var source = NewStore();
        var target = NewStore();
        SeedShow(source, episodes: 8, qid: "Q900", locked: true);
        var export = RoundTrip(new PersonalStateBackupRepository(source.Database).Export(BackupScope.WholeLibrary));
        new BackupRestoreRepository(target.Database).Import(export, "backup.zip", null, null, RestoredAt);

        await new KeptFixRepository(target.Database).ConsumeAsync(export.KeptFixes[0].ChildFingerprints[1], KeptFixKind.ParentMatch);

        Assert.Equal(4, target.Scalar("SELECT COUNT(*) FROM kept_fixes"));
    }

    [Fact]
    public void Export_CarriesOnAShowFixWhoseFilesHaveNotReturned_OnlyOnce()
    {
        var source = NewStore();
        var target = NewStore();
        SeedShow(source, episodes: 8, qid: "Q900", locked: true);
        new BackupRestoreRepository(target.Database).Import(
            new PersonalStateBackupRepository(source.Database).Export(BackupScope.WholeLibrary), "backup.zip", null, null, RestoredAt);

        var next = new PersonalStateBackupRepository(target.Database).Export(BackupScope.WholeLibrary);

        var carried = Assert.Single(next.KeptFixes);
        Assert.Equal(KeptFixKind.ParentMatch, carried.Kind);
        Assert.Equal(KeptFix.MaxChildFiles, carried.ChildFingerprints.Count);
    }

    // ---------------------------------------------------------------------------------------------------------
    // WP14: fixes for files already in the Library
    // ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Import_QueuesAFixWhoseFileIsAlreadyInTheLibrary_WithoutAnyRescanOrNewFingerprint()
    {
        var source = NewStore();
        source.AddMovie("Dune", qid: "Q111", hash: Hash('a'), matchLocked: true, matchSource: "user");
        var target = NewStore();
        target.AddMovie("Dune Part Two", qid: "Q999", hash: Hash('a'));

        var result = Restore(source, target);

        Assert.Equal(1, result.KeptFixesQueued);
        Assert.Equal(0, result.KeptFixesKeptCurrent);
        Assert.Equal(1, target.Scalar("SELECT COUNT(*) FROM kept_fixes WHERE deferred_at IS NOT NULL"));
        var listed = Assert.Single(await new KeptFixRepository(target.Database).ListDeferredAsync());
        Assert.Equal(KeptFixKind.Match, listed.Fix.Kind);
        var counts = await new KeptFixRepository(target.Database).GetCountsAsync();
        Assert.Equal(1, counts.BeingApplied);
        Assert.Equal(0, counts.KeptCurrent);
        Assert.Equal("Q999", target.Text("SELECT wikidata_qid FROM works WHERE wikidata_qid IS NOT NULL")); // nothing is applied inside the restore itself
    }

    [Fact]
    public async Task Import_LeavesAFileWithADifferentLockedChoiceAlone_AndCountsIt()
    {
        var source = NewStore();
        source.AddMovie("Dune", qid: "Q111", hash: Hash('a'), matchLocked: true, matchSource: "user");
        source.AddMovie("Arrival", qid: "Q222", hash: Hash('b'), matchLocked: true, matchSource: "user");
        var target = NewStore();
        // The same two files, fixed again since the backup: the first to another title, the second not at all.
        target.AddMovie("Dune", qid: "Q555", hash: Hash('a'), matchLocked: true, matchSource: "user");
        target.AddMovie("Arrival", qid: null, hash: Hash('b'));

        var result = Restore(source, target);

        Assert.Equal(1, result.KeptFixesKeptCurrent);
        Assert.Equal(1, result.KeptFixesQueued);
        Assert.Equal("Q555", target.Text($"SELECT w.wikidata_qid FROM works w JOIN editions e ON e.work_id = w.id JOIN media_assets ma ON ma.edition_id = e.id WHERE ma.content_hash = '{Hash('a')}'"));
        Assert.Equal(0, target.Scalar($"SELECT COUNT(*) FROM kept_fixes WHERE fingerprint = '{Hash('a')}'")); // dropped: the current choice stays
        Assert.Equal(1, target.Scalar($"SELECT COUNT(*) FROM kept_fixes WHERE fingerprint = '{Hash('b')}' AND deferred_at IS NOT NULL")); // a file with no lock takes the backup's fix
        var counts = await new KeptFixRepository(target.Database).GetCountsAsync();
        Assert.Equal(1, counts.KeptCurrent);
        Assert.Equal(1, counts.BeingApplied);
    }

    [Fact]
    public void Import_AFileThatAlreadyHoldsTheSameLockedChoice_NeedsNothing_AndIsNotReportedAsKept()
    {
        var source = NewStore();
        source.AddMovie("Dune", qid: "Q111", hash: Hash('a'), matchLocked: true, matchSource: "user");
        var target = NewStore();
        target.AddMovie("Dune", qid: "Q111", hash: Hash('a'), matchLocked: true, matchSource: "user");

        var result = Restore(source, target);

        Assert.Equal(0, result.KeptFixesQueued);
        Assert.Equal(0, result.KeptFixesKeptCurrent);
        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM kept_fixes"));
    }

    [Fact]
    public void Import_AFixWhoseFileHasNotReturned_StaysWaiting_AndIsNotQueued()
    {
        var source = NewStore();
        source.AddMovie("Dune", qid: "Q111", hash: Hash('a'), matchLocked: true, matchSource: "user");
        var target = NewStore();
        target.AddMovie("Something else", qid: "Q5", hash: Hash('f'));

        var result = Restore(source, target);

        Assert.Equal(0, result.KeptFixesQueued);
        Assert.Equal(1, target.Scalar("SELECT COUNT(*) FROM kept_fixes WHERE deferred_at IS NULL"));
    }

    [Fact]
    public void Import_AShowFixWithOneFileAlreadyInTheLibrary_IsQueuedOnce_AndKeptCurrentWhenTheShowHasADifferentLock()
    {
        var source = NewStore();
        var shown = SeedShow(source, episodes: 8, qid: "Q900", locked: true);
        var fix = Assert.Single(new PersonalStateBackupRepository(source.Database).Export(BackupScope.WholeLibrary).KeptFixes);

        var queuedTarget = NewStore();
        SeedShow(queuedTarget, episodes: 8, qid: "Q777", locked: false, hashOffset: 0); // the same files, show not locked
        var queued = Restore(source, queuedTarget);
        Assert.Equal(1, queued.KeptFixesQueued);
        Assert.Equal(KeptFix.MaxChildFiles, queuedTarget.Scalar("SELECT COUNT(*) FROM kept_fixes WHERE deferred_at IS NOT NULL"));

        var keptTarget = NewStore();
        SeedShow(keptTarget, episodes: 8, qid: "Q777", locked: true, hashOffset: 0); // the same files, show locked to another title since
        var kept = Restore(source, keptTarget);
        Assert.Equal(1, kept.KeptFixesKeptCurrent);
        Assert.Equal(0, kept.KeptFixesQueued);
        Assert.Equal(0, keptTarget.Scalar("SELECT COUNT(*) FROM kept_fixes")); // every copy of the fix goes with it
        Assert.Equal("Q777", keptTarget.Text("SELECT wikidata_qid FROM works WHERE parent_work_id IS NULL"));
        Assert.Equal(KeptFix.MaxChildFiles, fix.ChildFingerprints.Count);
        Assert.Contains(shown.Hashes[0], fix.ChildFingerprints);
    }

    [Fact]
    public void Import_ASeriesPlacementOnAFileWithoutALockedPlacement_IsQueued_AndOneWithADifferentLockedPlacementIsKept()
    {
        var source = NewStore();
        var series = source.AddCollection("Dune Novels", qid: "Q555");
        source.AddMovie("Dune", qid: "Q111", hash: Hash('a'), seriesLockedTo: series, seriesLocked: true);
        source.AddMovie("Arrival", qid: "Q222", hash: Hash('b'), seriesLockedTo: series, seriesLocked: true);
        var target = NewStore();
        var other = target.AddCollection("Another Series", qid: "Q666");
        target.AddMovie("Dune", qid: "Q111", hash: Hash('a'));
        target.AddMovie("Arrival", qid: "Q222", hash: Hash('b'), seriesLockedTo: other, seriesLocked: true);

        var result = Restore(source, target);

        Assert.Equal(1, result.KeptFixesQueued);
        Assert.Equal(1, result.KeptFixesKeptCurrent);
    }

    [Fact]
    public async Task Import_OfFiveHundredFixesForFilesInTheLibrary_QueuesThemAllAtOnce_AndTheRetryTakesThemAPageAtATime()
    {
        var source = NewStore();
        var target = NewStore();
        using (var connection = source.Database.CreateConnection())
        using (var transaction = connection.BeginTransaction())
        {
            for (var i = 0; i < 500; i++)
            {
                AddBareMovie(connection, transaction, "Q" + (2000000 + i), Hash(i), locked: true);
            }

            transaction.Commit();
        }

        using (var connection = target.Database.CreateConnection())
        using (var transaction = connection.BeginTransaction())
        {
            for (var i = 0; i < 500; i++)
            {
                AddBareMovie(connection, transaction, null, Hash(i), locked: false);
            }

            transaction.Commit();
        }

        var result = Restore(source, target);

        Assert.Equal(500, result.KeptFixesStored);
        Assert.Equal(500, result.KeptFixesQueued);
        var repository = new KeptFixRepository(target.Database);
        Assert.Equal(500, (await repository.GetCountsAsync()).BeingApplied);
        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM works WHERE wikidata_match_locked = 1")); // the restore itself applied nothing
        Assert.Equal(200, (await repository.ListDeferredAsync()).Count); // the background pass takes a bounded page, so it never holds the Engine up
    }

    // ---------------------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------------------

    private const string ContentsJson =
        """{"kind":"settings-and-personal-state","scope":"library","configuration_tables":0,"configuration_rows":0,"personal_rows":0,"choice_rows":0,"titles":0,"titles_recognised_by_file_only":0,"profiles":0,"dropped_rows":0,"correction_rows":0,"portable_values_kept_machine_bound":0,"withheld_rows":0}""";

    private sealed record Shown(List<string> Hashes);

    /// <summary>A show with one season of <paramref name="episodes"/> episodes, each a file. File <c>i</c> has fingerprint <c>Hash(hashOffset + i)</c>.</summary>
    private static Shown SeedShow(Store store, int episodes, string qid, bool locked, string? title = null, string? libraryId = null, int hashOffset = 0)
    {
        var show = store.AddWork("TV", qid, "parent", null, null, title);
        if (locked)
        {
            store.Run("UPDATE works SET wikidata_match_locked = 1, wikidata_match_source = 'user' WHERE id = @id", new { id = show });
        }

        var season = store.AddWork("TV", null, "parent", show, 1);
        var hashes = new List<string>();
        for (var i = 0; i < episodes; i++)
        {
            var episode = store.AddWork("TV", null, "child", season, i + 1);
            var hash = Hash(hashOffset + i);
            store.AddFile(episode, hash, $"/media/tv/episode-{i}.mkv", libraryId);
            hashes.Add(hash);
        }

        return new Shown(hashes);
    }

    private static Shown SeedAlbum(Store store, int tracks, string qid, string? rejected = null, string? title = null)
    {
        var album = store.AddWork("Music", qid, "parent", null, null, title);
        store.Run("UPDATE works SET wikidata_rejected_qids_json = @rejected WHERE id = @id", new { id = album, rejected });
        var hashes = new List<string>();
        for (var i = 0; i < tracks; i++)
        {
            var track = store.AddWork("Music", null, "child", album, i + 1);
            var hash = Hash(5000 + i);
            store.AddFile(track, hash, $"/media/music/track-{i}.flac");
            hashes.Add(hash);
        }

        return new Shown(hashes);
    }

    private static void AddBareMovie(SqliteConnection connection, SqliteTransaction transaction, string? qid, string hash, bool locked)
    {
        var work = GuidSql.ToBlob(Guid.NewGuid());
        var edition = GuidSql.ToBlob(Guid.NewGuid());
        var asset = GuidSql.ToBlob(Guid.NewGuid());
        connection.Execute(
            """
            INSERT INTO works (id, media_type, wikidata_qid, wikidata_match_locked, wikidata_match_source) VALUES (@work, 'Movies', @qid, @locked, 'user');
            INSERT INTO editions (id, work_id) VALUES (@edition, @work);
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root) VALUES (@asset, @edition, @hash, @path);
            """,
            new { work, edition, asset, qid, locked = locked ? 1 : 0, hash, path = $"/media/{hash[..12]}.mkv" },
            transaction);
    }

    private BackupRestoreResult Restore(Store source, Store target)
    {
        var export = RoundTrip(new PersonalStateBackupRepository(source.Database).Export(BackupScope.WholeLibrary));
        return new BackupRestoreRepository(target.Database).Import(export, "backup.zip", null, null, RestoredAt);
    }

    private static string Hash(char c) => new(c, 64);

    private static string Hash(int i) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("file-" + i))).ToLowerInvariant();

    private static BackupExport EmptyExport() =>
        new([], [], [], new BackupExportContents(BackupScope.WholeLibrary, 0, 0, 0, 0, 0, 0, 0, 0), []);

    private Store NewStore()
    {
        var store = new Store();
        _stores.Add(store);
        return store;
    }

    private static byte[] ArchiveBytes(BackupExport export)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            BackupArchiveFormat.Write(archive, export);
        }

        return stream.ToArray();
    }

    private static string ArchiveText(BackupExport export)
    {
        using var archive = new ZipArchive(new MemoryStream(ArchiveBytes(export)), ZipArchiveMode.Read);
        var text = new StringBuilder();
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            text.AppendLine(entry.FullName).AppendLine(reader.ReadToEnd());
        }

        return text.ToString();
    }

    private static string EntryText(BackupExport export, string name)
    {
        using var archive = new ZipArchive(new MemoryStream(ArchiveBytes(export)), ZipArchiveMode.Read);
        using var reader = new StreamReader(archive.GetEntry(name)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static BackupExport RoundTrip(BackupExport export)
    {
        using var archive = new ZipArchive(new MemoryStream(ArchiveBytes(export)), ZipArchiveMode.Read);
        return BackupArchiveFormat.Read(archive);
    }

    private static MemoryStream ArchiveWith(params (string Name, string Json)[] entries)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, json) in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(json);
            }
        }

        stream.Position = 0;
        return stream;
    }

    public void Dispose()
    {
        foreach (var store in _stores)
        {
            store.Dispose();
        }
    }

    /// <summary>A real temporary data store with the few rows a fix is read from.</summary>
    private sealed class Store : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"tuvima_show_fixes_{Guid.NewGuid():N}.db");

        public Store()
        {
            DapperConfiguration.Configure();
            Database = new DatabaseConnection(_path);
            Database.InitializeSchema();
            Database.RunStartupChecks();
        }

        public DatabaseConnection Database { get; }

        public void Run(string sql, object? parameters = null)
        {
            using var connection = Database.CreateConnection();
            connection.Execute(sql, parameters);
        }

        public long Scalar(string sql, object? parameters = null)
        {
            using var connection = Database.CreateConnection();
            return connection.ExecuteScalar<long>(sql, parameters);
        }

        public string Text(string sql)
        {
            using var connection = Database.CreateConnection();
            return connection.ExecuteScalar<string>(sql) ?? string.Empty;
        }

        public void AddVaultLibrary(string libraryId) =>
            Run(
                "INSERT INTO vault_libraries (library_id, lookup_source, adults_confirmed_at, created_at, updated_at) VALUES (@libraryId, 'none', @now, @now, @now)",
                new { libraryId, now = Stamp });

        public byte[] AddCollection(string name, string? qid)
        {
            var id = GuidSql.ToBlob(Guid.NewGuid());
            Run(
                "INSERT INTO collections (id, collection_type, display_name, wikidata_qid, media_type) VALUES (@id, 'Series', @name, @qid, 'Books')",
                new { id, name, qid });
            return id;
        }

        public byte[] AddWork(string mediaType, string? qid, string kind, byte[]? parent, int? ordinal, string? title = null)
        {
            var id = GuidSql.ToBlob(Guid.NewGuid());
            Run(
                "INSERT INTO works (id, media_type, wikidata_qid, work_kind, parent_work_id, ordinal) VALUES (@id, @mediaType, @qid, @kind, @parent, @ordinal)",
                new { id, mediaType, qid, kind, parent, ordinal });
            if (title is not null)
            {
                Run(
                    "INSERT INTO canonical_values (entity_id, key, value, last_scored_at) VALUES (@id, 'title', @title, @now)",
                    new { id, title, now = Stamp });
            }

            return id;
        }

        public (byte[] Edition, byte[] Asset) AddFile(byte[] work, string hash, string path, string? libraryId = null)
        {
            var edition = GuidSql.ToBlob(Guid.NewGuid());
            var asset = GuidSql.ToBlob(Guid.NewGuid());
            Run("INSERT INTO editions (id, work_id) VALUES (@edition, @work)", new { edition, work });
            Run(
                "INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, library_id) VALUES (@asset, @edition, @hash, @path, @libraryId)",
                new { asset, edition, hash, path, libraryId });
            return (edition, asset);
        }

        public (byte[] Work, byte[] Edition, byte[] Asset) AddMovie(
            string title,
            string? qid,
            string hash,
            bool matchLocked = false,
            string? matchSource = null,
            byte[]? seriesLockedTo = null,
            bool seriesLocked = false)
        {
            var work = AddWork("Movies", qid, "standalone", null, null, title);
            Run(
                "UPDATE works SET wikidata_match_locked = @locked, wikidata_match_source = @source, collection_id = @series, series_placement_locked = @seriesLocked WHERE id = @work",
                new { work, locked = matchLocked ? 1 : 0, source = matchSource, series = seriesLockedTo, seriesLocked = seriesLocked || seriesLockedTo is not null ? 1 : 0 });
            var (edition, asset) = AddFile(work, hash, $"/media/{hash[..8]}-{Guid.NewGuid():N}.mkv");
            return (work, edition, asset);
        }

        public void Dispose()
        {
            Database.Dispose();
            using (var pool = new SqliteConnection($"Data Source={_path}"))
            {
                SqliteConnection.ClearPool(pool);
            }

            // Best-effort cleanup of the temporary data store; a locked file must not fail the test run.
            try { File.Delete(_path); } catch (IOException) { }
        }
    }
}
