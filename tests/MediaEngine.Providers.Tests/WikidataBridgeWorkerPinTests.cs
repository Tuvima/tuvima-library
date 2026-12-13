using System.Net;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Intelligence.Models;
using MediaEngine.Intelligence.Services;
using MediaEngine.Providers.Adapters;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using MediaEngine.Providers.Workers;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Tuvima.Wikidata;

namespace MediaEngine.Providers.Tests;

/// <summary>
/// Pins what the Wikidata matcher does through its surface (health pass WP20 part 3, D8): the order of the job's states, the wording and level
/// of what it logs, what it records on the operation and the capability rows, what it writes and what it hands on, for the paths the split
/// moves between parts (no adapter, an owned-book hand-off, a sibling variant, no match with and without a review item, a batch that fails, a
/// step that throws, the single-job path, the manual property fetch and the editor preview). They were written and passed on the
/// single-file matcher first, and pass unchanged after the split. The real worker runs against a real temp SQLite data store and hand-written
/// spies for the operation tracker and the Wikidata server.
/// </summary>
public sealed class WikidataBridgeWorkerPinTests : IDisposable
{
    private const string BookQid = "Q190192";

    private readonly string _tempRoot;
    private readonly DatabaseConnection _db;
    private readonly WorkRepository _works;
    private readonly IdentityJobRepository _jobs;
    private readonly MetadataClaimRepository _claims;
    private readonly CanonicalValueRepository _canonicals;
    private readonly CanonicalValueArrayRepository _arrays;
    private readonly BridgeIdRepository _bridgeIds;
    private readonly ReviewQueueRepository _reviews;
    private readonly EntityTimelineRepository _timelineRows;
    private readonly EntityCapabilityStateRepository _capabilities;
    private readonly ConfigurationDirectoryLoader _config;
    private readonly StageOutcomeFactory _outcomes;
    private readonly FixedScoringEngine _scoring = new();
    private readonly RecordingHandler _http = new();
    private readonly RecordingOperationTracker _operations = new();
    private readonly CapturingLogger _log = new();

