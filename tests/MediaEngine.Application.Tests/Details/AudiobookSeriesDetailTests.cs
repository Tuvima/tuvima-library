using Dapper;
using MediaEngine.Application.Details;
using MediaEngine.Application.ReadModels;
using MediaEngine.Application.ReadServices;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Search;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;

namespace MediaEngine.Application.Tests;

public sealed class AudiobookSeriesDetailTests : IDisposable
{
    private readonly string _dbPath;
    private readonly DatabaseConnection _db;

    public AudiobookSeriesDetailTests()
    {
        DapperConfiguration.Configure();
        _dbPath = Path.Combine(Path.GetTempPath(), $"tuvima_audiobook_series_detail_{Guid.NewGuid():N}.db");
        _db = new DatabaseConnection(_dbPath);
        _db.InitializeSchema();
        _db.RunStartupChecks();
    }

    [Fact]
    public async Task BuildAsync_ResolvesDynamicAudiobookSeriesOnSharedCollectionDetail()
    {
        var rootWorkId = Guid.NewGuid();
        var firstWorkId = Guid.NewGuid();
        var secondWorkId = Guid.NewGuid();
        var firstAssetId = Guid.NewGuid();
        var secondAssetId = Guid.NewGuid();
        var group = new ContentGroupDto
        {
            CollectionId = Guid.NewGuid(),
            RootWorkId = rootWorkId,
            DisplayName = "The Expanse",
            PrimaryMediaType = "Audiobooks",
            Creator = "James S. A. Corey",
            WorkCount = 2,
            PreviewItems =
            [
                new(firstWorkId, "Leviathan Wakes", $"/stream/{firstAssetId:D}/cover", "portrait", "1"),
                new(secondWorkId, "Caliban's War", $"/stream/{secondAssetId:D}/cover", "portrait", "2"),
            ],
        };
        var browse = new FakeCollectionBrowseReadService(
            group,
            [
                new CollectionSystemViewDetailWorkReadModel
                {
                    WorkId = firstWorkId,
                    AssetId = firstAssetId,
                    RootWorkId = rootWorkId,
                    Title = "Leviathan Wakes",
                    Series = "The Expanse",
                    SeriesIndex = "1",
                    Author = "James S. A. Corey",
                    YearValue = "2011",
                    DurationSecondsValue = "72000",
                },
                new CollectionSystemViewDetailWorkReadModel
                {
                    WorkId = secondWorkId,
                    AssetId = secondAssetId,
                    RootWorkId = rootWorkId,
                    Title = "Caliban's War",
                    Series = "The Expanse",
                    SeriesIndex = "2",
                    Author = "James S. A. Corey",
                    YearValue = "2012",
                    DurationSecondsValue = "75600",
                },
            ]);
        var routeId = SystemViewGroupIdentity.CreateId(group, "Audiobooks", "series");
        var composer = new DetailComposerService(
            _db,
            new LibraryItemRepository(_db),
            new PersonRepository(_db),
            new EntityAssetRepository(_db),
            new CanonicalValueArrayRepository(_db),
            new SeriesManifestRepository(_db),
            null!,
            collectionBrowse: browse);

        var detail = await composer.BuildAsync(
            DetailEntityType.Collection,
            routeId,
            DetailPresentationContext.Listen);

        Assert.NotNull(detail);
        Assert.Equal(routeId.ToString("D"), detail.Id);
        Assert.Equal(DetailEntityType.Collection, detail.EntityType);
        Assert.Equal("The Expanse", detail.Title);
        Assert.True(detail.IsAudiobookShelf);
        Assert.Empty(detail.Facts?.Authors ?? []);
        Assert.Empty(detail.ContributorGroups);
        Assert.NotNull(detail.EditorTarget);
        Assert.Equal(rootWorkId.ToString("D"), detail.EditorTarget.EntityId);
        Assert.Equal("StructuralCollection", detail.EditorTarget.EntityKind);

        var items = Assert.Single(detail.MediaGroups).Items;
        Assert.Equal(["Leviathan Wakes", "Caliban's War"], items.Select(item => item.Title));
        Assert.All(items, item => Assert.Equal(DetailEntityType.Audiobook, item.EntityType));
        Assert.All(items, item => Assert.Contains("/details/work/", item.Actions.Single().Route));
        Assert.Equal(("series", "The Expanse", "Audiobooks", "James S. A. Corey"), browse.DetailRequest);
    }

