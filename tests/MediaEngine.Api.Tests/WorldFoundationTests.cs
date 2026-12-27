using System.Collections.Frozen;
using System.Text.Json;
using MediaEngine.Application.Enrichment.WorldDrafts;

namespace MediaEngine.Api.Tests;

public sealed class WorldFoundationTests
{
    private static readonly WorldVocabulary Registry = WorldVocabulary.Sample;
    private readonly StoryAccount _account = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
    private readonly Guid _edition = Guid.NewGuid();
    private readonly DateTimeOffset _now = DateTimeOffset.UnixEpoch;
    private static Guid Id(int i) => new(i, 0, 0, new byte[8]);
    private GuideEntry Item(int i, string name, string group = "characters", string? type = "individual") =>
        new(Id(i), _account, new(group, type), name);
    private GuideEntry[] Entries => [
        Item(1,"Iria"),Item(2,"Ember",type:"dragon"),Item(3,"Glass Vale","places","valley"),
        Item(4,"Amber figurine","objects","figurine"),Item(5,"Dragon","species","mythical"),
        Item(6,"Dawn","objects","sailboat"),Item(7,"Offering vessel","objects","container"),
        Item(8,"The keeper"),Item(9,"Vessel","objects",null)];
    private ReaderView Reader(long? position = 6) => new(_account, _edition, position, _now, Entries.Select(x => x.Id).ToFrozenSet());
    private Citation Source(int i = 1) => new(Id(i), 1, "Journal", _now.AddMinutes(1));
    private Assertion Fact(int a, Relation r, int b, string? role = null) => new(_account, new(Id(a), r, Id(b), role),
        [Source()], Reviewed: true, SafeIntroduction: true);
    private Assertion[] Graph => [
        Fact(1,Relation.Protects,2),Fact(2,Relation.LivesIn,3),
        Fact(1,Relation.WatchesOver,3) with{Edition=_edition,Reveal=6},
        Fact(2,Relation.Species,5),Fact(4,Relation.Depicts,2) with{Edition=_edition,Reveal=6}];
    private WorldConnections View(ReaderView? reader = null, Assertion[]? facts = null, WorldIdentities? ids = null) =>
        new(ids ?? new(_account, Entries), reader ?? Reader(), facts ?? Graph);

    [Theory]
    [InlineData("characters", "dragon")]
    [InlineData("factions", "guild")]
    [InlineData("places", "valley")]
    [InlineData("events", "voyage")]
    [InlineData("objects", "sailboat")]
    [InlineData("species", "mythical")]
    [InlineData("concepts", "spell")]
    public void AllEditorGroupsRoundTrip(string group, string type)
    {
        var row = new EntryClass(group, type);
        var json = JsonSerializer.Serialize(Registry.Write(row));
        Assert.Equal(row, Registry.Read(JsonSerializer.Deserialize<TypeEnvelope>(json)!));
        Assert.Null(Registry.Read(new(9, group, type)));
        Assert.Null(Registry.Read(new(2, group, "unknown")));
        Assert.Null(Registry.Read(new(2, group, type == "dragon" ? "valley" : "dragon")));
    }

    [Fact]
    public void TermsDoNotMintTypesOrGrantCrewEligibility()
    {
        Assert.Equal("Watercraft", Registry.Label("watercraft", "en"));
        Assert.Equal("Embarcation", Registry.Label("watercraft", "fr-CA"));
        Assert.Equal(["sailboat", "watercraft", "vessel", "vehicle"], Registry.Ancestors(new("objects", "sailboat")));
        Assert.Null(Registry.Write(new("objects", "starship")));
        Assert.Equal("spacecraft", Registry.Read(new(2, "objects", "starship"))!.Type);
        Assert.Null(WorldVocabulary.FromV1("vessel"));
        var legacy = WorldVocabulary.FromV1("ship")!;
        Assert.Equal(legacy, Registry.Read(Registry.Write(legacy)!));
        Assert.False(Registry.CanHaveCrew(legacy));
        Assert.Equal("factions", WorldVocabulary.FromV1("organization")!.Group);
        Assert.True(Registry.CanHaveCrew(new("objects", "spacecraft")));
        Assert.False(Registry.CanHaveCrew(new("objects", "container")));
    }

