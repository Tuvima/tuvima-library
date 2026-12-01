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
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using MediaEngine.Providers.Workers;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Providers.Tests;

/// <summary>
/// Pins what the retail matcher does through its public surface (health pass WP20 part 2, D8): the order of the job's states, the
/// wording and level of what it logs, what it writes to the data store and what it hands on, for the paths the split moves between parts
/// (a book accepted, left ambiguous or not found, a provider that fails, a step that throws, no provider enabled, a TV file naming
/// several episodes, a music track). They were written and passed on the single-file matcher first, and pass unchanged after the split.
/// The real worker runs against a real temp SQLite data store and hand-written providers.
/// </summary>
public sealed class RetailMatchWorkerPinTests : IDisposable
{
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
    private readonly ConfigurationDirectoryLoader _config;
    private readonly StageOutcomeFactory _outcomes;
    private readonly TimelineRecorder _timeline;
    private readonly CapturingLogger _log = new();

    public RetailMatchWorkerPinTests()
    {
        DapperConfiguration.Configure();
        _tempRoot = Path.Combine(Path.GetTempPath(), $"tuvima_retail_pins_{Guid.NewGuid():N}");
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
        _timeline = new TimelineRecorder(_timelineRows);
    }

    public void Dispose()
    {
        try { _db.Dispose(); } catch (Exception) { /* temp store: cleanup is best effort */ }
        try { Directory.Delete(_tempRoot, recursive: true); } catch (Exception) { /* best effort */ }
    }

    [Fact]
    public async Task ABookAccepted_MovesThroughSearchingToMatched_WritesItsClaimsAndIds_AndLogsEachStepByName()
    {
        var book = await SeedAssetAsync(MediaType.Books, "Dune.epub");
        var provider = new StubRetailProvider("apple_api", WellKnownProviders.AppleApi)
        {
            Claims =
            [
                new ProviderClaim(MetadataFieldConstants.Title, "Dune", 0.95),
                new ProviderClaim(MetadataFieldConstants.Author, "Frank Herbert", 0.95),
                new ProviderClaim(BridgeIdKeys.Isbn, "9780441172719", 0.95),
            ],
        };
        var job = await QueueAsync(book, "Books");

        var processed = await RunWorkerAsync([provider], new FixedRetailScoring(0.99));

        Assert.Equal(1, processed);
        var stored = (await _jobs.GetByIdAsync(job))!;
        Assert.Equal(nameof(IdentityJobState.RetailMatched), stored.State);
        var candidate = Assert.Single(await new RetailCandidateRepository(_db).GetByJobAsync(job));
        Assert.Equal("AutoAccepted", candidate.Outcome);
        Assert.Equal("apple_api", candidate.ProviderName);
        Assert.Equal(stored.SelectedCandidateId, candidate.Id);
        Assert.Contains(await _claims.GetByEntityAsync(book.AssetId), claim => claim.ClaimKey == MetadataFieldConstants.Title && claim.ClaimValue == "Dune");
        Assert.Contains(
            (await _bridgeIds.GetByEntityAsync(book.AssetId)).Concat(await _bridgeIds.GetByEntityAsync(book.WorkId)),
            entry => entry.IdType == BridgeIdKeys.Isbn && entry.IdValue == "9780441172719");
        Assert.Contains(
            await _canonicals.GetByEntityAsync(book.AssetId),
            value => value.Key == MetadataFieldConstants.IdentityProvider && value.Value == "apple_api");
        Assert.Contains(await _timelineRows.GetEventsByEntityAsync(book.AssetId), row => row.EventType == "retail_matched");

        var lines = _log.Lines;
        Assert.Contains(
            $"[Information] Retail search: apple_api for entity {book.AssetId} (Books) with title 'Some Title', show '(null)', season (null), episode (null)",
            lines);
        Assert.Contains(
            $"[Information] Retail match found for entity {book.AssetId}: 'Dune' from apple_api (score: 0.99)",
            lines);
        // The claim write is handed this worker's logger, so its own lines land under the same name.
        Assert.Contains(
            lines,
            line => line.StartsWith($"[Debug] Lineage write: 2 parent-scope + 2 self-scope claim(s) for asset {book.AssetId} ", StringComparison.Ordinal));
        // The post-match step has no pipeline service in this test, so it is reported and the pipeline carries on.
        Assert.Contains(lines, line => line.StartsWith($"[Warning] Post-retail organization failed for entity {book.AssetId}", StringComparison.Ordinal));
        Assert.True(
            lines.ToList().FindIndex(line => line.StartsWith("[Information] Retail search:", StringComparison.Ordinal))
                < lines.ToList().FindIndex(line => line.StartsWith("[Information] Retail match found", StringComparison.Ordinal)),
            "the search is announced before the match");
    }

