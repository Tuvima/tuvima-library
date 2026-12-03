using Dapper;
using MediaEngine.Domain.Constants;
using MediaEngine.Ingestion.Pipeline;
using MediaEngine.Ingestion.Tests.Helpers;
using MediaEngine.Storage;
using MediaEngine.Storage.Backup;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Ingestion.Tests;

/// <summary>
/// The kept fixes of a restored backup put back at identification (spec backup-and-restore D22, D23, WP8). Each test builds a real
/// library holding the fixes, backs it up, restores the backup onto an empty library and then identifies a new file the way the pipeline does:
/// the file's work already exists (a first guess from its name), and the fixes are applied to it by the file's fingerprint.
/// </summary>
public sealed class KeptFixApplierTests : IDisposable
{
    private static readonly DateTimeOffset RestoredAt = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
    private readonly List<TestDatabaseFactory> _databases = [];

    [Fact]
    public async Task ALockedMatch_ReturnsToTheSameTitle_EvenWhenTheFirstGuessWouldDiffer()
    {
        var source = NewLibrary();
        source.AddMovie("Dune", qid: "Q111", hash: Hash('a'), matchLocked: true, matchSource: "user");
        var target = RestoreOntoEmptyLibrary(source);
        // The name of the file points at another film: this is the guess the pipeline would have made on its own.
        var guess = target.AddMovie("Dune Part Two", qid: "Q999", hash: Hash('a'));

        var applier = target.Applier();
        var outcome = await applier.ApplyAsync(Id(guess.Asset), Hash('a'), CancellationToken.None);

        Assert.True(outcome.SkipRetailStage);
        Assert.Equal(1, outcome.Applied);
        var work = target.Row("SELECT wikidata_qid AS Qid, wikidata_match_locked AS Locked, wikidata_match_source AS Source, wikidata_status AS Status FROM works WHERE id = @work", new { work = guess.Work });
        Assert.Equal("Q111", (string)work.Qid);
        Assert.Equal(1L, (long)work.Locked);
        Assert.Equal(WorkWikidataMatchSource.User, (string)work.Source);
        Assert.Equal(WorkWikidataStatus.UserConfirmed, (string)work.Status);
        Assert.Contains(applier.Log.Messages, line => line.Contains("Kept fix applied") && line.Contains("Match"));
    }

    [Fact]
    public async Task ALockedMatch_IsAPersonsLink_SoTheWikidataBridgeKeepsItAndLooksNothingUp()
    {
        var source = NewLibrary();
        source.AddMovie("Dune", qid: "Q111", hash: Hash('a'), matchLocked: true, matchSource: "user");
        var target = RestoreOntoEmptyLibrary(source);
        var guess = target.AddMovie("Dune Part Two", qid: null, hash: Hash('a'));

        await target.Applier().ApplyAsync(Id(guess.Asset), Hash('a'), CancellationToken.None);

        // The bridge reads exactly this state and treats a locked, non-automatic QID as the person's link (BridgeIdentityDecisions).
        var state = await new ItemCanonicalRepository(target.Connection, Microsoft.Extensions.Logging.Abstractions.NullLogger<ItemCanonicalRepository>.Instance)
            .LoadWorkWikidataStateAsync(Id(guess.Work));
        Assert.NotNull(state);
        Assert.Equal("Q111", state.Qid);
        Assert.False(WorkWikidataStatus.IsAutomationOwned(state.Status, state.Source, state.Locked));
    }

    [Fact]
    public async Task ARejectedMatch_IsNotOfferedAgain_AndTheGuessIsLeftToThePipeline()
    {
        var source = NewLibrary();
        source.AddMovie("Dune", qid: "Q111", hash: Hash('a'), matchLocked: false, rejected: """["Q222","Q333"]""");
        var target = RestoreOntoEmptyLibrary(source);
        var guess = target.AddMovie("Dune", qid: null, hash: Hash('a'));

        var outcome = await target.Applier().ApplyAsync(Id(guess.Asset), Hash('a'), CancellationToken.None);

        Assert.False(outcome.SkipRetailStage);
        var state = await new ItemCanonicalRepository(target.Connection, Microsoft.Extensions.Logging.Abstractions.NullLogger<ItemCanonicalRepository>.Instance)
            .LoadWorkWikidataStateAsync(Id(guess.Work));
        Assert.NotNull(state);
        Assert.Null(state.Qid); // only the rejected ids went back
        Assert.False(state.Locked);
        Assert.Equal(["Q222", "Q333"], System.Text.Json.JsonSerializer.Deserialize<List<string>>(state.RejectedQidsJson!));
    }