    [Fact]
    public void BrokenRegistryCannotLoad()
    {
        var t = new EntryType("a", "objects", "A", "A");
        Assert.Throws<ArgumentException>(() => new WorldVocabulary([t, t]));
        Assert.Throws<ArgumentException>(() => new WorldVocabulary([t with { Parent = "b" }]));
        Assert.Throws<ArgumentException>(() => new WorldVocabulary([t with { Parent = "b" }, t with { Code = "b", Parent = "a" }]));
        Assert.Throws<ArgumentException>(() => new WorldVocabulary([t, t with { Code = "b", Parent = "a", Group = "places" }]));
        Assert.Throws<ArgumentException>(() => new WorldVocabulary([t with { Successor = "a" }]));
    }

    [Fact]
    public void MatchRequiresTypedEvidenceAndScope()
    {
        var peter = Item(10, "Peter Parker") with { Alias = "Spider-Man", Authority = new("comic", "123"), ReviewedRoleId = "role1" };
        var miles = Item(11, "Miles") with { Alias = "Spider-Man", ReviewedRoleId = "role2" };
        var ids = new WorldIdentities(_account, [peter, miles]);
        var query = Item(12, " spider-man ");
        Assert.Equal([peter.Id, miles.Id], ids.Match(query).Choices);
        Assert.Equal(MatchKind.Candidate, ids.Match(query).Kind);
        Assert.Equal(MatchKind.Candidate, ids.Match(query with { Authority = new("screen", "123") }).Kind);
        Assert.Equal(MatchKind.Verified, ids.Match(query with { Authority = peter.Authority }).Kind);
        Assert.Equal(MatchKind.Verified, ids.Match(query with { ReviewedRoleId = "role1" }).Kind);
        Assert.Equal(MatchKind.Conflict, ids.Match(query with { Authority = peter.Authority, ReviewedRoleId = "role2" }).Kind);
        Assert.Equal(MatchKind.Conflict, ids.Match(query with { Authority = peter.Authority, Class = new("places") }).Kind);
        foreach (var account in new[]{_account with{Continuity=Guid.NewGuid()},_account with{Owner=Guid.NewGuid()},
            _account with{Library=Guid.NewGuid()},_account with{Work=Guid.NewGuid()}})
        {
            var result = ids.Match(peter with { Account = account });
            Assert.Equal(MatchKind.Separate, result.Kind);
            Assert.Empty(result.Choices);
        }
        var scope = new WorldFixture().World.Scope;
        Assert.Equal(StoryAccount.From(scope), StoryAccount.From(scope with { Edition = Guid.NewGuid() }));
    }

    [Fact]
    public void ReversibleRedirectsPreserveEvidenceAcrossReconstruction()
    {
        var old = new WorldIdentities(_account, Entries);
        var ids = old.Attach(Id(1), new("sample", "A"), 0)!;
        Assert.Null(ids.Attach(Id(8), new("sample", "A"), 1));
        Assert.Null(ids.Merge(Id(8), Id(1), 0));
        Assert.Null(ids.Merge(Id(3), Id(1), 1));
        var joined = ids.Merge(Id(8), Id(1), 1)!;
        Assert.Equal(Id(1), joined.Resolve(Id(8)));
        Assert.Null(joined.Merge(Id(1), Id(8), 2));
        Assert.Throws<ArgumentException>(() => new WorldIdentities(_account, Entries,
            new Dictionary<Guid, Guid> { { Id(1), Id(8) }, { Id(8), Id(1) } }));
        var restored = new WorldIdentities(_account, joined.Entries.Values, joined.Redirects, joined.Revision);
        Assertion[] claims = [Graph[0], Fact(8, Relation.Protects, 2) with { Sources = [Source(2)] }];
        Assert.Equal(2, Assert.Single(View(facts: claims, ids: restored).Links(Id(2))).Sources.Count);
        var split = restored.Split(Id(8), 2)!;
        Assert.Equal(2, View(facts: claims, ids: split).Links(Id(2)).Count);
        Assert.Equal(Id(8), split.Resolve(Id(8)));
        Assert.Null(split.Split(Id(8), 2));
        Assert.Null(old.Entries[Id(1)].Authority);
    }