    [Fact]
    public async Task Listen_UsesOnlyAudiobooksForAMixedStructuralSeries()
    {
        var collectionId = Guid.NewGuid();
        using (var connection = _db.CreateConnection())
        {
            connection.Execute("INSERT INTO collections (id, display_name, collection_type) VALUES (@collectionId, 'Mixed', 'Series')", new { collectionId });
            foreach (var mediaType in new[] { "Books", "Audiobooks" })
            {
                var workId = Guid.NewGuid();
                var edition = Guid.NewGuid();
                var asset = Guid.NewGuid();
                connection.Execute("""
                    INSERT INTO works (id, collection_id, media_type, work_kind, curator_state, ordinal_sort)
                    VALUES (@workId, @collectionId, @mediaType, 'standalone', 'accepted', 1.5);
                    INSERT INTO editions (id, work_id) VALUES (@edition, @workId);
                    INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, status)
                    VALUES (@asset, @edition, @mediaType, @mediaType, 'Normal');
                    INSERT INTO canonical_values (entity_id, key, value, last_scored_at)
                    VALUES (@workId, 'title', @mediaType, datetime('now'));
                    """, new { workId, collectionId, mediaType, edition, asset });
            }
        }

        var composer = new DetailComposerService(_db, new LibraryItemRepository(_db),
            new PersonRepository(_db), new EntityAssetRepository(_db), new CanonicalValueArrayRepository(_db),
            new SeriesManifestRepository(_db), null!);
        var all = await composer.BuildAsync(DetailEntityType.Collection, collectionId, DetailPresentationContext.Default);
        var audio = await composer.BuildAsync(DetailEntityType.Collection, collectionId, DetailPresentationContext.Listen);
        Assert.False(all!.IsAudiobookShelf);
        Assert.True(audio!.IsAudiobookShelf);
        Assert.Equal(2, Assert.Single(all.MediaGroups).Items.Count);
        var member = Assert.Single(Assert.Single(audio!.MediaGroups).Items);
        Assert.Equal(DetailEntityType.Audiobook, member.EntityType);
        Assert.Equal("1.5", member.SeriesNumber);
    }

    [Theory]
    [InlineData("fbff5dbf-2fe0-4862-97cf-aa2c95c397c3", "The Dark Knight", DetailEntityType.MovieSeries)]
    [InlineData("6381554a-a8db-4523-8404-f55250ce64af", "Dune", DetailEntityType.MovieSeries)]
    [InlineData("a4abe160-9715-4af5-8945-4e685a9e19b5", "The Expanse", DetailEntityType.Collection)]
    public async Task MovieShelfWithoutParent_EditsExactCollectionNotSameNamedMovie(string id, string title, DetailEntityType entityType)
    {
        var collectionId = Guid.Parse(id);
        var otherCollectionId = Guid.NewGuid();
        var workId = Guid.NewGuid();
        using (var connection = _db.CreateConnection())
        {
            connection.Execute("""
                INSERT INTO collections (id, display_name, collection_type)
                VALUES (@collectionId, @title, 'ContentGroup'), (@otherCollectionId, @title, 'ContentGroup');
                INSERT INTO works (id, collection_id, media_type, work_kind, ownership)
                VALUES (@workId, @collectionId, 'Movies', 'standalone', 'Owned');
                INSERT INTO canonical_values (entity_id, key, value, last_scored_at)
                VALUES (@workId, 'title', @title, datetime('now'));
                """, new { collectionId, otherCollectionId, workId, title });
        }
        var composer = new DetailComposerService(_db, new LibraryItemRepository(_db),
            new PersonRepository(_db), new EntityAssetRepository(_db), new CanonicalValueArrayRepository(_db),
            new SeriesManifestRepository(_db), null!);
        var before = await composer.BuildAsync(entityType, collectionId, DetailPresentationContext.Default);
        Assert.NotNull(before?.EditorTarget);
        Assert.Equal(collectionId.ToString("D"), before.EditorTarget.EntityId);
        Assert.Equal("StructuralCollection", before.EditorTarget.EntityKind);
        Assert.Equal("Collection", before.EditorTarget.ContainerMode);

        var repository = new CollectionDisplayOverrideRepository(_db);
        Assert.True(await repository.SaveAsync(collectionId, new Dictionary<string, string> { ["title"] = "My series" }));
        Assert.True(await repository.SaveAsync(collectionId, new Dictionary<string, string> { ["description"] = "My collection description" }));
        Assert.False(await repository.SaveAsync(workId, new Dictionary<string, string> { ["title"] = "Wrong target" }));
        var after = await composer.BuildAsync(entityType, collectionId, DetailPresentationContext.Default);
        Assert.Equal("My series", after!.Title);
        Assert.Equal("My collection description", after.Description);
        using var check = _db.CreateConnection();
        Assert.Null(check.ExecuteScalar<string>("SELECT display_overrides_json FROM works WHERE id = @workId", new { workId }));
        Assert.Null(check.ExecuteScalar<string>("SELECT display_overrides_json FROM collections WHERE id = @otherCollectionId", new { otherCollectionId }));
    }