    [Fact]
    public async Task ALockedSeriesPlacement_ReturnsToTheSameSeries()
    {
        var source = NewLibrary();
        var series = source.AddCollection("Dune Novels", qid: "Q555", type: "ContentGroup");
        source.AddMovie("Dune", qid: "Q111", hash: Hash('b'), seriesLockedTo: series);
        var target = RestoreOntoEmptyLibrary(source);
        var shelf = target.AddCollection("Dune Novels", qid: "Q555", type: "ContentGroup");
        var guess = target.AddMovie("Dune", qid: "Q111", hash: Hash('b'));

        var outcome = await target.Applier().ApplyAsync(Id(guess.Asset), Hash('b'), CancellationToken.None);

        Assert.Equal(1, outcome.Applied);
        var work = target.Row("SELECT collection_id AS Shelf, series_placement_locked AS Locked FROM works WHERE id = @work", new { work = guess.Work });
        Assert.Equal(Id(shelf), GuidSql.FromDb((byte[])work.Shelf));
        Assert.Equal(1L, (long)work.Locked);
        Assert.Equal(1, target.Scalar("SELECT COUNT(*) FROM collection_items WHERE work_id = @work AND collection_id = @shelf", new { work = guess.Work, shelf }));
    }

    [Fact]
    public async Task ALockedChoiceOfNoSeries_ReturnsAsTheLockedChoice()
    {
        var source = NewLibrary();
        source.AddMovie("Dune", qid: "Q111", hash: Hash('b'), seriesLocked: true);
        var target = RestoreOntoEmptyLibrary(source);
        var shelf = target.AddCollection("Dune Novels", qid: "Q555", type: "ContentGroup");
        var guess = target.AddMovie("Dune", qid: "Q111", hash: Hash('b'), seriesLockedTo: shelf, seriesLocked: false);

        await target.Applier().ApplyAsync(Id(guess.Asset), Hash('b'), CancellationToken.None);

        var work = target.Row("SELECT collection_id AS Shelf, series_placement_locked AS Locked FROM works WHERE id = @work", new { work = guess.Work });
        Assert.Null((object?)work.Shelf);
        Assert.Equal(1L, (long)work.Locked);
    }

    [Fact]
    public async Task TheEpisodesAFileCovers_ReturnWithTheirPlaceInTheFile_AsSetByHand()
    {
        var source = NewLibrary();
        var sourceShow = source.AddWork("TV", "Q900", "parent", null, null);
        var sourceSeason = source.AddWork("TV", null, "parent", sourceShow, 1);
        var sourceOne = source.AddWork("TV", null, "child", sourceSeason, 1);
        var sourceTwo = source.AddWork("TV", null, "child", sourceSeason, 2);
        var sourceFile = source.AddFile(sourceOne, Hash('c'), "/tv/combined.mkv");
        source.Run("INSERT INTO media_asset_coverage (asset_id, work_id, position, start_seconds, end_seconds, source) VALUES (@a, @w, 1, 0.0, 1400.25, 'manual')", new { a = sourceFile.Asset, w = sourceOne });
        source.Run("INSERT INTO media_asset_coverage (asset_id, work_id, position, start_seconds, end_seconds, source) VALUES (@a, @w, 2, 1400.25, 1500.5, 'manual')", new { a = sourceFile.Asset, w = sourceTwo });
        var target = RestoreOntoEmptyLibrary(source);
        var show = target.AddWork("TV", "Q900", "parent", null, null);
        var season = target.AddWork("TV", null, "parent", show, 1);
        var one = target.AddWork("TV", null, "child", season, 1);
        var two = target.AddWork("TV", null, "child", season, 2);
        var file = target.AddFile(one, Hash('c'), "/tv/combined.mkv");

        var outcome = await target.Applier().ApplyAsync(Id(file.Asset), Hash('c'), CancellationToken.None);

        Assert.Equal(1, outcome.Applied);
        var rows = target.Rows("SELECT work_id AS Work, position AS Position, start_seconds AS Start, end_seconds AS [End], source AS Source FROM media_asset_coverage WHERE asset_id = @a ORDER BY position", new { a = file.Asset });
        Assert.Equal(2, rows.Count);
        Assert.Equal(Id(one), GuidSql.FromDb((byte[])rows[0].Work));
        Assert.Equal(Id(two), GuidSql.FromDb((byte[])rows[1].Work));
        Assert.Equal(1500.5, (double)rows[1].End);
        Assert.All(rows, row => Assert.Equal("manual", (string)row.Source));
    }

