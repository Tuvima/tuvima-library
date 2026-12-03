using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Domain;
using MediaEngine.Storage.Backup;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.Tests.Backup;

/// <summary>
/// The kept fixes a backup holds (spec backup-and-restore D21, D22, WP7): a locked or rejected match, a locked Series placement, the
/// episodes a file covers and an edition moved to another title, each pinned to the exact file by its fingerprint and naming its
/// target by canonical id. Each test builds a real SQLite data store, exports it and reads or restores the result.
/// </summary>
public sealed class KeptFixesBackupTests : IDisposable
{
    private static readonly DateTimeOffset RestoredAt = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
    private const string Stamp = "2026-12-03T08:00:00Z";

    private const string ContentsJson =
        """{"kind":"settings-and-personal-state","scope":"library","configuration_tables":0,"configuration_rows":0,"personal_rows":0,"choice_rows":0,"titles":0,"titles_recognised_by_file_only":0,"profiles":0,"dropped_rows":0,"correction_rows":0,"portable_values_kept_machine_bound":0,"withheld_rows":0}""";

    private readonly List<Store> _stores = [];

    // ---------------------------------------------------------------------------------------------------------
    // What a backup keeps
    // ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void Export_HoldsOneOfEachFix_KeyedByFingerprintAndNamedByCanonicalId()
    {
        var store = NewStore();
        var seeded = SeedOneOfEachFix(store);

        var export = new PersonalStateBackupRepository(store.Database).Export(BackupScope.WholeLibrary);

        Assert.Equal(4, export.KeptFixes.Count);
        Assert.Equal(4, export.Contents.KeptFixRows);
        Assert.Equal(0, export.Contents.KeptFixesLeftOut);

        var match = Assert.Single(export.KeptFixes, fix => fix.Kind == KeptFixKind.Match);
        Assert.Equal(seeded.MatchHash, match.Fingerprint);
        Assert.True(match.Locked);
        Assert.Equal("User", match.MatchSource);
        Assert.Equal(["Q222", "Q333"], match.RejectedQids);
        Assert.Equal("Q111", Assert.IsType<KeptFixTarget>(match.Target).Ids["wikidata_qid"]);

        var series = Assert.Single(export.KeptFixes, fix => fix.Kind == KeptFixKind.SeriesPlacement);
        Assert.Equal(seeded.SeriesHash, series.Fingerprint);
        Assert.Equal("Q555", Assert.IsType<KeptFixTarget>(series.Target).Ids["wikidata_qid"]);

        var coverage = Assert.Single(export.KeptFixes, fix => fix.Kind == KeptFixKind.EpisodeCoverage);
        Assert.Equal(seeded.EpisodeHash, coverage.Fingerprint);
        Assert.Equal([1, 2], coverage.Covers.Select(cover => cover.Position));
        Assert.Equal([1, 2], coverage.Covers.Select(cover => cover.Episode.Ordinal));
        Assert.All(coverage.Covers, cover =>
        {
            // An episode is named by its show's id and its numbers, not by anything of the catalogue's own.
            Assert.Equal("Q900", cover.Episode.ParentIds["wikidata_qid"]);
            Assert.Equal(1, cover.Episode.ParentOrdinal);
        });
        Assert.Equal(0.0, coverage.Covers[0].StartSeconds);
        Assert.Equal(1500.5, coverage.Covers[1].EndSeconds);

        var moved = Assert.Single(export.KeptFixes, fix => fix.Kind == KeptFixKind.EditionMove);
        Assert.Equal(seeded.MovedHash, moved.Fingerprint);
        Assert.Equal("Q777", Assert.IsType<KeptFixTarget>(moved.Target).Ids["wikidata_qid"]);
    }

