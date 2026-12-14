using Bunit;
using MediaEngine.Contracts.Details;
using MediaEngine.Web.Components.Details;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class MusicAlbumSeriesRailTests : AsyncBunitContext
{
    [Fact]
    public void NavigationCancelsOldShelf_EvenForAnotherAlbumByTheSameArtist()
    {
        var artist = Guid.NewGuid().ToString();
        DetailPageViewModel Album() => new()
        {
            Id = Guid.NewGuid().ToString(),
            EntityType = DetailEntityType.MusicAlbum,
            MusicAlbumCompanion = new() { PrimaryArtistId = artist }
        };
        MusicAlbumCompanionViewModel Shelf(string title) => new()
        {
            PrimaryArtistId = artist,
            PrimaryArtistName = "The Artist",
            MoreByAlbums = [new() { Title = title, Year = "2026", Route = "/details/musicalbum/" + Guid.NewGuid() }]
        };
        var requests = new List<(Guid Album, CancellationToken Token, TaskCompletionSource<MusicAlbumCompanionViewModel?> Result)>();
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
            stub.SetHandler(nameof(IEngineApiClient.GetAlbumMoreByAsync), args =>
            {
                requests.Add(((Guid)args![0]!, (CancellationToken)args[1]!, new()));
                return requests[^1].Result.Task;
            })));
        var first = Album();
        var next = Album();
        var cut = Render<MusicAlbumSeriesRail>(p => p.Add(c => c.Model, first));
        cut.Render(p => p.Add(c => c.Model, first));
        Assert.Equal(Guid.Parse(first.Id), Assert.Single(requests).Album);
        Assert.Empty(cut.FindAll("a"));
        cut.Render(p => p.Add(c => c.Model, next));
        Assert.True(requests[0].Token.IsCancellationRequested);
        Assert.Equal(Guid.Parse(next.Id), requests[1].Album);
        requests[1].Result.SetResult(Shelf("Current selection"));
        cut.WaitForAssertion(() => Assert.Contains("Current selection", cut.Markup));
        requests[0].Result.SetResult(Shelf("Old selection"));
        cut.Render(p => p.Add(c => c.Model, next));
        Assert.DoesNotContain("Old selection", cut.Markup);
        Assert.Contains("More by The Artist", cut.Markup);
        Assert.Equal(2, requests.Count);
    }
}