    [Fact]
    public async Task AMovedEdition_ReturnsToTheTitleItWasMovedTo_AndStaysKeptForTheNextBackup()
    {
        var source = NewLibrary();
        var home = source.AddMovie("Home", qid: "Q777", hash: Hash('e'));
        var moved = source.AddMovie("Moved", qid: "Q778", hash: Hash('d'));
        source.Run("UPDATE editions SET work_id = @home WHERE id = @edition", new { home = home.Work, edition = moved.Edition });
        source.Run(
            """
            INSERT INTO media_editor_commits (operation_token, request_hash, asset_id, source_work_id, target_work_id, target_tvdb_episode_id, committed_at) VALUES ('m1', 'm1', @asset, @sourceWork, @home, 'none', '2026-12-02T10:00:00Z');
            INSERT INTO media_editor_commit_items (operation_token, asset_id, source_edition_id, source_work_id, target_work_id, source_season_work_id, target_season_work_id) VALUES ('m1', @asset, @edition, @sourceWork, @home, @sourceWork, @home);
            """,
            new { asset = moved.Asset, sourceWork = moved.Work, home = home.Work, edition = moved.Edition });
        var target = RestoreOntoEmptyLibrary(source);
        var destination = target.AddMovie("Home", qid: "Q777", hash: Hash('e'));
        var guess = target.AddMovie("Moved", qid: null, hash: Hash('d'));

        var outcome = await target.Applier().ApplyAsync(Id(guess.Asset), Hash('d'), CancellationToken.None);

        Assert.Equal(1, outcome.Applied);
        Assert.Equal(1, target.Scalar("SELECT COUNT(*) FROM editions WHERE id = @edition AND work_id = @work", new { edition = guess.Edition, work = destination.Work }));

        // The next backup still holds the move, read from the receipt the move left, though the fix has been consumed.
        var export = new PersonalStateBackupRepository(target.Connection).Export(BackupScope.WholeLibrary);
        var kept = Assert.Single(export.KeptFixes, fix => fix.Kind == KeptFixKind.EditionMove);
        Assert.Equal(Hash('d'), kept.Fingerprint);
        Assert.Equal("Q777", kept.Target!.Ids["wikidata_qid"]);
    }

    [Fact]
    public async Task AChangedFile_FindsNoFix_IsGuessedFreshAndIsCountedAsWaiting()
    {
        var source = NewLibrary();
        source.AddMovie("Dune", qid: "Q111", hash: Hash('a'), matchLocked: true, matchSource: "user");
        var target = RestoreOntoEmptyLibrary(source);
        // The same film, re-encoded: a different fingerprint.
        var reencoded = target.AddMovie("Dune", qid: "Q999", hash: Hash('f'));

        var outcome = await target.Applier().ApplyAsync(Id(reencoded.Asset), Hash('f'), CancellationToken.None);

        Assert.Equal(KeptFixOutcome.None, outcome);
        Assert.Equal("Q999", target.Text("SELECT wikidata_qid FROM works WHERE id = @work", new { work = reencoded.Work }));
        var counts = await new KeptFixRepository(target.Connection).GetCountsAsync();
        Assert.Equal(new KeptFixCounts(0, 0, 1), counts); // the original file never came back: its fix is still waiting
    }

    [Fact]
    public async Task AFixWhoseTargetNoLongerExists_IsNotApplied_AndTheFileGoesToNeedsReviewWithOnePlainLine()
    {
        var source = NewLibrary();
        var series = source.AddCollection("Gone Series", qid: "Q555", type: "ContentGroup");
        source.AddMovie("Dune", qid: "Q111", hash: Hash('b'), seriesLockedTo: series);
        var target = RestoreOntoEmptyLibrary(source); // no Series with that id exists here
        var guess = target.AddMovie("Dune", qid: "Q111", hash: Hash('b'));

        var applier = target.Applier();
        var outcome = await applier.ApplyAsync(Id(guess.Asset), Hash('b'), CancellationToken.None);

        Assert.Equal(0, outcome.Applied);
        Assert.Equal(1, outcome.SentToReview);
        Assert.Equal(0, target.Scalar("SELECT series_placement_locked FROM works WHERE id = @work", new { work = guess.Work }));
        var review = Assert.Single(await new ReviewQueueRepository(target.Connection).GetByEntityAsync(Id(guess.Asset)));
        Assert.Equal(ReviewStatus.Pending, review.Status);
        Assert.Equal("The Series you had put this file in is no longer in your Library, so it needs another look.", review.Detail);
        Assert.Equal(new KeptFixCounts(0, 1, 0), await new KeptFixRepository(target.Connection).GetCountsAsync());
        Assert.Contains(applier.Log.Messages, line => line.Contains("no longer in the Library"));
    }