    [Fact]
    public void Export_HoldsNoOtherCatalogueRows_AndNothingButFixesAboutTheTitlesInTheRawBytes()
    {
        var store = NewStore();
        SeedOneOfEachFix(store);
        // A title with no fix at all, and details of every title, must not reach the file.
        store.AddMovie("UNTOUCHED-TITLE-MARKER-5512", qid: "Q8888", hash: Hash('9'), description: "DESCRIPTION-MARKER-7741", path: "/media/secret-folder/untouched.mkv");

        var export = new PersonalStateBackupRepository(store.Database).Export(BackupScope.WholeLibrary);
        var text = ArchiveText(export);

        Assert.Empty(export.Titles);
        Assert.Empty(export.Choices);
        Assert.Empty(export.Corrections);
        Assert.DoesNotContain(export.Tables, table => table.Kind == BackupDataKind.PersonalState && table.Rows.Count > 0);
        Assert.DoesNotContain("UNTOUCHED-TITLE-MARKER-5512", text);
        Assert.DoesNotContain("DESCRIPTION-MARKER-7741", text);
        Assert.DoesNotContain("secret-folder", text);
        Assert.DoesNotContain("Q8888", text);
        Assert.DoesNotContain(Hash('9'), text);
        Assert.DoesNotContain("TITLE-MARKER", text); // the titles of the fixed works are not written either

        // The fixes entry holds fingerprints, ids and numbers: no blob (a catalogue row id) and no title reference.
        var fixes = EntryText(export, BackupArchiveFormat.FixesEntry);
        Assert.DoesNotContain("b64", fixes);
        Assert.DoesNotContain("\"title\"", fixes);
        Assert.Equal(4, JsonDocument.Parse(fixes).RootElement.GetProperty("fixes").GetArrayLength());
    }

    [Fact]
    public void Export_LeavesAVaultFileOutOfTheBackupEntirely_NotEvenItsFingerprint()
    {
        var store = NewStore();
        store.AddVaultLibrary("vault-library");
        store.AddMovie("VAULT-TITLE-MARKER-3301", qid: "Q4242", hash: Hash('c'), libraryId: "vault-library", matchLocked: true, rejected: """["Q4243"]""");
        store.AddMovie("Ordinary film", qid: "Q4300", hash: Hash('d'), matchLocked: true);

        var export = new PersonalStateBackupRepository(store.Database).Export(BackupScope.WholeLibrary);
        var text = ArchiveText(export);

        var kept = Assert.Single(export.KeptFixes);
        Assert.Equal(Hash('d'), kept.Fingerprint);
        Assert.Equal(1, export.Contents.KeptFixesLeftOut);
        Assert.DoesNotContain("VAULT-TITLE-MARKER-3301", text);
        Assert.DoesNotContain("Q4242", text);
        Assert.DoesNotContain("Q4243", text);
        Assert.DoesNotContain(Hash('c'), text);
    }

    [Fact]
    public void Export_LeavesOutAFixWhoseTargetHasNoIdToNameItBy()
    {
        var store = NewStore();
        var series = store.AddCollection("Local series without any id", qid: null);
        store.AddMovie("Film in a local series", qid: null, hash: Hash('e'), seriesLockedTo: series);
        store.AddMovie("Film in no series", qid: null, hash: Hash('f'), seriesLockedTo: null, seriesLocked: true);

        var export = new PersonalStateBackupRepository(store.Database).Export(BackupScope.WholeLibrary);

        // "Not in a Series" has no target to name and is kept; a Series with no id cannot be named without a row id and is counted.
        var kept = Assert.Single(export.KeptFixes);
        Assert.Equal(Hash('f'), kept.Fingerprint);
        Assert.Equal(KeptFixKind.SeriesPlacement, kept.Kind);
        Assert.Null(kept.Target);
        Assert.Equal(1, export.Contents.KeptFixesLeftOut);
    }