    [Fact]
    public async Task ABookTheEngineIsUnsureOf_GoesToNeedsReview_AndLogsAnAmbiguousMatch()
    {
        var book = await SeedAssetAsync(MediaType.Books, "Dune.epub");
        var provider = new StubRetailProvider("apple_api", WellKnownProviders.AppleApi)
        {
            Claims =
            [
                new ProviderClaim(MetadataFieldConstants.Title, "Dune", 0.95),
                new ProviderClaim(MetadataFieldConstants.Author, "Some Author", 0.95),
            ],
        };
        var job = await QueueAsync(book, "Books");

        await RunWorkerAsync([provider], new FixedRetailScoring(0.75));

        var stored = (await _jobs.GetByIdAsync(job))!;
        Assert.Equal(nameof(IdentityJobState.RetailMatchedNeedsReview), stored.State);
        Assert.NotNull(stored.SelectedCandidateId);
        Assert.Single(await _reviews.GetPendingByEntityAsync(book.AssetId));
        Assert.Contains($"[Information] Retail match ambiguous for entity {book.AssetId}: 'Dune' (score: 0.75)", _log.Lines);
        Assert.Contains(await _timelineRows.GetEventsByEntityAsync(book.AssetId), row => row.EventType == "retail_matched");
    }

    [Fact]
    public async Task ABookWithNoAnswer_EndsInRetailNoMatch_AndLogsHowManyCandidatesWereEvaluated()
    {
        var book = await SeedAssetAsync(MediaType.Books, "Dune.epub");
        var provider = new StubRetailProvider("apple_api", WellKnownProviders.AppleApi);
        var job = await QueueAsync(book, "Books");

        await RunWorkerAsync([provider], new FixedRetailScoring(0.0));

        Assert.Equal(nameof(IdentityJobState.RetailNoMatch), (await _jobs.GetByIdAsync(job))!.State);
        Assert.Empty(await new RetailCandidateRepository(_db).GetByJobAsync(job));
        Assert.Contains(
            $"[Information] No retail match for entity {book.AssetId} — 0 candidates evaluated, best score: 0.00",
            _log.Lines);
        Assert.Contains(await _timelineRows.GetEventsByEntityAsync(book.AssetId), row => row.EventType == "retail_no_match");
        Assert.Single(await _reviews.GetPendingByEntityAsync(book.AssetId));
    }

    [Fact]
    public async Task AJobWhoseMediaTypeHasNoEnabledProvider_StaysQueuedWithARetryAndAWarning()
    {
        var book = await SeedAssetAsync(MediaType.Books, "Dune.epub");
        var job = await QueueAsync(book, "Books");

        await RunWorkerAsync([], new FixedRetailScoring(0.99));

        var stored = (await _jobs.GetByIdAsync(job))!;
        Assert.Equal(nameof(IdentityJobState.Queued), stored.State);
        Assert.Equal("No enabled retail provider is configured for media type 'Books'.", stored.LastError);
        Assert.NotNull(stored.NextRetryAt);
        Assert.Contains(
            $"[Warning] RetailMatchWorker: No enabled retail provider is configured for media type 'Books'. Entity {book.AssetId} will stay queued instead of becoming no-match.",
            _log.Lines);
    }

    [Fact]
    public async Task AProviderThatIsDown_RollsTheAttemptBack_AndKeepsTheJobWaitingWithoutANoMatch()
    {
        var book = await SeedAssetAsync(MediaType.Books, "Dune.epub");
        var provider = new StubRetailProvider("apple_api", WellKnownProviders.AppleApi)
        {
            Failure = new HttpRequestException("provider down"),
        };
        var job = await QueueAsync(book, "Books");

        await RunWorkerAsync([provider], new FixedRetailScoring(0.99));

        var stored = (await _jobs.GetByIdAsync(job))!;
        Assert.Equal(nameof(IdentityJobState.Queued), stored.State);
        Assert.Equal("Waiting for provider: retail lookup failed for 1 provider(s); retrying before no-match classification.", stored.LastError);
        Assert.NotNull(stored.NextRetryAt);
        Assert.Contains(
            $"[Warning] Provider apple_api failed for entity {book.AssetId}; the attempt was rolled back and will be retried",
            _log.Lines);
        Assert.Contains(
            $"[Warning] RetailMatchWorker: Waiting for provider: retail lookup failed for 1 provider(s); retrying before no-match classification. Entity {book.AssetId}; candidates evaluated: 0, best score: 0.00",
            _log.Lines);
        Assert.Empty(await _reviews.GetPendingByEntityAsync(book.AssetId));
    }