    [Fact]
    public async Task AFixThatNamesTwoTitles_IsNotPinnedToAGuess_AndGoesToNeedsReview()
    {
        var source = NewLibrary();
        var home = source.AddMovie("Home", qid: "Q777", hash: Hash('e'));
        var moved = source.AddMovie("Moved", qid: "Q778", hash: Hash('d'));
        source.Run("UPDATE editions SET work_id = @home WHERE id = @edition", new { home = home.Work, edition = moved.Edition });
        source.Run(
            """
            INSERT INTO media_editor_commits (operation_token, request_hash, asset_id, source_work_id, target_work_id, target_tvdb_episode_id, committed_at) VALUES ('m1', 'm1', @asset, @sourceWork, @home, 'none', '2026-12-02T10:00:00Z');
            INSERT INTO media_editor_commit_items (operation_token, asset_id, source_edition_id, source_work_id, target_work_id, source_season_work_id, target_season_work_id) VALUES ('m1', @asset, @edition, @sourceWork, @home, @sourceWork, @home);
            """,
            new { asset = moved.Asset, sourceWork = moved.Work, home = home.Work, edition = moved.Edition });
        var target = RestoreOntoEmptyLibrary(source);
        target.AddMovie("Home", qid: "Q777", hash: Hash('1'));
        target.AddMovie("Home again", qid: "Q777", hash: Hash('2')); // two titles carry the id
        var guess = target.AddMovie("Moved", qid: null, hash: Hash('d'));

        var outcome = await target.Applier().ApplyAsync(Id(guess.Asset), Hash('d'), CancellationToken.None);

        Assert.Equal(1, outcome.SentToReview);
        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM editions e JOIN works w ON w.id = e.work_id WHERE e.id = @edition AND w.wikidata_qid = 'Q777'", new { edition = guess.Edition }));
    }

    [Fact]
    public async Task AFixThatWasApplied_IsConsumed_SoALaterRescanOfTheSameFileDoesNotPutItBackWrongly()
    {
        var source = NewLibrary();
        source.AddMovie("Dune", qid: "Q111", hash: Hash('a'), matchLocked: true, matchSource: "user");
        var target = RestoreOntoEmptyLibrary(source);
        var guess = target.AddMovie("Dune", qid: null, hash: Hash('a'));
        var applier = target.Applier();
        await applier.ApplyAsync(Id(guess.Asset), Hash('a'), CancellationToken.None);

        // The person unlocks and links another title in the editor; the next identification of the same file must not undo that.
        target.Run("UPDATE works SET wikidata_qid = 'Q500', wikidata_match_locked = 0 WHERE id = @work", new { work = guess.Work });
        var again = await applier.ApplyAsync(Id(guess.Asset), Hash('a'), CancellationToken.None);

        Assert.Equal(KeptFixOutcome.None, again);
        Assert.Equal("Q500", target.Text("SELECT wikidata_qid FROM works WHERE id = @work", new { work = guess.Work }));
        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM kept_fixes"));
        Assert.Equal(new KeptFixCounts(1, 0, 0), await new KeptFixRepository(target.Connection).GetCountsAsync());
    }

    [Fact]
    public async Task AFileWithNoKeptFix_IsIdentifiedExactlyAsBefore()
    {
        var target = NewLibrary();
        var film = target.AddMovie("Dune", qid: "Q1", hash: Hash('a'));

        var outcome = await target.Applier().ApplyAsync(Id(film.Asset), Hash('a'), CancellationToken.None);

        Assert.Equal(KeptFixOutcome.None, outcome);
        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM review_queue"));
    }

    // ---------------------------------------------------------------------------------------------------------

    private static string Hash(char c) => new(c, 64);

    private static Guid Id(byte[] blob) => GuidSql.FromDb(blob);

    private Library NewLibrary()
    {
        var database = new TestDatabaseFactory();
        _databases.Add(database);
        return new Library(database.Connection);
    }

    /// <summary>Backs the source library up and restores the backup onto a new, empty library.</summary>
    private Library RestoreOntoEmptyLibrary(Library source)
    {
        var target = NewLibrary();
        var export = new PersonalStateBackupRepository(source.Connection).Export(BackupScope.WholeLibrary);
        new BackupRestoreRepository(target.Connection).Import(export, "backup.zip", null, null, RestoredAt);
        Assert.True(target.Scalar("SELECT COUNT(*) FROM kept_fixes") > 0);
        return target;
    }