    [Fact]
    public void CrewAssignmentsRequireCompatibleTargetsAndKeepTimePeriods()
    {
        var role = Fact(1, Relation.Crew, 6, "XO");
        var view = View(facts: [role,Fact(1,Relation.Crew,6,"executive_officer"),
            Fact(1,Relation.Crew,7,"crew"),Fact(1,Relation.Crew,9,"captain"),
            Fact(1,Relation.Crew,6,"invented"),Fact(1,Relation.Species,2),Fact(1,Relation.Protects,1)]);
        var link = Assert.Single(view.Links(Id(1)));
        Assert.Equal("executive_officer", link.Fact.Role);
        Assert.Single(link.Sources);
        Assert.Equal(link.Fact, Assert.Single(view.Links(Id(6))).Fact);
        Assert.Equal(2, View(facts: [role, role with { Fact = role.Fact with { Period = "later" } }]).Links(Id(6)).Count);
    }

    [Fact]
    public void WithholdingAnEdgeChangesTheShortestPathEvenWithBothEndsVisible()
    {
        var early = View(Reader(1));
        Assert.Equal([Id(2), Id(3)], early.Find(Id(1), Id(3)).Steps.Select(s => s.To));
        Assert.False(early.Supports(Graph[2].Fact));
        Assert.True(early.Contains(Id(1)) && early.Contains(Id(3)));
        Assert.Equal("Watches over", Assert.Single(View().Find(Id(1), Id(3)).Steps).Label);
        Assert.Equal("Protected by", Assert.Single(early.Find(Id(2), Id(1)).Steps).Label);
        Assert.Empty(early.Links(Id(4)));
        Assert.Empty(View(Reader(null)).Links(Id(4)));
        Assert.Empty(View(Reader() with { Edition = Guid.NewGuid() }).Links(Id(4)));
        Assert.False(early.Find(Id(1), Id(3), only: Relation.Protects).Found);
        Assert.False(early.Find(Id(1), Id(3), depth: 1).Found);
        Assert.True(early.Find(Id(1), Id(3), nodes: 2).Limited);
        Assert.True(View().Find(Id(1), Id(4), fanOut: 1).Limited);
    }

    [Fact]
    public void RevokedUnreviewedAndUnplacedClaimsLeaveNoLinks()
    {
        var f = Graph[0];
        Assertion[] denied = [f with{Reviewed=false},f with{Sources=[]},f with{SafeIntroduction=false},
            f with{Sources=[Source() with{Expires=_now}]},f with{Account=_account with{Owner=Guid.NewGuid()}},
            f with{Sources=[Source() with{Permitted=false}]},f with{Reveal=0}];
        Assert.Empty(View(facts: denied).Links(Id(1)));
        Assert.Empty(View(Reader() with { Account = _account with { Library = Guid.NewGuid() } }).Links(Id(1)));
        var limited = View(Reader() with { AllowedEntries = new[] { Id(1), Id(4) }.ToFrozenSet() });
        Assert.False(limited.Contains(Id(2)));
        Assert.False(limited.Find(Id(1), Id(4)).Found);
        Assert.Empty(limited.Links(Id(1)));
    }

    [Fact]
    public void StablePathsAndFamilyProjectionDoNotInferKinship()
    {
        Assertion[] rows = [Fact(1,Relation.Sibling,8),Fact(8,Relation.Sibling,1),Fact(2,Relation.Protects,8),
            Graph[0],Graph[1],Fact(8,Relation.LivesIn,3)];
        var view = View(facts: rows);
        Assert.Single(view.Links(Id(1), family: true));
        Assert.Empty(view.Links(Id(2), family: true));
        Assert.Equal(Id(2), view.Find(Id(1), Id(3)).Steps[0].To);
        Assert.Equal(Id(2), View(facts: rows.Reverse().ToArray()).Find(Id(1), Id(3)).Steps[0].To);
        Assert.False(view.Find(Id(1), Id(7)).Found);
        Assert.True(view.Find(Id(1), Id(1)).Found);
    }

