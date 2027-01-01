using Dapper;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Providers.Services;
using MediaEngine.Providers.Workers;
using MediaEngine.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Providers.Tests;

public sealed class FictionalEntityWorkerTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly DatabaseConnection _db;
    private readonly WorkRepository _workRepo;
    private readonly MediaAssetRepository _assetRepo;
    private readonly CanonicalValueRepository _canonicalRepo;
    private readonly CanonicalValueArrayRepository _canonicalArrayRepo;
    private readonly FictionalEntityRepository _fictionalEntityRepo;

    public FictionalEntityWorkerTests()
    {
        DapperConfiguration.Configure();

        _tempRoot = Path.Combine(Path.GetTempPath(), $"tuvima_stage3_worker_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);

        _db = new DatabaseConnection(Path.Combine(_tempRoot, "library.db"));
        _db.InitializeSchema();
        _db.RunStartupChecks();

        _workRepo = new WorkRepository(_db);
        _assetRepo = new MediaAssetRepository(_db);
        _canonicalRepo = new CanonicalValueRepository(_db);
        _canonicalArrayRepo = new CanonicalValueArrayRepository(_db);
        _fictionalEntityRepo = new FictionalEntityRepository(_db);
    }

    public void Dispose()
    {
        try { _db.Dispose(); } catch { }
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Fact]
    public async Task EnrichAsync_UsesParentWorkCanonicals_ToCreateEntitiesAndWorkLinks()
    {
        var showWorkId = await _workRepo.InsertParentAsync(MediaType.TV, "tv:the-expanse", null, null);
        var seasonWorkId = await _workRepo.InsertChildAsync(MediaType.TV, showWorkId, 1);
        var episodeWorkId = await _workRepo.InsertChildAsync(MediaType.TV, seasonWorkId, 2);
        var assetId = await SeedAssetForExistingWorkAsync(episodeWorkId, Path.Combine("TV", "The Expanse", "Season 01", "The Expanse - S01E02.mkv"));

        await SeedCanonicalsAsync(
            showWorkId,
            (MetadataFieldConstants.Title, "The Expanse"),
            ("wikidata_qid", "QSHOW"));
        await _canonicalArrayRepo.SetValuesAsync(showWorkId, MetadataFieldConstants.FictionalUniverse,
        [
            new CanonicalArrayEntry { Ordinal = 0, Value = "The Expanse universe", ValueQid = "QUNIVERSE" },
        ]);
        await _canonicalArrayRepo.SetValuesAsync(showWorkId, MetadataFieldConstants.Characters,
        [
            new CanonicalArrayEntry { Ordinal = 0, Value = "James Holden", ValueQid = "QCHAR1" },
            new CanonicalArrayEntry { Ordinal = 1, Value = "Chrisjen Avasarala", ValueQid = "QCHAR2" },
        ]);
        await _canonicalArrayRepo.SetValuesAsync(showWorkId, MetadataFieldConstants.NarrativeLocation,
        [
            new CanonicalArrayEntry { Ordinal = 0, Value = "Rocinante", ValueQid = "QLOC1" },
        ]);
        await _canonicalArrayRepo.SetValuesAsync(showWorkId, MetadataFieldConstants.NarrativeEvent,
        [
            new CanonicalArrayEntry { Ordinal = 0, Value = "The Canterbury incident", ValueQid = "QEVENT1" },
        ]);
        await _canonicalArrayRepo.SetValuesAsync(showWorkId, MetadataFieldConstants.NarrativeObject,
        [
            new CanonicalArrayEntry { Ordinal = 0, Value = "The protomolecule", ValueQid = "QOBJECT1" },
        ]);

        var harvesting = new RecordingMetadataHarvestingService();
        var resolver = new NarrativeRootResolver(
            _canonicalRepo,
            _canonicalArrayRepo,
            new NarrativeRootRepository(_db),
            new CollectionRepository(_db),
            new QidLabelRepository(_db),
            new SystemActivityRepository(_db),
            NullLogger<NarrativeRootResolver>.Instance);
        var recursiveService = new RecursiveFictionalEntityService(
            _fictionalEntityRepo,
            harvesting,
            NullLogger<RecursiveFictionalEntityService>.Instance);
        var worker = new FictionalEntityWorker(
            resolver,
            recursiveService,
            _canonicalRepo,
            _canonicalArrayRepo,
            _workRepo,
            NullLogger<FictionalEntityWorker>.Instance, new VaultLibraryRepository(_db));

        await worker.EnrichAsync(assetId, "QSHOW", CancellationToken.None);

        Assert.Equal(5, await _fictionalEntityRepo.CountAsync());

        var linkedEntities = await _fictionalEntityRepo.GetByWorkQidAsync("QSHOW");
        Assert.Equal(5, linkedEntities.Count);
        Assert.Contains(linkedEntities, entity => entity.WikidataQid == "QCHAR1");
        Assert.Contains(linkedEntities, entity => entity.WikidataQid == "QCHAR2");
        Assert.Contains(linkedEntities, entity => entity.WikidataQid == "QLOC1");
        Assert.Contains(linkedEntities, entity => entity.WikidataQid == "QEVENT1" && entity.EntitySubType == FictionalEntityType.Event);
        Assert.Contains(linkedEntities, entity => entity.WikidataQid == "QOBJECT1" && entity.EntitySubType == FictionalEntityType.Object);

        Assert.Equal(5, harvesting.Requests.Count);
        Assert.All(harvesting.Requests, request => Assert.Equal(MediaType.Unknown, request.MediaType));
    }

    [Fact]
    public async Task MultiFileBook_UsesUnambiguousIdentity_AndPreservesLockedMatches()
    {
        var parent = await _workRepo.InsertParentAsync(MediaType.Audiobooks, "series:test", null, null);
        var book = await _workRepo.InsertChildAsync(MediaType.Audiobooks, parent, 1);
        var first = await SeedAssetForExistingWorkAsync(book, "part1.m4b");
        var last = await SeedAssetForExistingWorkAsync(book, "part2.m4b");
        using var conn = _db.CreateConnection();
        string? Identity() => conn.QuerySingle<string?>("SELECT wikidata_qid FROM works WHERE id=@book", new { book });
        await SeedCanonicalsAsync(last, ("wikidata_qid", "Q123"));
        Assert.Equal("Q123", Identity());
        await SeedCanonicalsAsync(first, ("wikidata_qid", "Q456"));
        Assert.Null(Identity());
        await _canonicalRepo.DeleteByKeyAsync(first, "wikidata_qid");
        Assert.Equal("Q123", Identity());
        conn.Execute("UPDATE works SET wikidata_rejected_qids_json='[\"Q123\"]' WHERE id=@book", new { book });
        await SeedCanonicalsAsync(last, ("wikidata_qid", "Q123"));
        Assert.Null(Identity());
        conn.Execute("UPDATE works SET wikidata_rejected_qids_json='[]' WHERE id=@book", new { book });
        await SeedCanonicalsAsync(last, ("wikidata_qid_scope", "edition"));
        Assert.Null(Identity());
        conn.Execute("UPDATE works SET wikidata_match_locked=1,wikidata_qid='Q999' WHERE id=@book", new { book });
        await _canonicalRepo.DeleteByKeyAsync(last, "wikidata_qid_scope");
        Assert.Equal("Q999", Identity());
    }

    [Fact]
    public async Task BookAppearanceUsesTheChildAndClassEvidenceCorrectsAParticipant()
    {
        var series = await _workRepo.InsertParentAsync(MediaType.Books, "series:house", null, null);
        var book = await _workRepo.InsertChildAsync(MediaType.Books, series, 1);
        var asset = await SeedAssetForExistingWorkAsync(book, "book.epub");
        await _canonicalArrayRepo.SetValuesAsync(series, "characters", [new() { Value = "Parent only", ValueQid = "Q101" }]);
        await _canonicalArrayRepo.SetValuesAsync(book, "characters", [new() { Value = "A realm", ValueQid = "Q102" }]);
        await _canonicalArrayRepo.SetValuesAsync(book, "fictional_universe", [new() { Value = "World", ValueQid = "Q103" }]);
        var resolver = new NarrativeRootResolver(_canonicalRepo, _canonicalArrayRepo, new NarrativeRootRepository(_db),
            new CollectionRepository(_db), new QidLabelRepository(_db), new SystemActivityRepository(_db),
            NullLogger<NarrativeRootResolver>.Instance);
        var recursive = new RecursiveFictionalEntityService(_fictionalEntityRepo, new RecordingMetadataHarvestingService(),
            NullLogger<RecursiveFictionalEntityService>.Instance);
        var worker = new FictionalEntityWorker(resolver, recursive, _canonicalRepo, _canonicalArrayRepo, _workRepo,
            NullLogger<FictionalEntityWorker>.Instance, new VaultLibraryRepository(_db));
        await worker.EnrichAsync(asset, "Q104", default);
        var item = Assert.Single(await _fictionalEntityRepo.GetByWorkQidAsync("Q104"));
        Assert.Equal("Q102", item.WikidataQid);
        await SeedCanonicalsAsync(item.Id, ("instance_of_qid", "Q1145276::fictional country"));
        Assert.Equal("Location", (await _fictionalEntityRepo.FindByIdAsync(item.Id))!.EntitySubType);
    }

    [Fact]
    public async Task StandaloneReferencesAreTitleScopedAndDoNotCreateAUniverse()
    {
        var work = await _workRepo.InsertStandaloneAsync(MediaType.Books);
        using var conn = _db.CreateConnection();
        conn.Execute("UPDATE works SET wikidata_qid='Q100' WHERE id=@work", new { work });
        var asset = await SeedAssetForExistingWorkAsync(work, "field.epub");
        await SeedCanonicalsAsync(asset, ("wikidata_qid", "Q100"));
        await _canonicalArrayRepo.SetValuesAsync(work, "main_subject", [new() { Value = "Topic", ValueQid = "Q101" }]);
        await _canonicalArrayRepo.SetValuesAsync(work, "characters",
            [new() { Value = "No identity" }, new() { Ordinal = 1, Value = "Invalid", ValueQid = "Question" }]);
        Assert.False(FictionalEntityWorker.HasTitleReferences("Q100", [], await _canonicalArrayRepo.GetAllByEntityAsync(work)));
        await _canonicalArrayRepo.SetValuesAsync(work, "narrative_location", [new() { Value = "Port", ValueQid = "Q102" }]);
        Assert.True(FictionalEntityWorker.HasTitleReferences("Q100", [], await _canonicalArrayRepo.GetAllByEntityAsync(work)));
        var resolver = new NarrativeRootResolver(_canonicalRepo, _canonicalArrayRepo, new NarrativeRootRepository(_db),
            new CollectionRepository(_db), new QidLabelRepository(_db), new SystemActivityRepository(_db),
            NullLogger<NarrativeRootResolver>.Instance);
        var harvesting = new RecordingMetadataHarvestingService();
        var recursive = new RecursiveFictionalEntityService(_fictionalEntityRepo, harvesting,
            NullLogger<RecursiveFictionalEntityService>.Instance);
        var worker = new FictionalEntityWorker(resolver, recursive, _canonicalRepo, _canonicalArrayRepo, _workRepo,
            NullLogger<FictionalEntityWorker>.Instance, new VaultLibraryRepository(_db));
        await worker.EnrichAsync(asset, "Q100", default);
        var location = Assert.Single(await _fictionalEntityRepo.GetByWorkQidAsync("Q100"));
        Assert.Equal("Location", location.EntitySubType);
        Assert.Equal("Q102", location.WikidataQid);
        Assert.Null(location.FictionalUniverseQid);
        Assert.Null(await resolver.ResolveAsync(work));
        Assert.False(Assert.Single(harvesting.Requests).Hints.ContainsKey("universe_qid"));
        await SeedCanonicalsAsync(asset, ("wikidata_qid", "Q999"));
        await worker.EnrichAsync(asset, "Q999", default);
        Assert.Empty(await _fictionalEntityRepo.GetByWorkQidAsync("Q999"));
        conn.Execute("UPDATE works SET wikidata_qid='Q105' WHERE id=@work", new { work });
        await SeedCanonicalsAsync(asset, ("wikidata_qid", "Q105"), ("wikidata_qid_scope", "edition"));
        await worker.EnrichAsync(asset, "Q105", default);
        Assert.Empty(await _fictionalEntityRepo.GetByWorkQidAsync("Q105"));
    }

    [Fact]
    public async Task NarrativeRootResolver_DoesNotPromoteCharacterIdentityToUniverse()
    {
        var workId = await _workRepo.InsertParentAsync(MediaType.Movies, "movie:batman", null, null);
        await SeedCanonicalsAsync(
            workId,
            ("wikidata_qid", "Q200"),
            (MetadataFieldConstants.FictionalUniverse, "Batman"),
            ($"{MetadataFieldConstants.FictionalUniverse}_qid", "Q2695156"));
        await _canonicalArrayRepo.SetValuesAsync(workId, MetadataFieldConstants.Characters,
        [
            new CanonicalArrayEntry { Ordinal = 0, Value = "Batman", ValueQid = "Q2695156" },
        ]);
        var resolver = new NarrativeRootResolver(
            _canonicalRepo,
            _canonicalArrayRepo,
            new NarrativeRootRepository(_db),
            new CollectionRepository(_db),
            new QidLabelRepository(_db),
            new SystemActivityRepository(_db),
            NullLogger<NarrativeRootResolver>.Instance);

        var root = await resolver.ResolveAsync(workId);

        Assert.Null(root);
    }

    private async Task<Guid> SeedAssetForExistingWorkAsync(Guid workId, string relativeFilePath)
    {
        var editionId = Guid.NewGuid();
        var filePath = Path.Combine(_tempRoot, relativeFilePath);
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        await File.WriteAllBytesAsync(filePath, [0, 1, 2]);

        using var conn = _db.CreateConnection();
        await conn.ExecuteAsync(
            "INSERT INTO editions (id, work_id) VALUES (@EditionId, @WorkId);",
            new
            {
                EditionId = editionId,
                WorkId = workId,
            });

        var assetId = Guid.NewGuid();
        await _assetRepo.InsertAsync(new MediaAsset
        {
            Id = assetId,
            EditionId = editionId,
            ContentHash = $"hash_{assetId:N}",
            FilePathRoot = filePath,
            Status = AssetStatus.Normal,
        });

        return assetId;
    }

    [Theory]
    [InlineData("Q123456789", false, FictionalEntityType.Character)]
    [InlineData("Q14514600", false, FictionalEntityType.Organization)]
    [InlineData("Q123456789", true, FictionalEntityType.Organization)]
    public async Task IndividualEvidenceRequiresCorroborationAndRespectsExplicitTypes(string kind, bool manual, string expected)
    {
        var item = new FictionalEntity
        {
            Id = Guid.NewGuid(),
            WikidataQid = "Q2201",
            Label = "Explorer",
            EntitySubType = FictionalEntityType.Organization,
            AddedByUser = manual,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        await _fictionalEntityRepo.CreateAsync(item);
        await SeedCanonicalsAsync(item.Id, ("instance_of_qid", kind), ("father_qid", "Q2202"));
        Assert.Equal(FictionalEntityType.Organization, (await _fictionalEntityRepo.FindByIdAsync(item.Id))!.EntitySubType);
        await SeedCanonicalsAsync(item.Id, ("gender_qid", "Q2203"));
        Assert.Equal(expected, (await _fictionalEntityRepo.FindByIdAsync(item.Id))!.EntitySubType);
    }

    [Fact]
    public async Task OnlyChangesToCurrentNarrationNamesInvalidateCoverage()
    {
        var person = Guid.NewGuid();
        await _fictionalEntityRepo.CreateAsync(new FictionalEntity
        {
            Id = person,
            Label = "Alexandra Diaz",
            WikidataQid = "Q2210",
            EntitySubType = FictionalEntityType.Character,
            FictionalUniverseQid = "Q2200",
            CreatedAt = DateTimeOffset.UtcNow,
        });
        var parent = await _workRepo.InsertParentAsync(MediaType.Books, "series:names", null, null);
        var work = await _workRepo.InsertChildAsync(MediaType.Books, parent, 1);
        var asset = await SeedAssetForExistingWorkAsync(work, "novel.epub");
        var claims = new MetadataClaimRepository(_db);
        var sync = new MediaEngine.Storage.Playback.ReadingSyncRepository(_db);
        const string key = MetadataFieldConstants.NarrationName;
        Task Refresh(bool include) => claims.ReplaceCurrentProviderClaimsAsync(person, WellKnownProviders.Wikidata,
            [key], include ? [new MetadataClaim
            {
                Id = Guid.NewGuid(), EntityId = person, ProviderId = WellKnownProviders.Wikidata,
                ClaimKey = key, ClaimValue = "Ali", Confidence = 1, ClaimedAt = DateTimeOffset.UtcNow,
            }] : []);
        await Refresh(true);
        Assert.Contains((person, "Ali"), sync.NarrationCast("Q2200"));
        using var connection = _db.CreateConnection();
        connection.Execute("INSERT INTO narration_evidence VALUES (@asset,'hash','Q123','Q2200',2,'[]',0)", new { asset });
        await Refresh(true);
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT count(*) FROM narration_evidence"));
        await Refresh(false);
        Assert.DoesNotContain((person, "Ali"), sync.NarrationCast("Q2200"));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT count(*) FROM narration_evidence"));
    }

    private Task SeedCanonicalsAsync(Guid entityId, params (string Key, string Value)[] values)
    {
        return _canonicalRepo.UpsertBatchAsync(values
            .Select(value => new CanonicalValue
            {
                EntityId = entityId,
                Key = value.Key,
                Value = value.Value,
                LastScoredAt = DateTimeOffset.UtcNow,
            })
            .ToList());
    }

    private sealed class RecordingMetadataHarvestingService : IMetadataHarvestingService
    {
        public List<HarvestRequest> Requests { get; } = [];

        public int PendingCount => Requests.Count;

        public ValueTask EnqueueAsync(HarvestRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return ValueTask.CompletedTask;
        }

        public Task ProcessSynchronousAsync(HarvestRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.CompletedTask;
        }
    }
}
