using Dapper;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Entities;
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

        Assert.Equal(1, outcome.Applied);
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
        target.AddIdentityJob(guess.Asset, "Ready");
        var applier = target.Applier();

        // The move waits for the file's identity work to settle (moving an edition under a running pipeline would race its workers).
        var identified = await applier.ApplyAsync(Id(guess.Asset), Hash('d'), CancellationToken.None);
        Assert.Equal(new KeptFixOutcome(0, 1, 0), identified);
        var outcome = await applier.RetryAsync();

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
    public async Task ASeriesThatAppearsOnlyAfterHydration_IsNotGone_AndIsPutBackOnceItAppears()
    {
        var source = NewLibrary();
        var series = source.AddCollection("Dune Novels", qid: "Q555", type: "ContentGroup");
        source.AddMovie("Dune", qid: "Q111", hash: Hash('b'), seriesLockedTo: series);
        var target = RestoreOntoEmptyLibrary(source); // no Series shelf yet: Wikidata hydration builds it later
        var guess = target.AddMovie("Dune", qid: "Q111", hash: Hash('b'));
        target.AddIdentityJob(guess.Asset, "QidResolved");
        var applier = target.Applier();

        var identified = await applier.ApplyAsync(Id(guess.Asset), Hash('b'), CancellationToken.None);

        Assert.Equal(new KeptFixOutcome(0, 1, 0), identified);
        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM review_queue")); // not sent to Needs Review: it may simply not exist yet
        Assert.Equal(1, target.Scalar("SELECT COUNT(*) FROM kept_fixes WHERE deferred_at IS NOT NULL"));

        // Hydration has not built the Series yet and the file is still being identified: it keeps waiting and no try is counted.
        var whileRunning = await applier.RetryAsync();
        Assert.Equal(new KeptFixOutcome(0, 1, 0), whileRunning);
        Assert.Equal(0, target.Scalar("SELECT settled_tries FROM kept_fixes"));

        var shelf = target.AddCollection("Dune Novels", qid: "Q555", type: "ContentGroup"); // hydration built it
        var afterHydration = await applier.RetryAsync();

        Assert.Equal(new KeptFixOutcome(1, 0, 0), afterHydration);
        var work = target.Row("SELECT collection_id AS Shelf, series_placement_locked AS Locked FROM works WHERE id = @work", new { work = guess.Work });
        Assert.Equal(Id(shelf), GuidSql.FromDb((byte[])work.Shelf));
        Assert.Equal(1L, (long)work.Locked);
        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM kept_fixes"));
        Assert.Equal(new KeptFixCounts(1, 0, 0), await new KeptFixRepository(target.Connection).GetCountsAsync());
    }

    [Fact]
    public async Task TheEpisodesAFileCovers_AppearingOnlyAfterHydration_ReturnOnceTheyAppear()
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
        var guess = target.AddMovie("Combined", qid: null, hash: Hash('c')); // the file only: no show, season or episode works exist yet
        var applier = target.Applier();

        var identified = await applier.ApplyAsync(Id(guess.Asset), Hash('c'), CancellationToken.None);

        Assert.Equal(new KeptFixOutcome(0, 1, 0), identified);
        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM media_asset_coverage"));

        var show = target.AddWork("TV", "Q900", "parent", null, null); // hydration builds the show and its episodes
        var season = target.AddWork("TV", null, "parent", show, 1);
        var one = target.AddWork("TV", null, "child", season, 1);
        var two = target.AddWork("TV", null, "child", season, 2);
        var after = await applier.RetryAsync();

        Assert.Equal(new KeptFixOutcome(1, 0, 0), after);
        var rows = target.Rows("SELECT work_id AS Work, position AS Position, source AS Source FROM media_asset_coverage WHERE asset_id = @a ORDER BY position", new { a = guess.Asset });
        Assert.Equal([Id(one), Id(two)], rows.Select(row => GuidSql.FromDb((byte[])row.Work)).ToArray());
        Assert.All(rows, row => Assert.Equal("manual", (string)row.Source));
    }

    [Fact]
    public async Task AMovedEdition_WhoseTitleAppearsOnlyAfterHydration_IsMovedOnceItAppears()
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
        var guess = target.AddMovie("Moved", qid: null, hash: Hash('d')); // the title it was moved to does not exist here yet
        target.AddIdentityJob(guess.Asset, "Ready");
        var applier = target.Applier();

        var identified = await applier.ApplyAsync(Id(guess.Asset), Hash('d'), CancellationToken.None);

        Assert.Equal(new KeptFixOutcome(0, 1, 0), identified);
        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM review_queue"));

        var destination = target.AddMovie("Home", qid: "Q777", hash: Hash('1')); // hydration built it
        var after = await applier.RetryAsync();

        Assert.Equal(new KeptFixOutcome(1, 0, 0), after);
        Assert.Equal(1, target.Scalar("SELECT COUNT(*) FROM editions WHERE id = @edition AND work_id = @work", new { edition = guess.Edition, work = destination.Work }));
    }

    [Fact]
    public async Task AFixWhoseTargetIsStillAbsentAfterHydrationSettled_GoesToNeedsReviewWithOnePlainLine_AfterAFewTries()
    {
        var source = NewLibrary();
        var series = source.AddCollection("Gone Series", qid: "Q555", type: "ContentGroup");
        source.AddMovie("Dune", qid: "Q111", hash: Hash('b'), seriesLockedTo: series);
        var target = RestoreOntoEmptyLibrary(source);
        var guess = target.AddMovie("Dune", qid: "Q111", hash: Hash('b'));
        target.AddIdentityJob(guess.Asset, "Ready"); // hydration has finished and still built no such Series
        var applier = target.Applier();
        await applier.ApplyAsync(Id(guess.Asset), Hash('b'), CancellationToken.None);

        for (var attempt = 1; attempt < KeptFixApplier.MaxSettledTries; attempt++)
        {
            var early = await applier.RetryAsync();
            Assert.Equal(new KeptFixOutcome(0, 1, 0), early);
            Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM review_queue"));
        }

        var last = await applier.RetryAsync();

        Assert.Equal(new KeptFixOutcome(0, 0, 1), last);
        Assert.Equal(0, target.Scalar("SELECT series_placement_locked FROM works WHERE id = @work", new { work = guess.Work }));
        var review = Assert.Single(await new ReviewQueueRepository(target.Connection).GetByEntityAsync(Id(guess.Asset)));
        Assert.Equal(ReviewStatus.Pending, review.Status);
        Assert.Equal(ReviewTrigger.KeptFixTargetGone, review.Trigger);
        Assert.NotNull(review.ReviewReadyAt); // Needs Review lists only items that are ready to look at
        Assert.Equal("The Series you had put this file in is not in your Library, so it needs another look.", review.Detail);
        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM kept_fixes"));
        Assert.Equal(new KeptFixCounts(0, 1, 0), await new KeptFixRepository(target.Connection).GetCountsAsync());
    }

    [Fact]
    public async Task WhenTheNeedsReviewItemCannotBeSaved_TheFixIsNotConsumed_AndIsTriedAgain()
    {
        var source = NewLibrary();
        var series = source.AddCollection("Gone Series", qid: "Q555", type: "ContentGroup");
        source.AddMovie("Dune", qid: "Q111", hash: Hash('b'), seriesLockedTo: series);
        var target = RestoreOntoEmptyLibrary(source);
        var guess = target.AddMovie("Dune", qid: "Q111", hash: Hash('b'));
        target.AddIdentityJob(guess.Asset, "Ready");
        var applier = target.Applier();
        await applier.ApplyAsync(Id(guess.Asset), Hash('b'), CancellationToken.None);
        for (var attempt = 1; attempt < KeptFixApplier.MaxSettledTries; attempt++)
        {
            await applier.RetryAsync();
        }

        target.Run("DROP TABLE review_queue"); // saving the Needs Review item will now fail
        var failed = await applier.RetryAsync();

        Assert.Equal(0, failed.SentToReview);
        Assert.Equal(1, target.Scalar("SELECT COUNT(*) FROM kept_fixes")); // the item comes first; nothing is lost
        Assert.Contains(applier.Log.Messages, line => line.Contains("could not be saved"));
    }

    [Fact]
    public async Task AFixThatNamesTwoTitles_IsNotPinnedToAGuess_AndIsGivenUpOnlyAfterHydrationSettled()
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
        target.AddIdentityJob(guess.Asset, "Ready");
        var applier = target.Applier();

        var identified = await applier.ApplyAsync(Id(guess.Asset), Hash('d'), CancellationToken.None);
        Assert.Equal(new KeptFixOutcome(0, 1, 0), identified);
        for (var attempt = 1; attempt < KeptFixApplier.MaxSettledTries; attempt++)
        {
            await applier.RetryAsync();
        }

        var last = await applier.RetryAsync();

        Assert.Equal(1, last.SentToReview);
        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM editions e JOIN works w ON w.id = e.work_id WHERE e.id = @edition AND w.wikidata_qid = 'Q777'", new { edition = guess.Edition }));
        var review = Assert.Single(await new ReviewQueueRepository(target.Connection).GetByEntityAsync(Id(guess.Asset)));
        Assert.Equal(ReviewTrigger.KeptFixTargetGone, review.Trigger);
    }

    [Fact]
    public async Task AMoveThatCannotBeMadeBecauseTheEditionHoldsOtherFiles_GoesToNeedsReviewWithItsOwnAccurateLine()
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
        target.AddMovie("Home", qid: "Q777", hash: Hash('1')); // the title exists, so waiting would not help
        var guess = target.AddMovie("Moved", qid: null, hash: Hash('d'));
        target.Run("INSERT INTO media_assets (id, edition_id, content_hash, file_path_root) VALUES (@asset, @edition, @hash, '/media/extra.mkv')", new { asset = GuidSql.ToBlob(Guid.NewGuid()), edition = guess.Edition, hash = Hash('9') });

        target.AddIdentityJob(guess.Asset, "Ready");
        var applier = target.Applier();
        await applier.ApplyAsync(Id(guess.Asset), Hash('d'), CancellationToken.None);

        var outcome = await applier.RetryAsync();

        Assert.Equal(new KeptFixOutcome(0, 0, 1), outcome);
        var review = Assert.Single(await new ReviewQueueRepository(target.Connection).GetByEntityAsync(Id(guess.Asset)));
        Assert.Equal("This file shares its edition with other files, so it could not be moved to the title you had chosen.", review.Detail);
        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM kept_fixes"));
    }

    [Fact]
    public async Task ASeriesIdSharedWithASeriesOfAnotherMediaType_IsFoundForTheMediaTypeOfTheFile()
    {
        var source = NewLibrary();
        var series = source.AddCollection("Dune Novels", qid: "Q555", type: "ContentGroup", mediaType: "Books");
        source.AddMovie("Dune", qid: "Q111", hash: Hash('b'), seriesLockedTo: series, mediaType: "Books");
        var target = RestoreOntoEmptyLibrary(source);
        target.AddCollection("Dune films", qid: "Q555", type: "ContentGroup", mediaType: "Movies"); // same Wikidata id, another family (books and audiobooks are one family)
        var books = target.AddCollection("Dune Novels", qid: "Q555", type: "ContentGroup", mediaType: "Books");
        var guess = target.AddMovie("Dune", qid: "Q111", hash: Hash('b'), mediaType: "Books");

        var outcome = await target.Applier().ApplyAsync(Id(guess.Asset), Hash('b'), CancellationToken.None);

        Assert.Equal(new KeptFixOutcome(1, 0, 0), outcome);
        Assert.Equal(Id(books), GuidSql.FromDb((byte[])target.Row("SELECT collection_id AS Shelf FROM works WHERE id = @work", new { work = guess.Work }).Shelf));
    }

    [Fact]
    public async Task ASeriesFoundByAnotherIdAfterTheWikidataId_IsUsed()
    {
        var source = NewLibrary();
        var series = source.AddCollection("Dune Novels", qid: "Q555", type: "ContentGroup");
        source.AddMovie("Dune", qid: "Q111", hash: Hash('b'), seriesLockedTo: series);
        var target = RestoreOntoEmptyLibrary(source);
        // The fix names the Series by its Wikidata id and by an ISBN; here the shelf has only the ISBN (no Wikidata id yet).
        var named = "{\"fingerprint\":\"" + Hash('b') + "\",\"kind\":\"series_placement\",\"target\":{\"ids\":{\"wikidata_qid\":\"Q555\",\"isbn\":\"9780441172719\"}}}";
        target.Run("UPDATE kept_fixes SET fix_json = @json WHERE kind = 'series_placement'", new { json = named });
        var shelf = target.AddCollection("Dune Novels", qid: null, type: "ContentGroup");
        target.Run("INSERT INTO bridge_ids (id, entity_id, id_type, id_value) VALUES (@id, @shelf, 'isbn', '9780441172719')", new { id = GuidSql.ToBlob(Guid.NewGuid()), shelf });
        var guess = target.AddMovie("Dune", qid: "Q111", hash: Hash('b'));

        var outcome = await target.Applier().ApplyAsync(Id(guess.Asset), Hash('b'), CancellationToken.None);

        Assert.Equal(1, outcome.Applied);
        Assert.Equal(Id(shelf), GuidSql.FromDb((byte[])target.Row("SELECT collection_id AS Shelf FROM works WHERE id = @work", new { work = guess.Work }).Shelf));
    }

    [Fact]
    public async Task ADamagedFixForOneKind_DoesNotStopTheFilesOtherFixesFromBeingPutBack()
    {
        var source = NewLibrary();
        var series = source.AddCollection("Dune Novels", qid: "Q555", type: "ContentGroup");
        source.AddMovie("Dune", qid: "Q111", hash: Hash('a'), matchLocked: true, matchSource: "user", seriesLockedTo: series);
        var target = RestoreOntoEmptyLibrary(source);
        target.AddCollection("Dune Novels", qid: "Q555", type: "ContentGroup");
        var guess = target.AddMovie("Dune Part Two", qid: "Q999", hash: Hash('a'));
        target.Run("UPDATE kept_fixes SET fix_json = '{ not a fix' WHERE kind = 'series_placement'");

        var outcome = await target.Applier().ApplyAsync(Id(guess.Asset), Hash('a'), CancellationToken.None);

        Assert.Equal(1, outcome.Applied);
        Assert.Equal("Q111", target.Text("SELECT wikidata_qid FROM works WHERE id = @work", new { work = guess.Work }));
        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM kept_fixes")); // the damaged one is dropped, the applied one consumed
    }

    [Fact]
    public async Task ADeferredFix_IsStillKeptInTheNextBackup_BecauseTheCatalogueDoesNotHoldItYet()
    {
        var source = NewLibrary();
        var series = source.AddCollection("Dune Novels", qid: "Q555", type: "ContentGroup");
        source.AddMovie("Dune", qid: "Q111", hash: Hash('b'), seriesLockedTo: series);
        var target = RestoreOntoEmptyLibrary(source);
        var guess = target.AddMovie("Dune", qid: "Q111", hash: Hash('b'));
        await target.Applier().ApplyAsync(Id(guess.Asset), Hash('b'), CancellationToken.None);

        var export = new PersonalStateBackupRepository(target.Connection).Export(BackupScope.WholeLibrary);

        var kept = Assert.Single(export.KeptFixes, fix => fix.Kind == KeptFixKind.SeriesPlacement);
        Assert.Equal(Hash('b'), kept.Fingerprint);
        Assert.Equal("Q555", kept.Target!.Ids["wikidata_qid"]);
    }

    [Fact]
    public async Task AMoveTargetBuiltByALaterFilesHydration_IsNotLostWhileOtherIdentityJobsAreStillRunning()
    {
        var target = RestoreOntoEmptyLibrary(MovedEditionSource());
        var guess = target.AddMovie("Moved", qid: null, hash: Hash('d'));
        target.AddIdentityJob(guess.Asset, "Ready"); // this file is done...
        var later = target.AddMovie("Another file", qid: null, hash: Hash('2'));
        target.AddIdentityJob(later.Asset, "Queued"); // ...but another file is still to be identified, and its hydration may build the title
        var applier = target.Applier();
        await applier.ApplyAsync(Id(guess.Asset), Hash('d'), CancellationToken.None);

        for (var attempt = 0; attempt < KeptFixApplier.MaxSettledTries + 2; attempt++)
        {
            Assert.Equal(new KeptFixOutcome(0, 1, 0), await applier.RetryAsync());
        }

        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM review_queue"));
        Assert.Equal(0, target.Scalar("SELECT settled_tries FROM kept_fixes")); // no try counts while any identity job is unfinished

        var destination = target.AddMovie("Home", qid: "Q777", hash: Hash('1')); // the other file's hydration built it
        var after = await applier.RetryAsync();

        Assert.Equal(new KeptFixOutcome(1, 0, 0), after);
        Assert.Equal(1, target.Scalar("SELECT COUNT(*) FROM editions WHERE id = @edition AND work_id = @work", new { edition = guess.Edition, work = destination.Work }));
    }

    [Fact]
    public async Task AMovedEdition_IsNotMadeWhileTheFilesOwnIdentityWorkIsStillRunning()
    {
        var target = RestoreOntoEmptyLibrary(MovedEditionSource());
        var destination = target.AddMovie("Home", qid: "Q777", hash: Hash('1'));
        var guess = target.AddMovie("Moved", qid: null, hash: Hash('d'));
        target.AddIdentityJob(guess.Asset, "Hydrating");
        var applier = target.Applier();

        var identified = await applier.ApplyAsync(Id(guess.Asset), Hash('d'), CancellationToken.None);
        var whileRunning = await applier.RetryAsync();

        Assert.Equal(new KeptFixOutcome(0, 1, 0), identified);
        Assert.Equal(new KeptFixOutcome(0, 1, 0), whileRunning);
        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM editions WHERE id = @edition AND work_id = @work", new { edition = guess.Edition, work = destination.Work }));

        target.Run("UPDATE identity_jobs SET state = 'Ready'");
        var settled = await applier.RetryAsync();

        Assert.Equal(new KeptFixOutcome(1, 0, 0), settled);
        Assert.Equal(1, target.Scalar("SELECT COUNT(*) FROM editions WHERE id = @edition AND work_id = @work", new { edition = guess.Edition, work = destination.Work }));
    }

    [Fact]
    public async Task AMatchMadeForAMovedToTitle_WaitsForTheMove_AndIsAppliedToThatTitleAfterIt()
    {
        var target = RestoreOntoEmptyLibrary(MovedEditionSource(homeMatchLocked: true));
        var destination = target.AddMovie("Home", qid: "Q777", hash: Hash('1'));
        var guess = target.AddMovie("Moved", qid: null, hash: Hash('d'));
        target.AddIdentityJob(guess.Asset, "Ready");
        var applier = target.Applier();

        var identified = await applier.ApplyAsync(Id(guess.Asset), Hash('d'), CancellationToken.None);

        Assert.Equal(new KeptFixOutcome(0, 2, 0), identified); // the move and the match made for the title it was moved to
        Assert.Equal(0, target.Scalar("SELECT wikidata_match_locked FROM works WHERE id = @work", new { work = guess.Work }));

        var after = await applier.RetryAsync();

        Assert.Equal(new KeptFixOutcome(2, 0, 0), after);
        Assert.Equal(1, target.Scalar("SELECT wikidata_match_locked FROM works WHERE id = @work", new { work = destination.Work }));
        Assert.Equal(0, target.Scalar("SELECT wikidata_match_locked FROM works WHERE id = @work", new { work = guess.Work })); // not the title it left
    }

    [Fact]
    public async Task AMoveThatIsGivenUp_TakesTheMatchMadeForItsTitleWithIt_SoItIsNotAppliedToTheWrongTitle()
    {
        var target = RestoreOntoEmptyLibrary(MovedEditionSource(homeMatchLocked: true));
        var guess = target.AddMovie("Moved", qid: null, hash: Hash('d')); // the title it was moved to never appears
        target.AddIdentityJob(guess.Asset, "Ready");
        var applier = target.Applier();
        await applier.ApplyAsync(Id(guess.Asset), Hash('d'), CancellationToken.None);
        for (var attempt = 1; attempt < KeptFixApplier.MaxSettledTries; attempt++)
        {
            Assert.Equal(new KeptFixOutcome(0, 2, 0), await applier.RetryAsync());
        }

        var last = await applier.RetryAsync();

        Assert.Equal(new KeptFixOutcome(0, 0, 2), last);
        Assert.Equal(0, target.Scalar("SELECT wikidata_match_locked FROM works WHERE id = @work", new { work = guess.Work }));
        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM kept_fixes WHERE fingerprint = @hash", new { hash = Hash('d') }));
        var review = Assert.Single(await new ReviewQueueRepository(target.Connection).GetByEntityAsync(Id(guess.Asset)));
        Assert.Equal("The title you had moved this file to is not in your Library, so it needs another look.", review.Detail);
    }

    [Fact]
    public async Task AFixThatErrors_IsPutOffAndKept_AndGivenUpOnByTheSameRule()
    {
        var source = NewLibrary();
        var sourceShow = source.AddWork("TV", "Q900", "parent", null, null);
        var sourceSeason = source.AddWork("TV", null, "parent", sourceShow, 1);
        var sourceOne = source.AddWork("TV", null, "child", sourceSeason, 1);
        var sourceFile = source.AddFile(sourceOne, Hash('c'), "/tv/one.mkv");
        source.Run("INSERT INTO media_asset_coverage (asset_id, work_id, position, start_seconds, end_seconds, source) VALUES (@a, @w, 1, 0.0, 1400.25, 'manual')", new { a = sourceFile.Asset, w = sourceOne });
        var target = RestoreOntoEmptyLibrary(source);
        var show = target.AddWork("TV", "Q900", "parent", null, null);
        var season = target.AddWork("TV", null, "parent", show, 1);
        target.AddWork("TV", null, "child", season, 1);
        var guess = target.AddMovie("One", qid: null, hash: Hash('c'));
        target.AddIdentityJob(guess.Asset, "Ready");
        target.Run("DROP TABLE media_asset_coverage"); // writing the coverage will now fail
        var applier = target.Applier();

        var identified = await applier.ApplyAsync(Id(guess.Asset), Hash('c'), CancellationToken.None);

        Assert.Equal(new KeptFixOutcome(0, 1, 0), identified);
        Assert.Equal(1, target.Scalar("SELECT COUNT(*) FROM kept_fixes WHERE deferred_at IS NOT NULL")); // kept, and so kept in the next backup
        for (var attempt = 1; attempt < KeptFixApplier.MaxSettledTries; attempt++)
        {
            Assert.Equal(new KeptFixOutcome(0, 1, 0), await applier.RetryAsync());
        }

        var last = await applier.RetryAsync();

        Assert.Equal(new KeptFixOutcome(0, 0, 1), last);
        var review = Assert.Single(await new ReviewQueueRepository(target.Connection).GetByEntityAsync(Id(guess.Asset)));
        Assert.Equal("A change you had made to this file could not be put back, so it needs another look.", review.Detail);
        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM kept_fixes"));
    }

    [Fact]
    public async Task AFileWithNoIdentityJobYet_IsNotGivenUpOn_BecauseItsJobIsAboutToBeCreated()
    {
        var source = NewLibrary();
        var series = source.AddCollection("Dune Novels", qid: "Q555", type: "ContentGroup");
        source.AddMovie("Dune", qid: "Q111", hash: Hash('b'), seriesLockedTo: series);
        var target = RestoreOntoEmptyLibrary(source);
        var guess = target.AddMovie("Dune", qid: "Q111", hash: Hash('b')); // the fix is put off just before its job is created
        var applier = target.Applier();
        await applier.ApplyAsync(Id(guess.Asset), Hash('b'), CancellationToken.None);

        for (var attempt = 0; attempt < KeptFixApplier.MaxSettledTries + 2; attempt++)
        {
            Assert.Equal(new KeptFixOutcome(0, 1, 0), await applier.RetryAsync());
        }

        Assert.Equal(0, target.Scalar("SELECT COUNT(*) FROM review_queue"));
        Assert.Equal(0, target.Scalar("SELECT settled_tries FROM kept_fixes"));
    }

    [Fact]
    public async Task ReportingTheSameFileForKeptFixesTwice_ListsItOnce()
    {
        var target = NewLibrary();
        var file = target.AddMovie("Dune", qid: null, hash: Hash('a'));
        var reviews = new ReviewQueueRepository(target.Connection);

        foreach (var line in new[] { "first line", "second line" })
        {
            await reviews.InsertAsync(new ReviewQueueEntry
            {
                Id = Guid.NewGuid(),
                EntityId = Id(file.Asset),
                EntityType = "MediaAsset",
                Trigger = ReviewTrigger.KeptFixTargetGone,
                Detail = line,
                ReviewReadyAt = DateTimeOffset.UtcNow,
            });
        }

        Assert.Single(await reviews.GetByEntityAsync(Id(file.Asset)));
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

    /// <summary>A library where one file's edition was moved to another title (and, optionally, that title's match was locked).</summary>
    private Library MovedEditionSource(bool homeMatchLocked = false)
    {
        var source = NewLibrary();
        var home = source.AddMovie("Home", qid: "Q777", hash: Hash('e'), matchLocked: homeMatchLocked, matchSource: homeMatchLocked ? "user" : null);
        var moved = source.AddMovie("Moved", qid: "Q778", hash: Hash('d'));
        source.Run("UPDATE editions SET work_id = @home WHERE id = @edition", new { home = home.Work, edition = moved.Edition });
        source.Run(
            """
            INSERT INTO media_editor_commits (operation_token, request_hash, asset_id, source_work_id, target_work_id, target_tvdb_episode_id, committed_at) VALUES ('m1', 'm1', @asset, @sourceWork, @home, 'none', '2026-12-02T10:00:00Z');
            INSERT INTO media_editor_commit_items (operation_token, asset_id, source_edition_id, source_work_id, target_work_id, source_season_work_id, target_season_work_id) VALUES ('m1', @asset, @edition, @sourceWork, @home, @sourceWork, @home);
            """,
            new { asset = moved.Asset, sourceWork = moved.Work, home = home.Work, edition = moved.Edition });
        return source;
    }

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
            var fixes = new KeptFixRepository(Connection);
            var applier = new KeptFixApplier(
                fixes,
                new CollectionRepository(Connection),
                new SeriesPlacementRepository(Connection),
                new MediaAssetCoverageRepository(Connection),
                new WorkRepository(Connection),
                new ReviewQueueRepository(Connection),
                log);
            return new ApplierWithLog(applier, log, new KeptFixRetryService(fixes, applier, Microsoft.Extensions.Logging.Abstractions.NullLogger<KeptFixRetryService>.Instance));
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

        public byte[] AddCollection(string name, string? qid, string type, string mediaType = "Movies")
        {
            var id = GuidSql.ToBlob(Guid.NewGuid());
            Run(
                "INSERT INTO collections (id, collection_type, display_name, wikidata_qid, media_type) VALUES (@id, @type, @name, @qid, @mediaType)",
                new { id, type, name, qid, mediaType });
            return id;
        }

        /// <summary>The file's identity job, in the state hydration has reached (Ready once it has settled).</summary>
        public void AddIdentityJob(byte[] asset, string state) =>
            Run(
                "INSERT INTO identity_jobs (id, entity_id, entity_type, media_type, state) VALUES (@id, @asset, 'MediaAsset', 'Movies', @state)",
                new { id = GuidSql.ToBlob(Guid.NewGuid()), asset, state });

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
            bool seriesLocked = false,
            string mediaType = "Movies")
        {
            var work = AddWork(mediaType, qid, "standalone", null, null);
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

    private sealed record ApplierWithLog(KeptFixApplier Applier, CapturingLogger<IngestionEngine> Log, KeptFixRetryService Retry)
    {
        /// <summary>One pass of the service that tries the put-off fixes again (what runs every half minute in the Engine).</summary>
        public Task<KeptFixOutcome> RetryAsync() => Retry.RunOnceAsync(CancellationToken.None);

        public Task<KeptFixOutcome> ApplyAsync(Guid assetId, string fingerprint, CancellationToken ct) => Applier.ApplyAsync(assetId, fingerprint, ct);
    }
}