    public void Dispose()
    {
        try { _db.Dispose(); } catch { }
        try { File.Delete(_dbPath); } catch { }
    }

    private sealed class FakeCollectionBrowseReadService(
        ContentGroupDto group,
        IReadOnlyList<CollectionSystemViewDetailWorkReadModel> works) : ICollectionBrowseReadService
    {
        public (string GroupField, string GroupValue, string? MediaType, string? Creator)? DetailRequest { get; private set; }

        public Task<List<CollectionDto>> GetAllAsync(CancellationToken ct) =>
            Task.FromResult(new List<CollectionDto>());

        public Task<Guid?> GetRootWorkIdAsync(Guid workId, CancellationToken ct) =>
            Task.FromResult<Guid?>(null);

        public Task<Guid?> GetRepresentativeAssetIdAsync(Guid workId, CancellationToken ct) =>
            Task.FromResult<Guid?>(null);

        public Task<Dictionary<Guid, Guid?>> GetPrimaryAssetIdsAsync(
            IEnumerable<Guid> workIds,
            CancellationToken ct) =>
            Task.FromResult(new Dictionary<Guid, Guid?>());

        public Task<CollectionPaletteReadModel?> GetAssetPaletteAsync(Guid entityId, CancellationToken ct) =>
            Task.FromResult<CollectionPaletteReadModel?>(null);

        public Task<IReadOnlyList<CollectionArtistWorkReadModel>> GetArtistWorksAsync(
            string artistName,
            CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<CollectionArtistWorkReadModel>>([]);

        public Task<IReadOnlyList<CollectionSystemViewDetailWorkReadModel>> GetSystemViewDetailWorksAsync(
            string groupField,
            string groupValue,
            string? mediaType,
            string? artistName,
            CancellationToken ct, Guid? rootWorkId = null)
        {
            DetailRequest = (groupField, groupValue, mediaType, artistName);
            return Task.FromResult(works);
        }

        public IReadOnlyList<Guid> EvaluateRules(
            CollectionRuleDefinition definition,
            string? sortField = null,
            string sortDirection = "desc",
            int limit = 0,
            string? query = null,
            string? secondarySortField = null,
            string? secondarySortDirection = null,
            Guid? viewerProfileId = null) =>
            [];

        public Task<IReadOnlyList<string>> GetFieldValuesAsync(
            string field,
            string? query,
            int limit,
            CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<List<ContentGroupDto>> GetSystemViewGroupsAsync(
            string? mediaType,
            string? groupField,
            CancellationToken ct,
            IReadOnlySet<Guid>? allowedWorkIds = null) =>
            Task.FromResult(
                string.Equals(mediaType, "Audiobooks", StringComparison.OrdinalIgnoreCase)
                && string.Equals(groupField, "series", StringComparison.OrdinalIgnoreCase)
                    ? new List<ContentGroupDto> { group }
                    : []);
    }
}