    [Fact]
    public void Export_KeepsOnlyTheLatestMoveOfAFile_AndOnlyWhileItIsStillThere()
    {
        var store = NewStore();
        var first = store.AddMovie("First home", qid: "Q10", hash: Hash('1'));
        var second = store.AddMovie("Second home", qid: "Q20", hash: Hash('2'));
        var stale = store.AddMovie("Moved and changed again", qid: "Q30", hash: Hash('3'));
        var elsewhere = store.AddMovie("Elsewhere", qid: "Q40", hash: Hash('4'));

        // File 1 was moved twice and the latest record says "Second home", but the file now sits under "First home": the latest move is the
        // one that counts, and it is no longer true, so nothing is kept (an older record that happens to match must not come back).
        store.MoveEdition(first.Asset, first.Edition, second.Work, first.Work, "2026-12-01T10:00:00Z", "move-a");
        store.MoveEdition(first.Asset, first.Edition, first.Work, second.Work, "2026-12-02T10:00:00Z", "move-b");
        store.MoveEditionRecordOnly(first.Asset, first.Work, second.Work, "2026-12-03T10:00:00Z", "move-c");
        // File 3 was moved, but something else has since put it elsewhere.
        store.MoveEdition(stale.Asset, stale.Edition, second.Work, stale.Work, "2026-12-01T10:00:00Z", "move-d");
        store.Run("UPDATE editions SET work_id = @work WHERE id = @edition", new { work = elsewhere.Work, edition = stale.Edition });

        var export = new PersonalStateBackupRepository(store.Database).Export(BackupScope.WholeLibrary);

        Assert.Empty(export.KeptFixes);
    }

    [Fact]
    public void Export_OfAProfile_HoldsNoFixes()
    {
        var store = NewStore();
        SeedOneOfEachFix(store);
        var profile = store.AddProfile("Maya");

        var export = new PersonalStateBackupRepository(store.Database).Export(BackupScope.ForProfile(profile));

        Assert.Empty(export.KeptFixes);
        Assert.False(ArchiveHasEntry(export, BackupArchiveFormat.FixesEntry));
    }

    [Fact]
    public void Export_AThousandFixesAddUnderThreeHundredKilobytes()
    {
        var store = NewStore();
        using (var connection = store.Database.CreateConnection())
        using (var transaction = connection.BeginTransaction())
        {
            for (var i = 0; i < 1000; i++)
            {
                var work = GuidSql.ToBlob(Guid.NewGuid());
                var edition = GuidSql.ToBlob(Guid.NewGuid());
                var asset = GuidSql.ToBlob(Guid.NewGuid());
                connection.Execute(
                    """
                    INSERT INTO works (id, media_type, wikidata_qid, wikidata_match_locked, wikidata_match_source, wikidata_rejected_qids_json)
                    VALUES (@work, 'Movies', @qid, 1, 'User', @rejected);
                    INSERT INTO editions (id, work_id) VALUES (@edition, @work);
                    INSERT INTO media_assets (id, edition_id, content_hash, file_path_root) VALUES (@asset, @edition, @hash, @path);
                    """,
                    new
                    {
                        work,
                        edition,
                        asset,
                        qid = "Q" + (1000000 + i * 7),
                        rejected = $"[\"Q{5000000 + i}\",\"Q{6000000 + i}\"]",
                        hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("file-" + i))).ToLowerInvariant(),
                        path = $"/media/film-{i}.mkv",
                    },
                    transaction);
            }

