using System.Security.Cryptography;
using System.Text;
using MediaEngine.Application.Worlds;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Enums;

namespace WorldsFixture;

// Single synthetic household for this test host. Never accepts a viewer, local path,
// arbitrary public reference or persona as evidence of entitlement.
internal sealed class Fixture(TimeProvider clock, byte[] key) : IWorldsLocalReader
{
    public static readonly Guid Persona = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private readonly Guid _owner = Guid.NewGuid();
    private readonly Guid _adult = Guid.NewGuid();
    private readonly Guid _child = Guid.NewGuid();
    private string _profile = "Adult";
    private Pending? _pending;
    private readonly List<(string Profile, Item Item, WorldsCopy Copy)> _copies = [];
    private readonly Work _book = new() { Id = Guid.NewGuid(), MediaType = MediaType.Books };
    private readonly Work _film = new() { Id = Guid.NewGuid(), MediaType = MediaType.Movies };
    internal Guid Session { get; private set; } = Guid.NewGuid();

    internal void Seed()
    {
        Add("Adult", _book, "demo-work:1", "demo-print:1", "Hardback · English · 320 pages");
        Add("Child", _book, "demo-work:1", "demo-ebook:1", "Ebook · French · 354 pages");
        Add("Adult", _film, "demo-work:3", "demo-cut:1", "Theatrical · 112 min");
        Add("Adult", _film, "demo-work:3", "demo-cut:2", "Extended · 126 min");
    }

    private void Add(string profile, Work work, string workRef, string editionRef, string format)
    {
        var edition = new Edition { Id = Guid.NewGuid(), WorkId = work.Id };
        var asset = new MediaAsset { Id = Guid.NewGuid(), EditionId = edition.Id };
        edition.AddMediaAsset(asset);
        work.AddEdition(edition);
        var medium = work.MediaType == MediaType.Books ? "book" : "film";
        _copies.Add((profile, new Item(medium, editionRef, format),
            new WorldsCopy(work, edition, asset, workRef, editionRef)));
    }

    public WorldsViewer? CurrentViewer() => _profile == "Signed out" ? null :
        new(new RequestAuthority(PrincipalKind.Human, true, _owner, _profile == "Child" ? _child : _adult,
            AccountEnabled: true, ActiveProfileInUserHousehold: true, ActiveProfileIsRestricted: _profile == "Child"),
            _profile == "Adult" ? _owner : null);

    public IEnumerable<WorldsCopy> AccessibleCopies(RequestAuthority authority, string reference) =>
        _copies.Where(row => row.Profile == (_profile is "Shared" or "Guest" ? "Adult" : _profile))
            .Select(row => row.Copy);

    internal bool Switch(string? profile)
    {
        if (profile is not ("Adult" or "Child" or "Shared" or "Guest" or "Signed out"))
        {
            return false;
        }
        _profile = profile;
        Session = Guid.NewGuid();
        _pending = null;
        return true;
    }

    private static LocalChoice Choice(WorldsCopy copy) => new(copy.Work.Id, copy.Edition.Id, copy.Asset.Id);

    internal Item[] Open(WorldsLookup lookup)
    {
        var matches = WorldsSelection.Open(this, lookup);
        return _copies.Where(row => matches.Contains(Choice(row.Copy))).Select(row => row.Item).ToArray();
    }

    internal object State() => new
    {
        Session,
        profile = _profile,
        items = Open(new("book", "demo-work:1")).Concat(Open(new("film", "demo-work:3")))
    };

    internal Offer? Begin(Guid personaId, WorldsLookup lookup, DateOnly date)
    {
        if (personaId != Persona || date == default || Open(lookup) is not [var item] || item.Reference != lookup.Reference)
        {
            return null;
        }
        var copy = _copies.Single(row => row.Item == item).Copy;
        if (WorldsSelection.Preview(this, Choice(copy), lookup) is not { } selection)
        {
            return null;
        }
        var offer = new Offer(Guid.NewGuid(), lookup.Medium, lookup.Reference, date);
        _pending = new Pending(offer, selection, clock.GetTimestamp());
        return offer;
    }

    internal bool Cancel(Guid nonce)
    {
        if (_pending?.Offer.Nonce != nonce)
        {
            return false;
        }
        _pending = null;
        return true;
    }

    // Called under the host's viewer lock. Consume before validation so races,
    // mismatched recipients and invalid tickets cannot reuse this approval.
    internal string? Approve(Guid nonce, Guid personaId, Guid ticket)
    {
        if (_pending is not { } pending || !Cancel(nonce) || personaId != Persona || ticket == Guid.Empty
            || clock.GetElapsedTime(pending.Start) >= TimeSpan.FromMinutes(2)
            || pending.Selection.Confirm(this, true) is not { } lookup)
        {
            return null;
        }
        var message = FormattableString.Invariant(
            $"worlds.private.v1|{Persona:D}|{ticket:D}|{nonce:D}|{lookup.Medium}|{lookup.Reference}|{pending.Offer.Date:yyyy-MM-dd}");
        return Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(message)));
    }

    internal sealed record Item(string Medium, string Reference, string Format);
    internal sealed record Offer(Guid Nonce, string Medium, string Reference, DateOnly Date);
    private sealed record Pending(Offer Offer, WorldsSelection Selection, long Start);
}