    private WorldPicture Art(int i, PictureKind kind = PictureKind.Depiction, int entry = 1) =>
        new(Id(i), _account, Id(entry), kind, _now.AddHours(1), true, true, SafeIntroduction: true);

    [Fact]
    public void NoOverrideCanBypassAnImageRestriction()
    {
        var photo = Art(11);
        var view = View();
        ArtworkChoice Choose(WorldPicture item) => WorldArtwork.Choose(view, Id(1), [item], PictureUse.Thumbnail, 90, 2, photo.Id);
        foreach (var denied in new[]{
            photo with {Hidden=true},photo with {Expires=_now},photo with {Permitted=false},
            photo with {SafeIntroduction=false},photo with {Reveal=7,Edition=_edition},
            photo with {Account=_account with{Owner=Guid.NewGuid()}},photo with {Entry=Id(2)},
            photo with {Edition=Guid.NewGuid()},photo with{Adaptation=true},photo with{Verified=false},
            photo with {Requires=new(Id(1),Relation.Parent,Id(2))}})
        {
            var result = Choose(denied);
            Assert.Null(result.Picture);
            Assert.Equal(0, result.Width);
        }
        Assert.Null(WorldArtwork.Choose(view, Id(1), [photo], PictureUse.Thumbnail, 80, hidePictures: true).Picture);
        Assert.Equal(180, Choose(photo).Width);
        Assert.Equal(320, WorldArtwork.Choose(view, Id(1), [photo], PictureUse.Thumbnail, int.MaxValue, 3).Width);
        Assert.Equal(960, WorldArtwork.Choose(view, Id(1), [photo], PictureUse.Preview, 600, 2).Width);
    }

    [Fact]
    public void IllustrationChoiceCanBeRemovedWithoutBorrowingACastPortrait()
    {
        var portrait = Art(10) with { Portrayal = Id(21), Adaptation = true };
        var other = portrait with { Id = Id(11), Portrayal = Id(22) };
        var art = Art(12, PictureKind.Illustration);
        var headshot = Art(13, PictureKind.Performer) with { Portrayal = Id(21) };
        ArtworkChoice Choose(Guid? selected = null, bool hide = true, Guid? actor = null) => WorldArtwork.Choose(
            View(), Id(1), [portrait, other, art, headshot], PictureUse.Preview, 350, 1, selected, false, hide, actor);
        Assert.Null(Choose().Picture);
        Assert.Equal("Illustration", Choose(art.Id).Label);
        Assert.Null(Choose(headshot.Id).Picture);
        Assert.Equal("Performer portrait", Choose(headshot.Id, false).Label);
        Assert.Null(Choose(hide: false).Picture);
        Assert.Equal(portrait.Id, Choose(hide: false, actor: Id(21)).Picture);
        Assert.Equal(other.Id, Choose(portrait.Id, false, Id(22)).Picture);
    }

    [Fact]
    public void HiddenRelationshipCannotSupplyBackdropOrThumbnail()
    {
        var world = Art(15, PictureKind.World);
        var valley = Art(16, PictureKind.Place, 3);
        var cover = Art(17, PictureKind.Cover);
        ArtworkChoice Choose(long chapter, params WorldPicture[] items) => WorldArtwork.Choose(
            View(Reader(chapter)), Id(1), items, PictureUse.Backdrop, 1440, 2);
        Assert.Equal(world.Id, Choose(6, valley, world, cover).Picture);
        Assert.Equal(valley.Id, Choose(6, valley, cover).Picture);
        Assert.Equal(cover.Id, Choose(1, valley, cover).Picture);
        Assert.Null(Choose(1, valley).Picture);
        Assert.Equal(1920, Choose(1, cover).Width);
        var portrait = Art(18) with { Requires = Graph[2].Fact };
        Assert.Null(WorldArtwork.Choose(View(Reader(1)), Id(1), [portrait], PictureUse.Thumbnail, 90).Picture);
        Assert.Equal(portrait.Id, WorldArtwork.Choose(View(), Id(1), [portrait], PictureUse.Thumbnail, 90).Picture);
    }
}