    public void Dispose()
    {
        foreach (var database in _databases)
        {
            database.Dispose();
        }
    }

    /// <summary>A real temporary data store with the few rows a fix is read from or put back to.</summary>
    private sealed class Library(IDatabaseConnection connection)
    {
        public IDatabaseConnection Connection { get; } = connection;

        public ApplierWithLog Applier()
        {
            var log = new CapturingLogger<IngestionEngine>();
            var applier = new KeptFixApplier(
                new KeptFixRepository(Connection),
                new CollectionRepository(Connection),
                new SeriesPlacementRepository(Connection),
                new MediaAssetCoverageRepository(Connection),
                new WorkRepository(Connection),
                new ReviewQueueRepository(Connection),
                log);
            return new ApplierWithLog(applier, log);
        }

        public void Run(string sql, object? parameters = null)
        {
            using var connection = Connection.CreateConnection();
            connection.Execute(sql, parameters);
        }

        public long Scalar(string sql, object? parameters = null)
        {
            using var connection = Connection.CreateConnection();
            return connection.ExecuteScalar<long>(sql, parameters);
        }

        public string Text(string sql, object? parameters = null)
        {
            using var connection = Connection.CreateConnection();
            return connection.ExecuteScalar<string>(sql, parameters) ?? string.Empty;
        }

        public dynamic Row(string sql, object? parameters = null)
        {
            using var connection = Connection.CreateConnection();
            return connection.QuerySingle(sql, parameters);
        }

        public List<dynamic> Rows(string sql, object? parameters = null)
        {
            using var connection = Connection.CreateConnection();
            return connection.Query(sql, parameters).ToList();
        }

        public byte[] AddCollection(string name, string? qid, string type)
        {
            var id = GuidSql.ToBlob(Guid.NewGuid());
            Run(
                "INSERT INTO collections (id, collection_type, display_name, wikidata_qid, media_type) VALUES (@id, @type, @name, @qid, 'Movies')",
                new { id, type, name, qid });
            return id;
        }

        public byte[] AddWork(string mediaType, string? qid, string kind, byte[]? parent, int? ordinal)
        {
            var id = GuidSql.ToBlob(Guid.NewGuid());
            Run(
                "INSERT INTO works (id, media_type, wikidata_qid, work_kind, parent_work_id, ordinal) VALUES (@id, @mediaType, @qid, @kind, @parent, @ordinal)",
                new { id, mediaType, qid, kind, parent, ordinal });
            return id;
        }

        public (byte[] Edition, byte[] Asset) AddFile(byte[] work, string hash, string path)
        {
            var edition = GuidSql.ToBlob(Guid.NewGuid());
            var asset = GuidSql.ToBlob(Guid.NewGuid());
            Run("INSERT INTO editions (id, work_id) VALUES (@edition, @work)", new { edition, work });
            Run(
                "INSERT INTO media_assets (id, edition_id, content_hash, file_path_root) VALUES (@asset, @edition, @hash, @path)",
                new { asset, edition, hash, path });
            return (edition, asset);
        }

        public (byte[] Work, byte[] Edition, byte[] Asset) AddMovie(
            string title,
            string? qid,
            string hash,
            bool matchLocked = false,
            string? matchSource = null,
            string? rejected = null,
            byte[]? seriesLockedTo = null,
            bool seriesLocked = false)
        {
            var work = AddWork("Movies", qid, "standalone", null, null);
            Run(
                "UPDATE works SET wikidata_match_locked = @locked, wikidata_match_source = @source, wikidata_rejected_qids_json = @rejected, collection_id = @series, series_placement_locked = @seriesLocked WHERE id = @work",
                new { work, locked = matchLocked ? 1 : 0, source = matchSource, rejected, series = seriesLockedTo, seriesLocked = seriesLocked || seriesLockedTo is not null ? 1 : 0 });
            Run(
                "INSERT INTO canonical_values (entity_id, key, value, last_scored_at) VALUES (@work, 'title', @title, '2026-12-03T08:00:00Z')",
                new { work, title });
            var (edition, asset) = AddFile(work, hash, $"/media/{hash[..8]}-{Guid.NewGuid():N}.mkv");
            return (work, edition, asset);
        }
    }

    private sealed record ApplierWithLog(KeptFixApplier Applier, CapturingLogger<IngestionEngine> Log)
    {
        public Task<KeptFixOutcome> ApplyAsync(Guid assetId, string fingerprint, CancellationToken ct) => Applier.ApplyAsync(assetId, fingerprint, ct);
    }
}
