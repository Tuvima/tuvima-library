using System.Text.Json;
using MediaEngine.Api.Services.Display;
using MediaEngine.Application.Display;
using MediaEngine.Contracts.Display;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Display;

namespace MediaEngine.Api.Tests;

/// <summary>
/// TV speed and remote navigation spec D7 and WP3: Home can send smaller rows (a few cards each) and say which rows have more, and the rest is
/// read on demand from the shelf route. A client that sends no limit still gets its full rows, exactly as before.
/// </summary>
public sealed class HomeRowPagingTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-20T12:00:00Z");

    [Fact]
    public async Task Home_WithNoRowLimit_KeepsFullRowsAndNeverSaysHasMore()
    {
        var home = await Composer(Books(30)).BuildHomeAsync(includeCatalog: false);

        var read = home.Shelves.Single(shelf => shelf.Key == "read-next");
        Assert.Equal(20, read.Items.Count);
        Assert.All(home.Shelves, shelf => Assert.False(shelf.HasMore));
    }

    [Fact]
    public async Task Home_WithARowLimit_SendsOnlyThatManyCardsPerRow_AndMarksTheCutRows()
    {
        var home = await Composer(Books(30)).BuildHomeAsync(includeCatalog: false, rowLimit: 6);

        var read = home.Shelves.Single(shelf => shelf.Key == "read-next");
        Assert.Equal(6, read.Items.Count);
        Assert.True(read.HasMore);
    }

    [Fact]
    public async Task Home_WithARowLimit_KeepsTheFirstCardsInTheSameOrderAsFullRows()
    {
        var composer = Composer(Books(30));
        var full = await composer.BuildHomeAsync(includeCatalog: false);
        var small = await composer.BuildHomeAsync(includeCatalog: false, rowLimit: 6);

        Assert.Equal(
            full.Shelves.Single(shelf => shelf.Key == "read-next").Items.Take(6).Select(card => card.Id),
            small.Shelves.Single(shelf => shelf.Key == "read-next").Items.Select(card => card.Id));
    }

    [Fact]
    public async Task Home_WithARowLimitLargerThanTheRow_DoesNotMarkTheRowAsHavingMore()
    {
        var home = await Composer(Books(4)).BuildHomeAsync(includeCatalog: false, rowLimit: 6);

        var read = home.Shelves.Single(shelf => shelf.Key == "read-next");
        Assert.Equal(4, read.Items.Count);
        Assert.False(read.HasMore);
    }

    [Fact]
    public async Task Home_WithARowLimitEqualToTheRow_DoesNotMarkTheRowAsHavingMore()
    {
        var home = await Composer(Books(6)).BuildHomeAsync(includeCatalog: false, rowLimit: 6);

        var read = home.Shelves.Single(shelf => shelf.Key == "read-next");
        Assert.Equal(6, read.Items.Count);
        Assert.False(read.HasMore);
    }

    [Fact]
    public async Task Home_WithARowLimit_KeepsTheSameSpotlightsAsFullHome()
    {
        var composer = Composer(Books(30));
        var full = await composer.BuildHomeAsync(includeCatalog: false);
        var small = await composer.BuildHomeAsync(includeCatalog: false, rowLimit: 3);

        Assert.Equal(full.Spotlights.Select(slide => slide.Title), small.Spotlights.Select(slide => slide.Title));
        Assert.Equal(full.Hero?.Title, small.Hero?.Title);
    }

    [Fact]
    public async Task TheRestOfACutRow_IsReadFromTheShelfRoute_WithoutRepeatingTheFirstPage()
    {
        var composer = Composer(Books(30));
        var small = await composer.BuildHomeAsync(includeCatalog: false, rowLimit: 6);
        var first = small.Shelves.Single(shelf => shelf.Key == "read-next").Items.Select(card => card.Id).ToList();

        var next = await composer.BuildShelfPageAsync("read-next", null, null, null, null, cursor: null, offset: 6, limit: 6);

        Assert.NotNull(next);
        Assert.Equal(6, next.Shelf.Items.Count);
        Assert.Empty(first.Intersect(next.Shelf.Items.Select(card => card.Id)));
    }

    [Fact]
    public void ShelfHasMore_IsCamelCaseOnTheWire_AndFalseByDefault()
    {
        var json = JsonSerializer.Serialize(new DisplayShelfDto("read-next", "Read", null, [], null), new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.Contains("\"hasMore\":false", json, StringComparison.Ordinal);
    }

    private static List<DisplayWorkRow> Books(int count) =>
        [.. Enumerable.Range(0, count).Select(index => Book($"Book {index:D2}", index))];

    private static DisplayComposerService Composer(IReadOnlyList<DisplayWorkRow> works)
    {
        var cards = new DisplayCardBuilder();
        return new(new Repository(works), cards, new DisplayShelfBuilder(cards));
    }

    private static DisplayWorkRow Book(string title, int daysAgo) => new()
    {
        WorkId = Guid.NewGuid(),
        AssetId = Guid.NewGuid(),
        IdentityQid = "Q" + Math.Abs(title.GetHashCode()),
        RootWorkId = Guid.NewGuid(),
        MediaType = "Book",
        Title = title,
        CoverUrl = "/cover.jpg",
        BackgroundUrl = "/background.jpg",
        CreatedAt = Now.AddDays(-daysAgo),
    };

    private sealed class Repository(IReadOnlyList<DisplayWorkRow> works) : IDisplayProjectionReadService
    {
        public Task<IReadOnlyList<DisplayWorkRow>> LoadWorksAsync(CancellationToken ct) => Task.FromResult(works);
        public Task<IReadOnlyList<DisplayJourneyRow>> LoadStatesAsync(Guid? profileId, string? lane, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DisplayJourneyRow>>([]);
        public Task<IReadOnlyList<DisplayJourneyRow>> LoadJourneyAsync(Guid? profileId, string? lane, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DisplayJourneyRow>>([]);
        public Task<IReadOnlySet<Guid>> LoadFavoriteWorkIdsAsync(Guid? profileId, CancellationToken ct) => Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());
        public Task<IReadOnlyList<DisplayHomeCollectionRow>> LoadHomeCollectionsAsync(Guid? profileId, CancellationToken ct) => Task.FromResult<IReadOnlyList<DisplayHomeCollectionRow>>([]);
    }
}