            transaction.Commit();
        }

        var export = new PersonalStateBackupRepository(store.Database).Export(BackupScope.WholeLibrary);
        Assert.Equal(1000, export.KeptFixes.Count);

        var withFixes = ArchiveBytes(export).Length;
        var withoutFixes = ArchiveBytes(export with { KeptFixes = [] }).Length;
        Assert.True(withFixes - withoutFixes < 300 * 1024, $"1,000 fixes added {withFixes - withoutFixes} bytes to the backup.");
        Assert.True(EntryText(export, BackupArchiveFormat.FixesEntry).Length < 300 * 1024, "The fixes are over 300 KB even before the archive compresses them.");
    }

    [Fact]
    public void Archive_AThousandEpisodeCoverageFixesWithRichIdsAddUnderThreeHundredKilobytes()
    {
        var fixes = Enumerable.Range(0, 1000).Select(i => KeptFix.ForEpisodeCoverage(
            Hash(i),
            [
                new KeptFixCoverage(Episode(i / 20, 1, i % 20 * 2 + 1), 1, 0, 1400.25),
                new KeptFixCoverage(Episode(i / 20, 1, i % 20 * 2 + 2), 2, 1400.25, 2800.5),
            ])).ToList();
        var export = EmptyExport() with { KeptFixes = fixes };

        var growth = ArchiveBytes(export).Length - ArchiveBytes(EmptyExport()).Length;

        Assert.True(growth < 300 * 1024, $"1,000 coverage fixes added {growth} bytes to the backup.");
    }

    // ---------------------------------------------------------------------------------------------------------
    // The archive entry
    // ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void Archive_RoundTripsEveryKindOfFixExactly()
    {
        var store = NewStore();
        SeedOneOfEachFix(store);
        var export = new PersonalStateBackupRepository(store.Database).Export(BackupScope.WholeLibrary);

        var read = RoundTrip(export);

        Assert.Equal(
            export.KeptFixes.Select(KeptFixJson.ToJson).OrderBy(json => json, StringComparer.Ordinal),
            read.KeptFixes.Select(KeptFixJson.ToJson).OrderBy(json => json, StringComparer.Ordinal));
        Assert.Equal(4, read.Contents.KeptFixRows);
    }

    [Fact]
    public void Archive_WritesTheWikidataIdBeforeAnyOtherId()
    {
        var target = new KeptFixTarget(
            new Dictionary<string, string> { ["imdb_id"] = "tt1160419", ["wikidata_qid"] = "Q1", ["tmdb_id"] = "438631" },
            new Dictionary<string, string>(),
            null,
            null);

        var json = KeptFixJson.ToJson(KeptFix.ForEditionMove(Hash('a'), target));

        Assert.True(json.IndexOf("wikidata_qid", StringComparison.Ordinal) < json.IndexOf("imdb_id", StringComparison.Ordinal));
        Assert.True(json.IndexOf("imdb_id", StringComparison.Ordinal) < json.IndexOf("tmdb_id", StringComparison.Ordinal));
    }

    [Fact]
    public void Read_ABackupWithoutAFixesEntry_HoldsNoFixes()
    {
        using var stream = ArchiveWith(("data/contents.json", ContentsJson), ("data/titles.json", """{"titles":[]}"""));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

        Assert.Empty(BackupArchiveFormat.Read(archive).KeptFixes);
    }

    [Fact]
    public void Read_AnEmptyFixesEntry_HoldsNoFixes()
    {
        using var stream = ArchiveWith(("data/contents.json", ContentsJson), ("data/titles.json", """{"titles":[]}"""), ("data/fixes.json", """{"fixes":[]}"""));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

        Assert.Empty(BackupArchiveFormat.Read(archive).KeptFixes);
    }

    [Theory]
    [InlineData("""{"fixes":[{"fingerprint":"abc","kind":"match","target":{}}]}""")] // not a fingerprint
    [InlineData("""{"fixes":[{"fingerprint":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","kind":"match","target":{}}]}""")] // upper case
    [InlineData("""{"fixes":[{"fingerprint":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","kind":"delete_everything","target":{}}]}""")] // unknown kind
    [InlineData("""{"fixes":[{"fingerprint":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","kind":"match","target":{"ids":{"Wikidata QID":"Q1"}}}]}""")] // id type is not a plain name
    [InlineData("""{"fixes":[{"fingerprint":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","kind":"match","target":{},"rejected_qids":["Q1; DROP TABLE works"]}]}""")] // not a Wikidata id
    [InlineData("""{"fixes":[{"fingerprint":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","kind":"episode_coverage"}]}""")] // coverage with no episodes
    [InlineData("""{"fixes":[{"fingerprint":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","kind":"episode_coverage","covers":[{"episode":{"ids":{"wikidata_qid":"Q1"}},"position":0}]}]}""")] // position starts at 1
    [InlineData("""{"fixes":[{"fingerprint":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","kind":"edition_move","target":{}}]}""")] // a move with no target to name
    [InlineData("""{"fixes":[{"fingerprint":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","kind":"match","target":{}},{"fingerprint":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","kind":"match","target":{}}]}""")] // second is short
    [InlineData("""{"fixes":[{"fingerprint":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","kind":"match","target":{}},{"fingerprint":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","kind":"match","target":{}}]}""")] // the same file and kind twice
    [InlineData("""[]""")] // not an object
    public void Read_AFixesEntryThatIsNotWellFormed_IsRefused(string fixesJson)
    {
        using var stream = ArchiveWith(("data/contents.json", ContentsJson), ("data/titles.json", """{"titles":[]}"""), ("data/fixes.json", fixesJson));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

        Assert.Throws<InvalidDataException>(() => BackupArchiveFormat.Read(archive));
    }

    [Fact]
    public void Read_AKeptFixesTableFile_IsRefused_BecauseFixesHaveTheirOwnEntry()
    {
        foreach (var folder in new[] { "data/configuration/", "data/personal/", "data/choices/", "data/corrections/" })
        {
            using var stream = ArchiveWith(
                ("data/contents.json", ContentsJson),
                ("data/titles.json", """{"titles":[]}"""),
                (folder + "kept_fixes.json", """{"table":"kept_fixes","kind":"configuration","columns":["fingerprint","kind","fix_json","kept_at"],"rows":[]}"""));
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

            Assert.Throws<InvalidDataException>(() => BackupArchiveFormat.Read(archive));
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // Restoring and looking a fix up
    // ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Import_StoresEveryFixAgainstItsFingerprint_AndALookupFindsThem()
    {
        var source = NewStore();
        var target = NewStore();
        var seeded = SeedOneOfEachFix(source);
        var export = RoundTrip(new PersonalStateBackupRepository(source.Database).Export(BackupScope.WholeLibrary));

        var result = new BackupRestoreRepository(target.Database).Import(export, "backup.zip", null, null, RestoredAt);

        Assert.Equal(4, result.KeptFixesStored);
        Assert.Equal(4, target.Scalar("SELECT COUNT(*) FROM kept_fixes"));
        var repository = new KeptFixRepository(target.Database);

        var matches = await repository.FindByFingerprintAsync(seeded.MatchHash);
        var match = Assert.Single(matches);
        Assert.Equal(KeptFixKind.Match, match.Kind);
        Assert.True(match.Locked);
        Assert.Equal(["Q222", "Q333"], match.RejectedQids);
        Assert.Equal("Q111", match.Target!.Ids["wikidata_qid"]);

        var coverage = Assert.Single(await repository.FindByFingerprintAsync(seeded.EpisodeHash));
        Assert.Equal(2, coverage.Covers.Count);
        Assert.Equal("Q900", coverage.Covers[1].Episode.ParentIds["wikidata_qid"]);
        Assert.Equal(KeptFixKind.SeriesPlacement, Assert.Single(await repository.FindByFingerprintAsync(seeded.SeriesHash)).Kind);
        Assert.Equal(KeptFixKind.EditionMove, Assert.Single(await repository.FindByFingerprintAsync(seeded.MovedHash)).Kind);
    }

    [Fact]
    public async Task Lookup_OfAFileThatChanged_FindsNoFix()
    {
        var source = NewStore();
        var target = NewStore();
        var seeded = SeedOneOfEachFix(source);
        new BackupRestoreRepository(target.Database).Import(
            new PersonalStateBackupRepository(source.Database).Export(BackupScope.WholeLibrary), "backup.zip", null, null, RestoredAt);
        var repository = new KeptFixRepository(target.Database);

        Assert.Empty(await repository.FindByFingerprintAsync(Hash('0'))); // a different file
        Assert.Empty(await repository.FindByFingerprintAsync("not a fingerprint"));
        Assert.Single(await repository.FindByFingerprintAsync(seeded.MatchHash.ToUpperInvariant())); // the same file, however the hash is written
    }

    [Fact]
    public void Import_AFixForTheSameFileAndKind_ReplacesTheOneAlreadyKept()
    {
        var source = NewStore();
        var target = NewStore();
        source.AddMovie("Film", qid: "Q1", hash: Hash('a'), matchLocked: true);
        var repository = new BackupRestoreRepository(target.Database);
        repository.Import(new PersonalStateBackupRepository(source.Database).Export(BackupScope.WholeLibrary), "first.zip", null, null, RestoredAt);
        source.Run("UPDATE works SET wikidata_qid = 'Q2'");

        repository.Import(new PersonalStateBackupRepository(source.Database).Export(BackupScope.WholeLibrary), "second.zip", null, null, RestoredAt.AddHours(1));

        Assert.Equal(1, target.Scalar("SELECT COUNT(*) FROM kept_fixes"));
        Assert.Contains("Q2", target.Text("SELECT fix_json FROM kept_fixes"));
    }

    [Fact]
    public void Export_CarriesOnTheFixesOfFilesThatHaveNotReturned_AndNotOnesWhoseFileIsBack()
    {
        var source = NewStore();
        var target = NewStore();
        SeedOneOfEachFix(source);
        new BackupRestoreRepository(target.Database).Import(
            new PersonalStateBackupRepository(source.Database).Export(BackupScope.WholeLibrary), "backup.zip", null, null, RestoredAt);

        // Nothing has returned: a backup taken now still holds every fix.
        var waiting = new PersonalStateBackupRepository(target.Database).Export(BackupScope.WholeLibrary);
        Assert.Equal(4, waiting.KeptFixes.Count);

        // One file is back in the Library without its fix: the catalogue is the truth for it, so a stale kept row is not written again.
        target.AddMovie("Back again", qid: "Q111", hash: Hash('a'), matchLocked: false);
        var afterReturn = new PersonalStateBackupRepository(target.Database).Export(BackupScope.WholeLibrary);
        Assert.Equal(3, afterReturn.KeptFixes.Count);
        Assert.DoesNotContain(afterReturn.KeptFixes, fix => fix.Fingerprint == Hash('a'));
    }

    [Fact]
    public async Task DeferredFixes_AreListedWithTheOneTriedLongestAgoFirst_SoNoFixIsStarved()
    {
        var source = NewStore();
        var target = NewStore();
        var seeded = SeedOneOfEachFix(source);
        new BackupRestoreRepository(target.Database).Import(
            new PersonalStateBackupRepository(source.Database).Export(BackupScope.WholeLibrary), "backup.zip", null, null, RestoredAt);
        target.AddMovie("Match", qid: null, hash: seeded.MatchHash);
        target.AddMovie("Series", qid: null, hash: seeded.SeriesHash);
        var repository = new KeptFixRepository(target.Database);
        await repository.MarkDeferredAsync(seeded.MatchHash, KeptFixKind.Match);
        await repository.MarkDeferredAsync(seeded.SeriesHash, KeptFixKind.SeriesPlacement);
        Assert.Equal([KeptFixKind.Match, KeptFixKind.SeriesPlacement], (await repository.ListDeferredAsync()).Select(d => d.Fix.Kind).ToArray());

        await repository.NoteTryAsync(seeded.MatchHash, KeptFixKind.Match, settled: false); // tried: it goes to the back of the line

        Assert.Equal([KeptFixKind.SeriesPlacement, KeptFixKind.Match], (await repository.ListDeferredAsync()).Select(d => d.Fix.Kind).ToArray());
        Assert.Equal(0, await repository.NoteTryAsync(seeded.MatchHash, KeptFixKind.Match, settled: false));
        Assert.Equal(1, await repository.NoteTryAsync(seeded.MatchHash, KeptFixKind.Match, settled: true));
    }

    [Fact]
    public async Task IdentitySettled_IsFalseUntilTheFileHasAJobAndEveryJobAnywhereHasFinished()
    {
        var store = NewStore();
        var file = store.AddMovie("Film", qid: null, hash: Hash('a'));
        var other = store.AddMovie("Other", qid: null, hash: Hash('b'));
        var asset = GuidSql.FromDb(file.Asset);
        var repository = new KeptFixRepository(store.Database);
        var justNow = DateTimeOffset.UtcNow;

        Assert.False(await repository.IsFileIdentitySettledAsync(asset, justNow)); // no job yet: it is about to be created
        Assert.True(await repository.IsFileIdentitySettledAsync(asset, justNow.AddMinutes(-11))); // a file that never got one is let go

        store.Run("INSERT INTO identity_jobs (id, entity_id, entity_type, media_type, state) VALUES (@id, @asset, 'MediaAsset', 'Movies', 'Hydrating')", new { id = GuidSql.ToBlob(Guid.NewGuid()), asset = file.Asset });
        Assert.False(await repository.IsFileIdentitySettledAsync(asset, justNow));
        store.Run("UPDATE identity_jobs SET state = 'Ready' WHERE entity_id = @asset", new { asset = file.Asset });
        Assert.True(await repository.IsFileIdentitySettledAsync(asset, justNow));
        Assert.True(await repository.IsLibraryIdentitySettledAsync());

        // Another file's job still running: this file is settled, but the Library is not (what a fix names may come from that file's hydration).
        store.Run("INSERT INTO identity_jobs (id, entity_id, entity_type, media_type, state) VALUES (@id, @asset, 'MediaAsset', 'Movies', 'Queued')", new { id = GuidSql.ToBlob(Guid.NewGuid()), asset = other.Asset });
        Assert.True(await repository.IsFileIdentitySettledAsync(asset, justNow));
        Assert.False(await repository.IsLibraryIdentitySettledAsync());
    }

    // ---------------------------------------------------------------------------------------------------------
    // Seeds and helpers
    // ---------------------------------------------------------------------------------------------------------

    private sealed record Seeded(string MatchHash, string SeriesHash, string EpisodeHash, string MovedHash);

    /// <summary>A library with one fix of each kind.</summary>
    private static Seeded SeedOneOfEachFix(Store store)
    {
        store.AddMovie("MATCH-TITLE-MARKER", qid: "Q111", hash: Hash('a'), matchLocked: true, matchSource: "User", rejected: """["Q222","Q333","Q222"]""");

        var series = store.AddCollection("SERIES-TITLE-MARKER", qid: "Q555");
        store.AddMovie("PLACED-TITLE-MARKER", qid: "Q556", hash: Hash('b'), seriesLockedTo: series, seriesLocked: true);

        var show = store.AddWork("TV", qid: "Q900", kind: "parent", parent: null, ordinal: null);
        var season = store.AddWork("TV", qid: null, kind: "parent", parent: show, ordinal: 1);
        var episodeOne = store.AddWork("TV", qid: null, kind: "child", parent: season, ordinal: 1);
        var episodeTwo = store.AddWork("TV", qid: null, kind: "child", parent: season, ordinal: 2);
        var file = store.AddFile(episodeOne, Hash('c'), "/media/tv/EPISODE-PATH-MARKER.mkv");
        store.Run(
            """
            INSERT INTO media_asset_coverage (asset_id, work_id, position, start_seconds, end_seconds, source) VALUES (@asset, @one, 1, 0.0, 1400.25, 'manual');
            INSERT INTO media_asset_coverage (asset_id, work_id, position, start_seconds, end_seconds, source) VALUES (@asset, @two, 2, 1400.25, 1500.5, 'filename');
            """,
            new { asset = file.Asset, one = episodeOne, two = episodeTwo });

        var home = store.AddMovie("HOME-TITLE-MARKER", qid: "Q777", hash: Hash('e'));
        var moved = store.AddMovie("MOVED-TITLE-MARKER", qid: "Q778", hash: Hash('d'));
        store.MoveEdition(moved.Asset, moved.Edition, home.Work, moved.Work, "2026-12-02T10:00:00Z", "move-1");

        return new Seeded(Hash('a'), Hash('b'), Hash('c'), Hash('d'));
    }

    private static KeptFixTarget Episode(int show, int season, int number) =>
        new(
            new Dictionary<string, string> { ["wikidata_qid"] = "Q" + (7000000 + (show * 40) + number) },
            new Dictionary<string, string>
            {
                ["wikidata_qid"] = "Q" + (1000000 + show),
                ["imdb_id"] = "tt" + (1000000 + show),
                ["tmdb_id"] = (10000 + show).ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["tvdb_id"] = (300000 + show).ToString(System.Globalization.CultureInfo.InvariantCulture),
            },
            season,
            number);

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

    private static bool ArchiveHasEntry(BackupExport export, string name)
    {
        using var archive = new ZipArchive(new MemoryStream(ArchiveBytes(export)), ZipArchiveMode.Read);
        return archive.GetEntry(name) is not null;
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
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"tuvima_kept_fixes_{Guid.NewGuid():N}.db");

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

        public long Scalar(string sql)
        {
            using var connection = Database.CreateConnection();
            return connection.ExecuteScalar<long>(sql);
        }

        public string Text(string sql)
        {
            using var connection = Database.CreateConnection();
            return connection.ExecuteScalar<string>(sql) ?? string.Empty;
        }

        public Guid AddProfile(string name)
        {
            var id = Guid.NewGuid();
            Run("INSERT INTO profiles (id, display_name, created_at) VALUES (@id, @name, @now)", new { id = GuidSql.ToBlob(id), name, now = Stamp });
            return id;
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

        /// <summary>One edition and one original file under a work.</summary>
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
            string? description = null,
            string? path = null,
            string? libraryId = null,
            bool matchLocked = false,
            string? matchSource = null,
            string? rejected = null,
            byte[]? seriesLockedTo = null,
            bool seriesLocked = false)
        {
            var work = AddWork("Movies", qid, "standalone", null, null, title);
            Run(
                "UPDATE works SET wikidata_match_locked = @locked, wikidata_match_source = @source, wikidata_rejected_qids_json = @rejected, collection_id = @series, series_placement_locked = @seriesLocked WHERE id = @work",
                new { work, locked = matchLocked ? 1 : 0, source = matchSource, rejected, series = seriesLockedTo, seriesLocked = seriesLocked || seriesLockedTo is not null ? 1 : 0 });
            if (description is not null)
            {
                Run(
                    "INSERT INTO canonical_values (entity_id, key, value, last_scored_at) VALUES (@work, 'description', @description, @now)",
                    new { work, description, now = Stamp });
            }

            var (edition, asset) = AddFile(work, hash, path ?? $"/media/{hash[..8]}.mkv", libraryId);
            return (work, edition, asset);
        }

        /// <summary>The editor moved an edition: the edition now sits under <paramref name="target"/> and the save record says so.</summary>
        public void MoveEdition(byte[] asset, byte[] edition, byte[] target, byte[] source, string committedAt, string token)
        {
            Run("UPDATE editions SET work_id = @target WHERE id = @edition", new { target, edition });
            MoveEditionRecordOnly(asset, source, target, committedAt, token);
        }

        /// <summary>Only the editor's save record of a move (the edition is not changed).</summary>
        public void MoveEditionRecordOnly(byte[] asset, byte[] source, byte[] target, string committedAt, string token)
        {
            Run(
                """
                INSERT INTO media_editor_commits (operation_token, request_hash, asset_id, source_work_id, target_work_id, target_tvdb_episode_id, committed_at)
                VALUES (@token, @token, @asset, @source, @target, 'none', @committedAt);
                INSERT INTO media_editor_commit_items (operation_token, asset_id, source_edition_id, source_work_id, target_work_id, source_season_work_id, target_season_work_id)
                VALUES (@token, @asset, @asset, @source, @target, @source, @target);
                """,
                new { token, asset, source, target, committedAt });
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