    [Fact]
    public async Task AStepThatThrowsOutsideTheProviderLoop_IsLoggedAsAJobFailure_AndTheJobIsScheduledForRetry()
    {
        var book = await SeedAssetAsync(MediaType.Books, "Dune.epub");
        var provider = new StubRetailProvider("apple_api", WellKnownProviders.AppleApi)
        {
            Claims =
            [
                new ProviderClaim(MetadataFieldConstants.Title, "Dune", 0.95),
                new ProviderClaim(MetadataFieldConstants.Author, "Frank Herbert", 0.95),
            ],
        };
        var job = await QueueAsync(book, "Books");

        await RunWorkerAsync([provider], new FixedRetailScoring(0.99), candidates: new ThrowingCandidateRepository());

        var stored = (await _jobs.GetByIdAsync(job))!;
        Assert.Equal(nameof(IdentityJobState.Queued), stored.State);
        Assert.Contains("candidate store down", stored.LastError);
        Assert.Contains(
            $"[Error] RetailMatchWorker failed for job {job} (entity {book.AssetId})",
            _log.Lines);
        Assert.DoesNotContain(_log.Lines, line => line.StartsWith("[Information] Retail match found", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ATvFileNamingTwoEpisodes_WhoseRangeCannotBeVerified_GoesToNeedsReviewWithTheReasonLogged()
    {
        var episode = await SeedAssetAsync(MediaType.TV, "Show.S01E01E02.mkv");
        await _canonicals.UpsertBatchAsync(
        [
            new CanonicalValue { EntityId = episode.AssetId, Key = MetadataFieldConstants.ShowName, Value = "Fixture Show", LastScoredAt = DateTimeOffset.UtcNow },
            new CanonicalValue { EntityId = episode.AssetId, Key = MetadataFieldConstants.SeasonNumber, Value = "1", LastScoredAt = DateTimeOffset.UtcNow },
            new CanonicalValue { EntityId = episode.AssetId, Key = MetadataFieldConstants.EpisodeNumber, Value = "1", LastScoredAt = DateTimeOffset.UtcNow },
            new CanonicalValue { EntityId = episode.AssetId, Key = MetadataFieldConstants.EpisodeEnd, Value = "2", LastScoredAt = DateTimeOffset.UtcNow },
        ]);
        var provider = new StubRetailProvider("tvdb", WellKnownProviders.Tvdb)
        {
            Claims =
            [
                new ProviderClaim(MetadataFieldConstants.Title, "Pilot", 0.95),
                new ProviderClaim(MetadataFieldConstants.Author, "Fixture Show", 0.95),
            ],
        };
        var job = await QueueAsync(episode, "TV");

        await RunWorkerAsync([provider], new FixedRetailScoring(0.99));

        var stored = (await _jobs.GetByIdAsync(job))!;
        Assert.Equal(nameof(IdentityJobState.RetailMatchedNeedsReview), stored.State);
        Assert.Contains(
            "[Information] TV: grouping 1 episode(s) into 1 show/season group(s) for retail match",
            _log.Lines);
        Assert.Contains(
            _log.Lines,
            line => line.StartsWith($"[Information] TV multi-episode file for entity {episode.AssetId} needs review: ", StringComparison.Ordinal));
        Assert.Contains(
            $"[Information] TV: multi-episode file {episode.AssetId} has no TheTVDB series id, so its range cannot be verified (only TheTVDB is supported)",
            _log.Lines);
    }

    [Fact]
    public async Task ASingleTvEpisodeAccepted_IsMatched_AndTheWholeSeasonGroupIsAnnounced()
    {
        var episode = await SeedAssetAsync(MediaType.TV, "Show.S01E01.mkv");
        await _canonicals.UpsertBatchAsync(
        [
            new CanonicalValue { EntityId = episode.AssetId, Key = MetadataFieldConstants.ShowName, Value = "Fixture Show", LastScoredAt = DateTimeOffset.UtcNow },
            new CanonicalValue { EntityId = episode.AssetId, Key = MetadataFieldConstants.SeasonNumber, Value = "1", LastScoredAt = DateTimeOffset.UtcNow },
            new CanonicalValue { EntityId = episode.AssetId, Key = MetadataFieldConstants.EpisodeNumber, Value = "1", LastScoredAt = DateTimeOffset.UtcNow },
        ]);
        var provider = new StubRetailProvider("tvdb", WellKnownProviders.Tvdb)
        {
            Claims =
            [
                new ProviderClaim(MetadataFieldConstants.Title, "Pilot", 0.95),
                new ProviderClaim(MetadataFieldConstants.Author, "Fixture Show", 0.95),
            ],
        };
        var job = await QueueAsync(episode, "TV");

        await RunWorkerAsync([provider], new FixedRetailScoring(0.99));

        Assert.Equal(nameof(IdentityJobState.RetailMatched), (await _jobs.GetByIdAsync(job))!.State);
        Assert.Contains(
            "[Information] TV: grouping 1 episode(s) into 1 show/season group(s) for retail match",
            _log.Lines);
        Assert.Contains(
            $"[Information] Retail match found for entity {episode.AssetId}: 'Pilot' from tvdb (score: 0.99)",
            _log.Lines);
    }

    [Fact]
    public async Task ATvFileWhenOnlyTmdbIsEnabled_StaysQueued_BecauseTvIdentityIsTvdbOnly()
    {
        var episode = await SeedAssetAsync(MediaType.TV, "Show.S01E01.mkv");
        var provider = new StubRetailProvider("tmdb", WellKnownProviders.Tmdb);
        var job = await QueueAsync(episode, "TV");

        await RunWorkerAsync([provider], new FixedRetailScoring(0.99));

        Assert.Equal(nameof(IdentityJobState.Queued), (await _jobs.GetByIdAsync(job))!.State);
        Assert.Empty(provider.Entities);
        Assert.Contains(
            $"[Warning] RetailMatchWorker: No enabled retail provider is configured for media type 'TV'. Entity {episode.AssetId} will stay queued instead of becoming no-match.",
            _log.Lines);
    }

    [Fact]
    public async Task AMusicTrackWithoutAnAppleFirstPipeline_IsMatchedOnItsOwn_NotAsPartOfAnAlbumGroup()
    {
        var track = await SeedAssetAsync(MediaType.Music, "Track.flac");
        var provider = new StubRetailProvider("musicbrainz", WellKnownProviders.MusicBrainz)
        {
            Claims =
            [
                new ProviderClaim(MetadataFieldConstants.Title, "Some Title", 0.95),
                new ProviderClaim(MetadataFieldConstants.Author, "Some Author", 0.95),
            ],
        };
        var job = await QueueAsync(track, "Music");

        await RunWorkerAsync([provider], new FixedRetailScoring(0.99));

        // Only one of the two routes is taken, and the log says which.
        var grouped = _log.Lines.Contains("[Information] Music: grouping 1 track(s) into 1 album group(s) for retail match");
        var ranked = _log.Lines.Contains("[Information] Music: configured Stage 1 provider order does not start with apple_api; using ranked provider pipeline for 1 track(s)");
        Assert.True(grouped ^ ranked, "exactly one music route is announced");
        Assert.Contains(provider.Entities, entity => entity == track.AssetId);
    }

    [Fact]
    public async Task Polling_LeasesAndReportsTheNumberOfJobsLeased_EvenWhenTheyAreAllSetAside()
    {
        var first = await SeedAssetAsync(MediaType.Books, "One.epub");
        var second = await SeedAssetAsync(MediaType.Books, "Two.epub");
        await QueueAsync(first, "Books");
        await QueueAsync(second, "Books");

        var processed = await RunWorkerAsync([], new FixedRetailScoring(0.99));

        Assert.Equal(2, processed);
        Assert.Equal(2, _log.Lines.Count(line => line.StartsWith("[Warning] RetailMatchWorker: No enabled retail provider", StringComparison.Ordinal)));
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private async Task<int> RunWorkerAsync(
        IEnumerable<IExternalMetadataProvider> providers,
        IRetailMatchScoringService scoring,
        IRetailCandidateRepository? candidates = null)
    {
        var worker = PipelineWorkerFactory.RetailMatch(
            _jobs,
            candidates ?? new RetailCandidateRepository(_db),
            _outcomes,
            _timeline,
            providers,
            scoring,
            _claims,
            _canonicals,
            new FixedScoringEngine(),
            _config,
            _bridgeIds,
            _works,
            new WorkClaimRouter(),
            new ThrowingHttpClientFactory(),
            null!,
            _log,
            arrayRepo: _arrays);
        return await worker.PollAsync(CancellationToken.None);
    }

    private async Task<Guid> QueueAsync(SeededAsset asset, string mediaType)
    {
        var id = Guid.NewGuid();
        await _jobs.CreateAsync(new IdentityJob
        {
            Id = id,
            EntityId = asset.AssetId,
            EntityType = "MediaAsset",
            MediaType = mediaType,
            State = nameof(IdentityJobState.Queued),
        });
        return id;
    }

    private async Task<SeededAsset> SeedAssetAsync(MediaType mediaType, string fileName)
    {
        var workId = await _works.InsertStandaloneAsync(mediaType);
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var path = Path.Combine(_tempRoot, fileName);
        await File.WriteAllTextAsync(path, "media");
        using (var conn = _db.CreateConnection())
        {
            conn.Execute(
                "INSERT INTO editions (id, work_id, format_label) VALUES (@editionId, @workId, 'Test')",
                new { editionId, workId });
            conn.Execute(
                "INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, status) VALUES (@assetId, @editionId, @hash, @path, 'Normal')",
                new { assetId, editionId, hash = Guid.NewGuid().ToString("N"), path });
        }

        await _canonicals.UpsertBatchAsync(
        [
            new CanonicalValue { EntityId = assetId, Key = "title", Value = "Some Title", LastScoredAt = DateTimeOffset.UtcNow },
        ]);
        await _arrays.SetValuesAsync(assetId, "author", [new CanonicalArrayEntry { Ordinal = 0, Value = "Some Author" }]);
        return new SeededAsset(workId, assetId);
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

    private sealed record SeededAsset(Guid WorkId, Guid AssetId);

    // ── Spies ─────────────────────────────────────────────────────────────────

    private sealed class CapturingLogger : ILogger<RetailMatchWorker>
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

    private sealed class StubRetailProvider(string name, Guid providerId) : IExternalMetadataProvider
    {
        private readonly List<Guid> _entities = [];

        public IReadOnlyList<ProviderClaim> Claims { get; init; } = [];

        public Exception? Failure { get; init; }

        public IReadOnlyList<Guid> Entities => _entities.ToList();

        public string Name => name;
        public ProviderDomain Domain => ProviderDomain.Universal;
        public IReadOnlyList<string> CapabilityTags => [];
        public Guid ProviderId => providerId;
        public bool CanHandle(MediaType mediaType) => true;
        public bool CanHandle(EntityType entityType) => true;

        public Task<IReadOnlyList<ProviderClaim>> FetchAsync(ProviderLookupRequest request, CancellationToken ct = default)
        {
            _entities.Add(request.EntityId);
            return Failure is null ? Task.FromResult(Claims) : Task.FromException<IReadOnlyList<ProviderClaim>>(Failure);
        }
    }

    private sealed class FixedRetailScoring(double composite) : IRetailMatchScoringService
    {
        public FieldMatchScores ScoreCandidate(
            IReadOnlyDictionary<string, string> fileHints,
            string? candidateTitle,
            string? candidateAuthor,
            string? candidateYear,
            MediaType mediaType,
            MatchTierConfig? matchTiers = null,
            CandidateExtendedMetadata? extendedMetadata = null,
            double structuralBonus = 0.0)
            => new() { TitleScore = composite, AuthorScore = composite, YearScore = 0.0, FormatScore = 1.0, CompositeScore = composite };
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

    private sealed class ThrowingCandidateRepository : IRetailCandidateRepository
    {
        public Task InsertBatchAsync(IReadOnlyList<RetailMatchCandidate> candidates, CancellationToken ct = default)
            => throw new InvalidOperationException("candidate store down");

        public Task<IReadOnlyList<RetailMatchCandidate>> GetByJobAsync(Guid jobId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RetailMatchCandidate>>([]);

        public Task<RetailMatchCandidate?> GetByIdAsync(Guid candidateId, CancellationToken ct = default)
            => Task.FromResult<RetailMatchCandidate?>(null);
    }

    private sealed class NoOpEventPublisher : IEventPublisher
    {
        public Task PublishAsync<TPayload>(string eventName, TPayload payload, CancellationToken ct = default)
            where TPayload : notnull
            => Task.CompletedTask;
    }

    private sealed class ThrowingHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
            => throw new NotSupportedException($"CreateClient('{name}') should not be called by these pins.");
    }
}