    public WikidataBridgeWorkerPinTests()
    {
        DapperConfiguration.Configure();
        _tempRoot = Path.Combine(Path.GetTempPath(), $"tuvima_wikidata_pins_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
        _db = new DatabaseConnection(Path.Combine(_tempRoot, "library.db"));
        _db.InitializeSchema();
        _db.RunStartupChecks();

        _works = new WorkRepository(_db);
        _jobs = new IdentityJobRepository(_db);
        _claims = new MetadataClaimRepository(_db);
        _canonicals = new CanonicalValueRepository(_db);
        _arrays = new CanonicalValueArrayRepository(_db);
        _bridgeIds = new BridgeIdRepository(_db);
        _reviews = new ReviewQueueRepository(_db);
        _timelineRows = new EntityTimelineRepository(_db);
        _capabilities = new EntityCapabilityStateRepository(_db);
        _config = new ConfigurationDirectoryLoader(Path.Combine(FindRepoRoot(), "config"));
        _outcomes = new StageOutcomeFactory(
            _reviews,
            new SystemActivityRepository(_db),
            new NoOpEventPublisher(),
            _canonicals,
            NullLogger<StageOutcomeFactory>.Instance,
            new MediaAssetRepository(_db),
            _config,
            new UnmatchedAssetRepository(_db));
    }

    public void Dispose()
    {
        try { _db.Dispose(); } catch (Exception) { /* temp store: cleanup is best effort */ }
        try { Directory.Delete(_tempRoot, recursive: true); } catch (Exception) { /* best effort */ }
    }

    [Fact]
    public async Task ABatchWithNoReconciliationAdapter_ClosesEveryJobAsNoMatch_RecordsTheBlock_AndWarnsOnce()
    {
        var first = await SeedAsync(MediaType.Books, "Dune", "Frank Herbert", IdentityJobState.RetailMatched);
        var second = await SeedAsync(MediaType.Books, "Emma", "Jane Austen", IdentityJobState.RetailMatched);

        var processed = await CreateWorker(withAdapter: false).PollAsync(CancellationToken.None);

        Assert.Equal(2, processed);
        foreach (var seeded in new[] { first, second })
        {
            var job = (await _jobs.GetByIdAsync(seeded.JobId))!;
            Assert.Equal(nameof(IdentityJobState.ReadyWithoutUniverse), job.State);
            var state = await _capabilities.GetAsync(seeded.AssetId, CapabilityId.IdentityWikidataBridge);
            Assert.Equal(EntityCapabilityStatus.Blocked, state!.Status);
        }

        Assert.Equal(2, _operations.Events.Count(line => line.StartsWith("ensure:", StringComparison.Ordinal)));
        Assert.Equal(2, _operations.Events.Count(line => line == "blocked:No reconciliation adapter configured"));
        Assert.DoesNotContain(_operations.Events, line => line.StartsWith("stage:", StringComparison.Ordinal));
        Assert.Contains("[Information] Wikidata: leased 2 job(s) for bridge resolution", _log.Lines);
        Assert.Single(_log.Lines, "[Warning] No ReconciliationAdapter available — cannot resolve bridge IDs");
        Assert.Empty(_http.Urls);
    }

    [Fact]
    public async Task AnOwnedBookHandOff_IsFinalisedWithoutALookup_AndRecordsEachStepOnTheOperationInOrder()
    {
        await SeedAsync(MediaType.Books, "Dune", "Frank Herbert", jobState: null, qid: BookQid);
        var audiobook = await SeedAsync(MediaType.Audiobooks, "Dune", "Frank Herbert", IdentityJobState.RetailMatched);
        await _jobs.SetResolvedQidAsync(audiobook.JobId, BookQid);

        var processed = await CreateWorker().PollAsync(CancellationToken.None);

        Assert.Equal(1, processed);
        var job = (await _jobs.GetByIdAsync(audiobook.JobId))!;
        Assert.Equal(nameof(IdentityJobState.QidResolved), job.State);
        Assert.Equal(BookQid, job.ResolvedQid);
        var candidate = Assert.Single(await new WikidataCandidateRepository(_db).GetByJobAsync(audiobook.JobId));
        Assert.Equal(QidResolutionMethods.OwnedBookNoRetail, candidate.MatchedBy);
        Assert.Equal(0.93, candidate.ScoreTotal);
        Assert.True(candidate.IsExactMatch);
        Assert.Equal("AutoAccepted", candidate.Outcome);
        Assert.Equal("Dune", candidate.Label);
        Assert.Equal(
            EntityCapabilityStatus.Succeeded,
            (await _capabilities.GetAsync(audiobook.AssetId, CapabilityId.IdentityWikidataBridge))!.Status);
        Assert.Contains(await _timelineRows.GetEventsByEntityAsync(audiobook.AssetId), row => row.EventType == "wikidata_bridge_resolved");

        // The operation is queued, moved to the lookup stage, then through the full property fetch, and closed only after the post-pipeline step.
        Assert.Equal(
            [
                "ensure:identity.wikidata_bridge/queued",
                "stage:provider_lookup:10:Using the Wikidata identity from the owned book.",
                "stage:provider_lookup:75:Fetching full Wikidata properties.",
                $"succeeded:Resolved QID {BookQid}",
            ],
            _operations.Events.Where(line => !line.StartsWith("stage:writing_artifact", StringComparison.Ordinal)).ToList());

        var lines = _log.Lines;
        Assert.Contains("[Information] Wikidata: leased 1 job(s) for bridge resolution", lines);
        Assert.Contains(
            $"[Information] Wikidata: audiobook 'Dune' keeps QID {BookQid} taken from its owned book; no outside lookup [entity {audiobook.AssetId}]",
            lines);
        Assert.Contains(lines, line => line.StartsWith("[Information] Wikidata: dispatching 1 job(s) to ResolveBatchAsync - 0 music,", StringComparison.Ordinal));
        Assert.Contains("[Information] Wikidata: distributing results — 1 of 1 job(s) have a resolved QID", lines);
        Assert.Contains(
            $"[Information] Wikidata: 'Dune' identified as {BookQid} via {QidResolutionMethods.OwnedBookNoRetail} [entity {audiobook.AssetId}]",
            lines);
        Assert.True(
            Index(lines, "[Information] Wikidata: leased")
                < Index(lines, "[Information] Wikidata: audiobook 'Dune' keeps QID")
            && Index(lines, "[Information] Wikidata: audiobook 'Dune' keeps QID")
                < Index(lines, "[Information] Wikidata: distributing results")
            && Index(lines, "[Information] Wikidata: distributing results")
                < Index(lines, "[Information] Wikidata: 'Dune' identified as"),
            "the log reads leased, keeps QID, distributing, identified");
    }

    [Fact]
    public async Task ABookWithNoWikidataMatch_ClosesAsNoMatch_WithoutAReviewItem_WhenRetailWasSure()
    {
        var book = await SeedAsync(MediaType.Books, "Dune", "Frank Herbert", IdentityJobState.RetailMatched);
        await SeedIsbnAsync(book);

        await CreateWorker().PollAsync(CancellationToken.None);

        Assert.Equal(nameof(IdentityJobState.ReadyWithoutUniverse), (await _jobs.GetByIdAsync(book.JobId))!.State);
        Assert.Empty(await _reviews.GetPendingByEntityAsync(book.AssetId));
        Assert.Empty(await new WikidataCandidateRepository(_db).GetByJobAsync(book.JobId));
        var noMatch = Assert.Single(await _timelineRows.GetEventsByEntityAsync(book.AssetId), row => row.EventType == "wikidata_no_match");
        Assert.Equal("No Wikidata entity found via bridge IDs or title search", noMatch.Detail);
        Assert.Equal(
            EntityCapabilityStatus.NoResult,
            (await _capabilities.GetAsync(book.AssetId, CapabilityId.IdentityWikidataBridge))!.Status);
        Assert.Contains("noresult:No Wikidata candidate matched the retail bridge IDs or title hints.", _operations.Events);
        Assert.Contains(
            $"[Information] Wikidata: no match for 'Dune' (Books) — 1 bridge ID(s) tried; retaining retail identity; review_created=False [entity {book.AssetId}]",
            _log.Lines);
        Assert.NotEmpty(_http.Urls);
    }

    [Fact]
    public async Task ABookWithNoWikidataMatch_RaisesTheBridgeFailedReviewItem_WhenRetailWasUnsure()
    {
        var book = await SeedAsync(MediaType.Books, "Dune", "Frank Herbert", IdentityJobState.RetailMatchedNeedsReview);
        await SeedIsbnAsync(book);

        await CreateWorker().PollAsync(CancellationToken.None);

        Assert.Equal(nameof(IdentityJobState.ReadyWithoutUniverse), (await _jobs.GetByIdAsync(book.JobId))!.State);
        var review = Assert.Single(await _reviews.GetByEntityAsync(book.AssetId));
        Assert.Equal(ReviewTrigger.WikidataBridgeFailed, review.Trigger);
        Assert.Equal("Wikidata bridge resolution did not find a confirmed identity after the item had already been marked for review.", review.Detail);
        // Organizing the retained retail identity afterwards settles the item, so it is already resolved when the batch ends.
        Assert.Equal(ReviewStatus.Resolved, review.Status);
        Assert.Contains(
            $"[Information] Wikidata: no match for 'Dune' (Books) — 1 bridge ID(s) tried; retaining retail identity; review_created=True [entity {book.AssetId}]",
            _log.Lines);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUnresolvedVariantCanUseAnIdentityConfirmedLaterInTheSameBatch(bool unresolvedFirst)
    {
        SeededItem book, audio;
        if (unresolvedFirst)
        {
            book = await SeedAsync(MediaType.Books, "Dune", "Frank Herbert", IdentityJobState.RetailMatched);
            audio = await SeedAsync(MediaType.Audiobooks, "Dune", "Frank Herbert", IdentityJobState.RetailMatched);
        }
        else
        {
            audio = await SeedAsync(MediaType.Audiobooks, "Dune", "Frank Herbert", IdentityJobState.RetailMatched);
            book = await SeedAsync(MediaType.Books, "Dune", "Frank Herbert", IdentityJobState.RetailMatched);
        }
        await _jobs.SetResolvedQidAsync(audio.JobId, BookQid);

        Assert.Equal(2, await CreateWorker().PollAsync(CancellationToken.None));

        Assert.Equal(BookQid, (await _jobs.GetByIdAsync(audio.JobId))!.ResolvedQid);
        Assert.Equal(BookQid, (await _jobs.GetByIdAsync(book.JobId))!.ResolvedQid);
        var candidate = Assert.Single(await new WikidataCandidateRepository(_db).GetByJobAsync(book.JobId));
        Assert.Equal("sibling_variant", candidate.MatchedBy);
    }

    [Fact]
    public async Task ABookWhoseAudiobookSiblingHasAConfirmedQid_TakesItAsASiblingVariant_AfterTheLookupFindsNothing()
    {
        await SeedAsync(MediaType.Audiobooks, "Dune", "Frank Herbert", jobState: null, qid: BookQid);
        var book = await SeedAsync(MediaType.Books, "Dune", "Frank Herbert", IdentityJobState.RetailMatched);

        await CreateWorker().PollAsync(CancellationToken.None);

        var job = (await _jobs.GetByIdAsync(book.JobId))!;
        Assert.Equal(nameof(IdentityJobState.QidResolved), job.State);
        Assert.Equal(BookQid, job.ResolvedQid);
        var candidate = Assert.Single(await new WikidataCandidateRepository(_db).GetByJobAsync(book.JobId));
        Assert.Equal("sibling_variant", candidate.MatchedBy);
        Assert.Equal(0.93, candidate.ScoreTotal);
        var claims = await _claims.GetByEntityAsync(book.AssetId);
        Assert.Contains(claims, claim => claim.ClaimKey == BridgeIdKeys.WikidataQid && claim.ClaimValue == BookQid);
        Assert.Contains(claims, claim => claim.ClaimKey == MetadataFieldConstants.QidResolutionMethod && claim.ClaimValue == "sibling_variant");
        Assert.Contains(
            _log.Lines,
            line => line.StartsWith($"[Information] Wikidata: resolved Books 'Dune' to QID {BookQid} from owned Audiobooks sibling 'Dune'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ABatchThatFailsWhileLoadingItsContext_ResetsEveryJobForARetry_AndLogsTheFailure()
    {
        var book = await SeedAsync(MediaType.Books, "Dune", "Frank Herbert", IdentityJobState.RetailMatched);

        var processed = await CreateWorker(bridgeIds: new BridgeIdsThatFailToLoad(_bridgeIds)).PollAsync(CancellationToken.None);

        Assert.Equal(1, processed);
        var job = (await _jobs.GetByIdAsync(book.JobId))!;
        Assert.Equal(nameof(IdentityJobState.RetailMatched), job.State);
        Assert.Contains(
            _log.Lines,
            line => line == "[Error] Wikidata: batch resolution failed for 1 job(s) — resetting for retry");
        Assert.Contains(
            $"[Information] Wikidata: leased 1 job(s) for bridge resolution",
            _log.Lines);
        Assert.Empty(await new WikidataCandidateRepository(_db).GetByJobAsync(book.JobId));
        Assert.Empty(_http.Urls);
    }

    [Fact]
    public async Task AJobWhoseFinishingThrows_IsRetried_AndMarkedFailedOnItsOperationAndCapability_WithoutStoppingTheBatch()
    {
        await SeedAsync(MediaType.Books, "Dune", "Frank Herbert", jobState: null, qid: BookQid);
        var audiobook = await SeedAsync(MediaType.Audiobooks, "Dune", "Frank Herbert", IdentityJobState.RetailMatched);
        await _jobs.SetResolvedQidAsync(audiobook.JobId, BookQid);

        var processed = await CreateWorker(timelineRows: new TimelineThatFailsToRecord(_timelineRows)).PollAsync(CancellationToken.None);

        Assert.Equal(1, processed);
        Assert.Contains(
            _log.Lines,
            line => line == $"[Error] WikidataBridgeWorker finalisation failed for job {audiobook.JobId}");
        var job = (await _jobs.GetByIdAsync(audiobook.JobId))!;
        Assert.NotEqual(nameof(IdentityJobState.QidResolved), job.State);
        Assert.Contains(_operations.Events, line => line.StartsWith("failed:terminal=True:", StringComparison.Ordinal));
        Assert.Contains(_operations.Events, line => line == "stage:provider_lookup:10:Using the Wikidata identity from the owned book.");
        Assert.DoesNotContain(_operations.Events, line => line.StartsWith("succeeded:", StringComparison.Ordinal));
        Assert.Equal(
            EntityCapabilityStatus.FailedTerminal,
            (await _capabilities.GetAsync(audiobook.AssetId, CapabilityId.IdentityWikidataBridge))!.Status);
    }

    [Fact]
    public async Task TheSingleJobPath_FinalisesAnOwnedBookHandOff_LikeTheBatchDoes_AndClosesWithoutAnAdapterAsNoMatch()
    {
        await SeedAsync(MediaType.Books, "Dune", "Frank Herbert", jobState: null, qid: BookQid);
        var audiobook = await SeedAsync(MediaType.Audiobooks, "Dune", "Frank Herbert", IdentityJobState.RetailMatched);
        await _jobs.SetResolvedQidAsync(audiobook.JobId, BookQid);
        var stored = (await _jobs.GetByIdAsync(audiobook.JobId))!;

        await CreateWorker().ProcessJobAsync(stored, CancellationToken.None);

        Assert.Equal(nameof(IdentityJobState.QidResolved), (await _jobs.GetByIdAsync(audiobook.JobId))!.State);
        var candidate = Assert.Single(await new WikidataCandidateRepository(_db).GetByJobAsync(audiobook.JobId));
        Assert.Equal(QidResolutionMethods.OwnedBookNoRetail, candidate.MatchedBy);
        Assert.Contains(
            $"[Information] Wikidata: 'Dune' identified as {BookQid} via {QidResolutionMethods.OwnedBookNoRetail} [entity {audiobook.AssetId}]",
            _log.Lines);

        var other = await SeedAsync(MediaType.Books, "Emma", "Jane Austen", IdentityJobState.RetailMatched);
        await CreateWorker(withAdapter: false).ProcessJobAsync((await _jobs.GetByIdAsync(other.JobId))!, CancellationToken.None);

        Assert.Equal(nameof(IdentityJobState.ReadyWithoutUniverse), (await _jobs.GetByIdAsync(other.JobId))!.State);
        Assert.Contains("[Warning] No ReconciliationAdapter available — cannot resolve bridge IDs", _log.Lines);
    }

    [Fact]
    public async Task AManualPropertyFetch_WithAnAdapter_LogsTheCount_AndRecordsTheStructuredFieldsAsNoResult_AndWithoutOneWarnsAndStops()
    {
        var book = await SeedAsync(MediaType.Books, "Dune", "Frank Herbert", IdentityJobState.QidResolved);

        await CreateWorker().FetchAndPersistPropertiesAsync(book.AssetId, BookQid, "Books", CancellationToken.None);

        Assert.Contains($"[Information] Fetched 1 Wikidata properties for QID {BookQid} (entity {book.AssetId})", _log.Lines);
        Assert.All(_http.Urls, url => Assert.Contains($"ids={BookQid}", url, StringComparison.OrdinalIgnoreCase));
        Assert.Empty(await _capabilities.GetByEntityAsync(book.AssetId));
        var states = await _capabilities.GetByEntityAsync(book.WorkId);
        Assert.Equal(14, states.Count);
        Assert.All(states, state =>
        {
            Assert.Equal(CapabilityId.EnrichmentStructuredDiscoveryMetadata, state.CapabilityId);
            Assert.Equal(EntityCapabilityStatus.NoResult, state.Status);
        });

        var otherLog = new CapturingLogger();
        await CreateWorker(withAdapter: false, logger: otherLog).FetchAndPersistPropertiesAsync(book.AssetId, BookQid, "Books", CancellationToken.None);

        Assert.Equal([$"[Warning] No ReconciliationAdapter available — cannot fetch properties for QID {BookQid}"], otherLog.Lines);
    }

    [Fact]
    public async Task APreviewForTheEditor_ReadsWithoutWriting_AndIsEmptyWhenNothingMatches_OrWhenThereIsNoAdapter()
    {
        var book = await SeedAsync(MediaType.Books, "Dune", "Frank Herbert", IdentityJobState.QidResolved);
        await SeedIsbnAsync(book);
        var before = await _jobs.GetByIdAsync(book.JobId);

        var result = await CreateWorker().PreviewCandidatesAsync(book.AssetId, "Books", queryOverride: null, evidenceOverrides: null, maxCandidates: 5);

        Assert.Empty(result.Candidates);
        Assert.Equal("Dune", result.Query);
        Assert.Equal("Books", result.MediaType);
        Assert.NotEmpty(_http.Urls);
        var after = await _jobs.GetByIdAsync(book.JobId);
        Assert.Equal(before!.State, after!.State);
        Assert.Empty(await new WikidataCandidateRepository(_db).GetByJobAsync(book.JobId));
        Assert.Empty(_operations.Events);

        var withoutAdapter = await CreateWorker(withAdapter: false)
            .PreviewCandidatesAsync(book.AssetId, "Books", queryOverride: "Dune Messiah", evidenceOverrides: null, maxCandidates: 5);

        Assert.Empty(withoutAdapter.Candidates);
        Assert.Equal("Dune Messiah", withoutAdapter.Query);
        Assert.Equal("Books", withoutAdapter.MediaType);
    }

    [Fact]
    public async Task APollWithNothingToLease_ReturnsZero_AndRecordsNothing()
    {
        var processed = await CreateWorker().PollAsync(CancellationToken.None);

        Assert.Equal(0, processed);
        Assert.Empty(_operations.Events);
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public async Task AJobInALibraryThatNeverLooksThingsUp_IsClosedBeforeWikidataIsAsked()
    {
        var book = await SeedAsync(MediaType.Books, "Dune", "Frank Herbert", IdentityJobState.RetailMatched);
        await SeedIsbnAsync(book);

        var processed = await CreateWorker(lookupGuard: new BlockingLookupGuard()).PollAsync(CancellationToken.None);

        Assert.Equal(1, processed);
        Assert.NotEqual(nameof(IdentityJobState.RetailMatched), (await _jobs.GetByIdAsync(book.JobId))!.State);
        Assert.Empty(_http.Urls);
        Assert.Empty(_operations.Events);
        Assert.DoesNotContain(_log.Lines, line => line.StartsWith("[Information] Wikidata: leased", StringComparison.Ordinal));
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static int Index(IReadOnlyList<string> lines, string prefix) =>
        lines.ToList().FindIndex(line => line.StartsWith(prefix, StringComparison.Ordinal));

    private WikidataBridgeWorker CreateWorker(
        bool withAdapter = true,
        IBridgeIdRepository? bridgeIds = null,
        IEntityTimelineRepository? timelineRows = null,
        IExternalLookupGuard? lookupGuard = null,
        ILogger<WikidataBridgeWorker>? logger = null)
    {
        IExternalMetadataProvider[] providers = [];
        if (withAdapter)
        {
            var adapterConfig = JsonSerializer.Deserialize<ReconciliationProviderConfig>(
                File.ReadAllText(Path.Combine(FindRepoRoot(), "config", "providers", "wikidata_reconciliation.json")),
                new JsonSerializerOptions { AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip })
                ?? throw new InvalidOperationException("Could not read wikidata_reconciliation.json");
            adapterConfig.ThrottleMs = 0;
            var reconciler = new WikidataReconciler(
                new HttpClient(_http, disposeHandler: false),
                new WikidataReconcilerOptions { UserAgent = "Tuvima-Tests/1.0", MaxLag = 0, MaxRetries = 0 });
            providers =
            [
                new ReconciliationAdapter(
                    adapterConfig,
                    new RecordingHttpClientFactory(_http),
                    NullLogger<ReconciliationAdapter>.Instance,
                    new FuzzyMatchingService(),
                    reconciler: reconciler),
            ];
        }

        var postPipeline = new PostPipelineService(
            _claims,
            _canonicals,
            _scoring,
            _config,
            [],
            _reviews,
            new NoOpAutoOrganizeService(),
            NullLogger<PostPipelineService>.Instance);

        return PipelineWorkerFactory.WikidataBridge(
            _jobs,
            new WikidataCandidateRepository(_db),
            _outcomes,
            new TimelineRecorder(timelineRows ?? _timelineRows),
            new BridgeIdHelper(_config),
            providers,
            bridgeIds ?? _bridgeIds,
            _claims,
            _canonicals,
            _scoring,
            _config,
            _works,
            new WorkClaimRouter(),
            new CatalogUpsertService(_works),
            postPipeline,
            CoverArtWorkerTestFactory.Create(_canonicals, _works),
            logger ?? _log,
            arrayRepo: _arrays,
            operationTracker: _operations,
            capabilityStates: _capabilities,
            lookupGuard: lookupGuard,
            itemCanonical: new ItemCanonicalRepository(_db, NullLogger<ItemCanonicalRepository>.Instance));
    }

    private Task SeedIsbnAsync(SeededItem item) =>
        _bridgeIds.UpsertBatchAsync(
        [
            new BridgeIdEntry { EntityId = item.AssetId, IdType = BridgeIdKeys.Isbn13, IdValue = "9780441172719" },
        ]);

    private sealed record SeededItem(Guid WorkId, Guid AssetId, Guid JobId);

    private async Task<SeededItem> SeedAsync(
        MediaType mediaType,
        string title,
        string author,
        IdentityJobState? jobState,
        string? qid = null)
    {
        var workId = await _works.InsertStandaloneAsync(mediaType);
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        using (var conn = _db.CreateConnection())
        {
            conn.Execute(
                "INSERT INTO editions (id, work_id, format_label) VALUES (@editionId, @workId, 'Test')",
                new { editionId, workId });
            conn.Execute(
                "INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, status) VALUES (@assetId, @editionId, @hash, @path, 'Normal')",
                new
                {
                    assetId,
                    editionId,
                    hash = Guid.NewGuid().ToString("N"),
                    path = Path.Combine(_tempRoot, $"{assetId:N}.media"),
                });
        }

        var scalars = new List<CanonicalValue>
        {
            new() { EntityId = assetId, Key = MetadataFieldConstants.Title, Value = title, LastScoredAt = DateTimeOffset.UtcNow },
        };
        if (qid is not null)
        {
            scalars.Add(new CanonicalValue { EntityId = assetId, Key = BridgeIdKeys.WikidataQid, Value = qid, LastScoredAt = DateTimeOffset.UtcNow });
        }

        await _canonicals.UpsertBatchAsync(scalars);
        await _arrays.SetValuesAsync(
            assetId,
            MetadataFieldConstants.Author,
            [new CanonicalArrayEntry { Ordinal = 0, Value = author }]);

        var jobId = Guid.Empty;
        if (jobState is { } state)
        {
            jobId = Guid.NewGuid();
            await _jobs.CreateAsync(new IdentityJob
            {
                Id = jobId,
                EntityId = assetId,
                EntityType = "MediaAsset",
                MediaType = mediaType.ToString(),
                State = state.ToString(),
            });
        }

        return new SeededItem(workId, assetId, jobId);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "config", "pipelines.json")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Could not find the repository config folder.");
    }

    // ── Spies ─────────────────────────────────────────────────────────────────

    private sealed class CapturingLogger : ILogger<WikidataBridgeWorker>
    {
        private readonly List<string> _lines = [];

        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (_lines)
                {
                    return _lines.ToList();
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_lines)
            {
                _lines.Add($"[{logLevel}] {formatter(state, exception)}");
            }
        }
    }

    private sealed class RecordingOperationTracker : IMediaOperationTracker
    {
        private readonly List<string> _events = [];

        public IReadOnlyList<string> Events
        {
            get
            {
                lock (_events)
                {
                    return _events.ToList();
                }
            }
        }

        private void Record(string line)
        {
            lock (_events)
            {
                _events.Add(line);
            }
        }

        public Task<MediaOperation> EnsureQueuedAsync(MediaOperation operation, CancellationToken ct = default)
        {
            Record($"ensure:{operation.OperationType}/{operation.Stage}");
            return Task.FromResult(operation);
        }

        public Task UpdateStageAsync(Guid operationId, string stage, int? progressPercent = null, string? message = null, object? detail = null, CancellationToken ct = default)
        {
            Record($"stage:{stage}:{progressPercent}:{message}");
            return Task.CompletedTask;
        }

        public Task MarkSucceededAsync(Guid operationId, string? resultSummary = null, object? detail = null, CancellationToken ct = default)
        {
            Record($"succeeded:{resultSummary}");
            return Task.CompletedTask;
        }

        public Task MarkNoResultAsync(Guid operationId, string? reason = null, object? detail = null, CancellationToken ct = default)
        {
            Record($"noresult:{reason}");
            return Task.CompletedTask;
        }

        public Task MarkMissingConfirmedAsync(Guid operationId, string? reason = null, object? detail = null, CancellationToken ct = default)
        {
            Record($"missing:{reason}");
            return Task.CompletedTask;
        }

        public Task MarkBlockedAsync(Guid operationId, string reason, object? detail = null, CancellationToken ct = default)
        {
            Record($"blocked:{reason}");
            return Task.CompletedTask;
        }

        public Task MarkFailedAsync(Guid operationId, Exception exception, bool terminal, CancellationToken ct = default)
        {
            Record($"failed:terminal={terminal}:{exception.Message}");
            return Task.CompletedTask;
        }

        public Task ReportProgressAsync(Guid operationId, int itemsTotal, int itemsCompleted, int itemsFailed, int progressPercent, TimeSpan? extendLease = null, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    /// <summary>A bridge-ID store whose batch read fails, as when the data store is unavailable while a batch loads its context.</summary>
    private sealed class BridgeIdsThatFailToLoad(IBridgeIdRepository inner) : IBridgeIdRepository
    {
        public Task<IReadOnlyList<BridgeIdEntry>> GetByEntityAsync(Guid entityId, CancellationToken ct = default) => inner.GetByEntityAsync(entityId, ct);

        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<BridgeIdEntry>>> GetByEntitiesAsync(IReadOnlyList<Guid> entityIds, CancellationToken ct = default) =>
            throw new InvalidOperationException("bridge id store down");

        public Task<BridgeIdEntry?> FindAsync(Guid entityId, string idType, CancellationToken ct = default) => inner.FindAsync(entityId, idType, ct);

        public Task<IReadOnlyList<BridgeIdEntry>> FindByValueAsync(string idType, string idValue, CancellationToken ct = default) => inner.FindByValueAsync(idType, idValue, ct);

        public Task UpsertAsync(BridgeIdEntry entry, CancellationToken ct = default) => inner.UpsertAsync(entry, ct);

        public Task UpsertBatchAsync(IReadOnlyList<BridgeIdEntry> entries, CancellationToken ct = default) => inner.UpsertBatchAsync(entries, ct);

        public Task DeleteByEntityAsync(Guid entityId, CancellationToken ct = default) => inner.DeleteByEntityAsync(entityId, ct);
    }

    /// <summary>A timeline store that cannot be written, so the step that records the resolved identity throws.</summary>
    private sealed class TimelineThatFailsToRecord(IEntityTimelineRepository inner) : IEntityTimelineRepository
    {
        public Task InsertEventAsync(EntityEvent evt, CancellationToken ct = default) => throw new InvalidOperationException("timeline store down");

        public Task InsertEventsAsync(IReadOnlyList<EntityEvent> events, CancellationToken ct = default) => throw new InvalidOperationException("timeline store down");

        public Task<IReadOnlyList<EntityEvent>> GetEventsByEntityAsync(Guid entityId, CancellationToken ct = default) => inner.GetEventsByEntityAsync(entityId, ct);

        public Task<IReadOnlyList<EntityEvent>> GetCurrentPipelineStateAsync(Guid entityId, CancellationToken ct = default) => inner.GetCurrentPipelineStateAsync(entityId, ct);

        public Task InsertFieldChangesAsync(IReadOnlyList<EntityFieldChange> changes, CancellationToken ct = default) => inner.InsertFieldChangesAsync(changes, ct);

        public Task<IReadOnlyList<EntityFieldChange>> GetFieldChangesByEventAsync(Guid eventId, CancellationToken ct = default) => inner.GetFieldChangesByEventAsync(eventId, ct);

        public Task<IReadOnlyDictionary<Guid, EntityEvent>> GetLatestStage2EventsAsync(IReadOnlyList<Guid> entityIds, CancellationToken ct = default) => inner.GetLatestStage2EventsAsync(entityIds, ct);

        public Task<int> CullOldEventsAsync(TimeSpan retention, CancellationToken ct = default) => inner.CullOldEventsAsync(retention, ct);

        public Task DeleteByEntityAsync(Guid entityId, CancellationToken ct = default) => inner.DeleteByEntityAsync(entityId, ct);
    }

    private sealed class BlockingLookupGuard : IExternalLookupGuard
    {
        public bool BlocksLibrary(string? libraryId) => true;

        public IReadOnlyCollection<string> GetBlockedLibraryIds() => [];

        public Task<bool> BlocksEntityAsync(Guid entityId, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly object _gate = new();
        private readonly List<string> _urls = [];

        public IReadOnlyList<string> Urls
        {
            get
            {
                lock (_gate)
                {
                    return _urls.ToList();
                }
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _urls.Add(request.RequestUri?.ToString() ?? string.Empty);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class RecordingHttpClientFactory(RecordingHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class NoOpEventPublisher : IEventPublisher
    {
        public Task PublishAsync<TPayload>(string eventName, TPayload payload, CancellationToken ct = default)
            where TPayload : notnull
            => Task.CompletedTask;
    }

    private sealed class NoOpAutoOrganizeService : IAutoOrganizeService
    {
        public Task TryAutoOrganizeAsync(Guid assetId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<AssetRefilePlan> PlanRefileAsync(Guid assetId, AssetRefilePlacement? placement, CancellationToken ct = default)
            => Task.FromResult(AssetRefilePlan.Of(AssetRefileDisposition.AlreadyFits, string.Empty));

        public Task<AssetRefileOutcome> RefileAsync(Guid assetId, CancellationToken ct = default)
            => Task.FromResult(new AssetRefileOutcome(AssetRefileOutcomeKind.AlreadyFits, AssetRefileDisposition.AlreadyFits, string.Empty, null));
    }

    private sealed class FixedScoringEngine : IScoringEngine
    {
        public Task<ScoringResult> ScoreEntityAsync(ScoringContext context, CancellationToken ct = default)
            => Task.FromResult(new ScoringResult
            {
                EntityId = context.EntityId,
                OverallConfidence = 0.9,
                ScoredAt = DateTimeOffset.UtcNow,
                FieldScores = [],
            });
    }
}
