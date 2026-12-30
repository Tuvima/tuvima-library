using System.Text.Json;
using MediaEngine.Application.Worlds;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Enums;

namespace MediaEngine.Application.Tests.Worlds;

// W0 portable fixture. Only this fake knows the other household profile's choices.
public sealed class WorldsSelectionTests
{
    private readonly Guid _account = Guid.NewGuid();
    private readonly Work _book = new() { Id = Guid.NewGuid(), MediaType = MediaType.Books };
    private readonly Work _film = new() { Id = Guid.NewGuid(), MediaType = MediaType.Movies };
    private readonly Reader _reader = new();
    private readonly WorldsViewer _north;
    private readonly WorldsViewer _south;
    private readonly LocalChoice _print, _digital, _short, _extended;
    private static readonly WorldsLookup Print = new("book", "demo-print:1");

    public WorldsSelectionTests()
    {
        _north = new(new RequestAuthority(PrincipalKind.Human, true, _account, Guid.NewGuid(),
            AccountEnabled: true, ActiveProfileInUserHousehold: true), _account);
        _south = new(_north.Authority with { ActiveProfileId = Guid.NewGuid(), ActiveProfileIsRestricted = true }, null);
        _reader.Viewer = _north;
        _print = Add(_north, _book, "demo-work:1", "demo-print:1");
        _digital = Add(_south, _book, "demo-work:1", "demo-ebook:1");
        _short = Add(_north, _film, "demo-work:3", "demo-cut:1");
        _extended = Add(_north, _film, "demo-work:3", "demo-cut:2");
    }

    [Fact]
    public void LookupIncludesOnlyTheApprovedPublicReferenceAndMediumOnce()
    {
        var approved = Assert.IsType<WorldsSelection>(WorldsSelection.Preview(_reader, _print, Print));
        Assert.Equal("""{"medium":"book","reference":"demo-print:1"}""",
            JsonSerializer.Serialize(approved.Confirm(_reader, true), JsonSerializerOptions.Web));
        Assert.Null(approved.Confirm(_reader, true));
        Assert.Null(WorldsSelection.Preview(_reader, _digital, new("book", "demo-ebook:1")));
        Assert.Null(WorldsSelection.Preview(_reader, _print, new("book", "demo-print:1,demo-ebook:1")));
        Assert.Null(WorldsSelection.Preview(_reader, _print, new("film", "demo-print:1")));
        Assert.Null(WorldsSelection.Preview(_reader, _extended, new("film", "demo-cut:1")));
    }

    [Fact]
    public void CancellationChangeOfViewerAndLossOfAccessInvalidateConfirmation()
    {
        WorldsSelection Start() => Assert.IsType<WorldsSelection>(WorldsSelection.Preview(_reader, _print, Print));
        var cancelled = Start();
        Assert.Null(cancelled.Confirm(_reader, false));
        Assert.Null(cancelled.Confirm(_reader, true));
        var switched = Start();
        _reader.Viewer = _south;
        Assert.Null(switched.Confirm(_reader, true));
        Assert.Null(WorldsSelection.Preview(_reader, _digital, new("book", "demo-ebook:1")));
        _reader.Viewer = _north;
        Assert.Null(switched.Confirm(_reader, true));
        var revoked = Start();
        _reader.Copies.Clear();
        Assert.Null(revoked.Confirm(_reader, true));
        Assert.Empty(WorldsSelection.Open(_reader, Print));
    }

    [Fact]
    public void AdministratorCannotConsentForAnotherViewerAndAppsCannotActAsViewers()
    {
        _reader.Viewer = _north with
        {
            Authority = _north.Authority with { ActiveProfileIsServerAdministrator = true },
            IndividualAdultOwnerId = Guid.NewGuid()
        };
        Assert.Null(WorldsSelection.Preview(_reader, _print, Print));
        _reader.Viewer = _north with { IndividualAdultOwnerId = null };
        Assert.Null(WorldsSelection.Preview(_reader, _print, Print));
        _reader.Viewer = _north with { Authority = _north.Authority with { PrincipalKind = PrincipalKind.DelegatedUserClient } };
        Assert.Empty(WorldsSelection.Open(_reader, Print));
        _reader.Viewer = null;
        Assert.Empty(WorldsSelection.Open(_reader, Print));
    }

    [Fact]
    public void OpenPreservesTheChosenEditionAndDoesNotInferAnAdaptation()
    {
        var film = new WorldsLookup("film", "demo-work:3");
        Assert.Equal(2, WorldsSelection.Open(_reader, film).Count);
        Assert.Contains(_short, WorldsSelection.Open(_reader, film));
        Assert.Equal(_extended, Assert.Single(WorldsSelection.Open(_reader, new("film", "demo-cut:2"))));
        Assert.Empty(WorldsSelection.Open(_reader, new("film", "demo-work:2")));
        Assert.Empty(WorldsSelection.Open(_reader, new("film", "demo-work:1")));
        _reader.Viewer = _south;
        Assert.Empty(WorldsSelection.Open(_reader, film));
        Assert.Empty(WorldsSelection.Open(_reader, Print));
        Assert.Equal(_digital, Assert.Single(WorldsSelection.Open(_reader, new("book", "demo-work:1"))));
    }

    private LocalChoice Add(WorldsViewer viewer, Work work, string workRef, string editionRef)
    {
        var edition = new Edition { Id = Guid.NewGuid(), WorkId = work.Id };
        var asset = new MediaAsset { Id = Guid.NewGuid(), EditionId = edition.Id };
        edition.AddMediaAsset(asset);
        work.AddEdition(edition);
        _reader.Copies.Add((viewer.Authority.ActiveProfileId, new(work, edition, asset, workRef, editionRef)));
        return new(work.Id, edition.Id, asset.Id);
    }

    private sealed class Reader : IWorldsLocalReader
    {
        public WorldsViewer? Viewer { get; set; }
        public List<(Guid? Profile, WorldsCopy Copy)> Copies { get; } = [];
        public WorldsViewer? CurrentViewer() => Viewer;
        public IEnumerable<WorldsCopy> AccessibleCopies(RequestAuthority authority, string reference) =>
            Copies.Where(c => c.Profile == authority.ActiveProfileId).Select(c => c.Copy);
    }
}
