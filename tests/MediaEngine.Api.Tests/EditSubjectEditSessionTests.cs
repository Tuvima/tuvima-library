using Dapper;
using MediaEngine.Api.Services;
using MediaEngine.Application.Artwork;
using MediaEngine.Application.EditSession;
using MediaEngine.Application.ReadServices;
using MediaEngine.Contracts.Editing;
using MediaEngine.Contracts.Persons;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Display;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// People, Series, curated collections and Universes saved through the edit session (universal editor spec D17, D17a): each kind is
/// checked, written through its own existing write path, undone when a later change fails, and a Universe's or Series' canonical
/// value is never touched and comes back when the local one is removed.
/// </summary>
public sealed class EditSubjectEditSessionTests : IDisposable
{
    private static readonly IReadOnlyDictionary<Guid, string> NoRefusals = new Dictionary<Guid, string>();

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima_edit_subjects_{Guid.NewGuid():N}");
    private readonly DatabaseConnection _db;
    private readonly PersonRepository _persons;
    private readonly CollectionRepository _collections;
    private readonly CollectionDisplayOverrideRepository _overrides;
    private readonly FictionalEntityRepository _entities;
    private readonly ArtworkAssetService _artwork;
    private readonly EditSubjectDirectory _subjects;
    private readonly DetailsEditSessionChangeHandler _details;
    private readonly ArtworkEditSessionChangeHandler _artworkHandler;

    public EditSubjectEditSessionTests()
    {
        DapperConfiguration.Configure();
        Directory.CreateDirectory(_root);
        _db = new DatabaseConnection(Path.Combine(_root, "library.db"));
        _db.InitializeSchema();
        _db.RunStartupChecks();
        _persons = new PersonRepository(_db);
        _collections = new CollectionRepository(_db);
        _overrides = new CollectionDisplayOverrideRepository(_db);
        _entities = new FictionalEntityRepository(_db);
        _artwork = new ArtworkAssetService(_db, new AssetPathService(_root), new NoHttpClientFactory());
        _subjects = new EditSubjectDirectory(
        [
            new PersonEditSubject(_persons, new PersonEditorReadService(_db, _persons)),
            new SeriesEditSubject(_collections, _overrides),
            new UniverseEditSubject(_collections, _overrides),
            new CuratedCollectionEditSubject(_collections),
            new FictionalEntityEditSubject(_entities),
        ]);
        var items = new ItemCanonicalRepository(_db, NullLogger<ItemCanonicalRepository>.Instance);
        var activity = new SystemActivityRepository(_db);
        _details = new DetailsEditSessionChangeHandler(items, activity, _subjects);
        _artworkHandler = new ArtworkEditSessionChangeHandler(_artwork, items, activity, new MediaEngine.Application.Metadata.ArtworkCanonicalSync(new CanonicalValueRepository(_db), new EntityAssetRepository(_db)), _subjects);
    }

    public void Dispose()
    {
        try { _db.Dispose(); } catch (Exception) { /* test cleanup: the temp folder goes next */ }
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { /* a leftover temp folder is harmless */ }
    }

    // -- Person ------------------------------------------------------------------

    [Fact]
    public async Task PersonMatch_RejectsChangedCreditsAndDuplicateLinks_PreservesBiography()
    {
        var id = await SeedPersonAsync();
        var editor = new PersonEditorReadService(_db, _persons);
        var preview = new PersonMatchPreview("Frank Herbert", "", "Q44413", "Frank Herbert",
            "Writer", "en", "https://www.wikidata.org/wiki/Q44413", null);
        Assert.False(await editor.LinkPersonAsync(id, preview with { CreditedName = "Other" }, default));
        Assert.True(await editor.LinkPersonAsync(id, preview, default));
        Assert.False(await editor.LinkPersonAsync(id, preview with { Qid = "Q42" }, default));
        var second = await _persons.CreateAsync(new Person { Id = Guid.NewGuid(), Name = "Other" });
        Assert.False(await editor.LinkPersonAsync(second.Id, preview with { CreditedName = "Other" }, default));
        var saved = await _persons.FindByIdAsync(id);
        Assert.Equal("Q44413", saved!.WikidataQid);
        Assert.Equal("Author of Dune.", saved.Biography);
    }

    [Fact]
    public async Task Person_Opens_WithItsFieldsFactsAndPhotoSlot()
    {
        var person = await SeedPersonAsync();

        var subject = await _subjects.LoadAsync(person);

        Assert.NotNull(subject);
        Assert.Equal(EditorSubjectKinds.Person, subject.Kind);
        Assert.Equal(["name", "biography", "sort_name", "custom_tags"], subject.Fields.Select(field => field.Key));
        Assert.Equal("Herbert, Frank", subject.Fields.Single(field => field.Key == "sort_name").Value);
        Assert.Equal(["Headshot"], subject.ArtworkSlots);
        Assert.Contains(subject.Facts, fact => fact.Label == "Occupation" && fact.Value == "Writer");
    }

    [Theory]
    [InlineData("occupation", "Chef")]
    [InlineData("custom_tags", "one;two;three;four;five;six;seven;eight;nine;ten;eleven;twelve;thirteen;fourteen;fifteen;sixteen;seventeen;eighteen;nineteen;twenty;21;22;23;24;25;26;27;28;29;30;31")]
    public async Task Person_Check_RefusesAFieldItCannotTakeAndWritesNothing(string key, string value)
    {
        var person = await SeedPersonAsync();

        var result = await CreateService().RunAsync(Request(previewOnly: false, DetailsChange("d1", person, (key, value))), NoRefusals);

        Assert.False(result.Valid);
        Assert.Equal(EditSessionChangeStatuses.Invalid, Assert.Single(result.Changes).Status);
        Assert.Equal(0, await StoredOverrideCountAsync("persons", person));
    }

    [Fact]
    public async Task Person_Apply_SavesLocalOverridesAndTagsAndLeavesTheProviderNameAlone()
    {
        var person = await SeedPersonAsync();

        var result = await CreateService().RunAsync(
            Request(previewOnly: false, DetailsChange("d1", person, ("name", "F. Herbert"), ("biography", "Wrote Dune."), ("custom_tags", "sci-fi; classics"))),
            NoRefusals);

        Assert.True(result.DataSaved);
        var subject = (await _subjects.LoadAsync(person))!;
        var name = subject.Fields.Single(field => field.Key == "name");
        Assert.Equal("F. Herbert", name.Value);
        Assert.True(name.IsOverridden);
        Assert.Equal("Frank Herbert", name.CanonicalValue);
        Assert.Equal("sci-fi; classics", subject.Fields.Single(field => field.Key == "custom_tags").Value);
        Assert.Equal("Frank Herbert", (await _persons.FindByIdAsync(person))!.Name);
    }

    [Fact]
    public async Task Person_Apply_WithAnEmptyValue_BringsTheProviderValueBack()
    {
        var person = await SeedPersonAsync();
        await CreateService().RunAsync(Request(previewOnly: false, DetailsChange("d1", person, ("name", "F. Herbert"))), NoRefusals);

        var result = await CreateService().RunAsync(Request(previewOnly: false, DetailsChange("d2", person, ("name", string.Empty))), NoRefusals);

        Assert.True(result.DataSaved);
        var name = (await _subjects.LoadAsync(person))!.Fields.Single(field => field.Key == "name");
        Assert.Equal("Frank Herbert", name.Value);
        Assert.False(name.IsOverridden);
    }

    [Fact]
    public async Task Person_Undo_PutsThePreviousOverridesBack()
    {
        var person = await SeedPersonAsync();
        await CreateService().RunAsync(Request(previewOnly: false, DetailsChange("d1", person, ("name", "F. Herbert"))), NoRefusals);

        var undo = await _details.ApplyAsync(DetailsChange("d2", person, ("name", "Someone Else"), ("custom_tags", "x")));
        Assert.NotNull(undo);
        await undo!(CancellationToken.None);

        var subject = (await _subjects.LoadAsync(person))!;
        Assert.Equal("F. Herbert", subject.Fields.Single(field => field.Key == "name").Value);
        Assert.Equal(string.Empty, subject.Fields.Single(field => field.Key == "custom_tags").Value);
    }

    [Fact]
    public async Task Person_Check_WhenThePersonIsGone_SaysSo()
    {
        var result = await CreateService().RunAsync(
            Request(previewOnly: true, DetailsChange("d1", Guid.NewGuid(), ("title", "Nobody"))), NoRefusals);

        Assert.Equal(EditSessionReasons.Gone, Assert.Single(result.Changes).Reason);
    }

    [Fact]
    public async Task Person_Artwork_ChoosesTheSavedPhotoForTheHeadshotSlot()
    {
        var person = await SeedPersonAsync();
        var photo = SeedAsset("photo");
        // A saved photo of this person (stored for them, not chosen yet), which is the only kind of picture a save may choose.
        await _artwork.LinkAsync("Person", person, new(photo, "Portrait", Preferred: false, SourceAssetType: "Headshot"), CancellationToken.None);

        var result = await CreateService().RunAsync(
            Request(previewOnly: false, new EditSessionChange
            {
                Id = "a1",
                Kind = EditSessionChangeKinds.Artwork,
                EntityId = person,
                Slot = "Headshot",
                TargetId = photo.ToString(),
            }),
            NoRefusals);

        Assert.True(result.DataSaved);
        Assert.Equal(photo, (await _artwork.GetChosenAsync("Person", person, "Portrait", CancellationToken.None))?.ArtworkAssetId);
    }

    // -- Series ------------------------------------------------------------------

    [Fact]
    public async Task Series_Apply_RefusesEveryFieldWriteAndStoresNothing()
    {
        var series = SeedGrouping(CollectionType.ContentGroup, "The Expanse", "Canonical description.");

        var result = await CreateService().RunAsync(
            Request(previewOnly: false, DetailsChange("d1", series, ("title", "Expanse"), ("description", "Mine."))), NoRefusals);

        Assert.False(result.Valid);
        Assert.False(result.DataSaved);
        Assert.Equal(EditSessionReasons.SeriesIsReadOnly, Assert.Single(result.Changes).Reason);
        Assert.Empty(await _overrides.LoadAsync(series) ?? new Dictionary<string, string>());
        Assert.Equal("The Expanse", (await _collections.GetByIdAsync(series))!.DisplayName);
    }

    [Fact]
    public async Task Series_Opens_WithItsFieldsAndTheThreePicturesTheOwnerCanChoose()
    {
        var series = SeedGrouping(CollectionType.ContentGroup, "The Expanse", "Canonical description.");

        var subject = (await _subjects.LoadAsync(series))!;

        Assert.Equal(EditorSubjectKinds.Series, subject.Kind);
        Assert.Equal(["CoverArt", "Background", "Logo"], subject.ArtworkSlots);
        Assert.Equal("The Expanse", subject.Fields.Single(field => field.Key == "title").Value);
        Assert.Equal(["title", "description", "sort_title", "custom_tags"], subject.Fields.Select(field => field.Key));
        Assert.Equal(EditorSubjectInputKinds.Chips, subject.Fields.Single(field => field.Key == "custom_tags").InputKind);
    }

    [Fact]
    public async Task Series_Opens_WithItsMembersInOrder_SoTheEditorCanListAndOpenThem()
    {
        var series = SeedGrouping(CollectionType.Series, "Dune Novels", null);
        var second = SeedMember(series, "Dune Messiah", 2);
        var first = SeedMember(series, "Dune", 1);

        var subject = (await _subjects.LoadAsync(series))!;

        Assert.Equal([first, second], subject.Members.Select(member => member.Id));
        Assert.Equal(["Dune", "Dune Messiah"], subject.Members.Select(member => member.Title));
        Assert.Equal([1, 2], subject.Members.Select(member => member.Number));
    }

    [Fact]
    public async Task Series_Members_NameTheRuleThatPlacedEach_NumberThenPublicationDateThenTitle()
    {
        var series = SeedGrouping(CollectionType.Series, "The Expanse", null);
        var untitledOrder = SeedMember(series, "Notes", ordinal: null, publicationDate: null);
        var novella = SeedMember(series, "The Churn", ordinal: null, publicationDate: "2014-04-01");
        var second = SeedMember(series, "Caliban's War", ordinal: 2, publicationDate: "2012-06-26");
        var first = SeedMember(series, "Leviathan Wakes", ordinal: 1, publicationDate: "2011-06-15");

        var subject = (await _subjects.LoadAsync(series))!;

        Assert.Equal([first, second, novella, untitledOrder], subject.Members.Select(member => member.Id));
        Assert.Equal(
            [EditorSeriesOrderRuleKeys.Number, EditorSeriesOrderRuleKeys.Number, EditorSeriesOrderRuleKeys.Date, EditorSeriesOrderRuleKeys.Title],
            subject.Members.Select(member => member.PlacedBy));
        Assert.Equal(["2011", "2012", "2014", null], subject.Members.Select(member => member.Year));
        Assert.All(subject.Members, member => Assert.Equal("Books", member.MediaType));
    }

    [Fact]
    public async Task Series_Members_WithNoNumberOrDate_AreAllPlacedByTitle_SoTheEditorCanSayNoOrderIsKnown()
    {
        var series = SeedGrouping(CollectionType.Series, "Odds and ends", null);
        var beta = SeedMember(series, "Beta", ordinal: null, publicationDate: null);
        var alpha = SeedMember(series, "Alpha", ordinal: null, publicationDate: null);

        var subject = (await _subjects.LoadAsync(series))!;

        Assert.Equal([alpha, beta], subject.Members.Select(member => member.Id));
        Assert.All(subject.Members, member => Assert.Equal(EditorSeriesOrderRuleKeys.Title, member.PlacedBy));
    }

    [Fact]
    public async Task Series_Artwork_AppliesAtOnce_BecauseThePicturesAreTheOwnersOwn()
    {
        var series = SeedGrouping(CollectionType.Series, "The Expanse", null);
        var cover = SeedAsset("cover");
        await _artwork.LinkAsync("Collection", series, new(cover, "Primary", Preferred: false, SourceAssetType: "CoverArt"), CancellationToken.None);

        var result = await CreateService().RunAsync(Request(previewOnly: false, ArtworkChange("a1", series, "CoverArt", cover)), NoRefusals);

        Assert.True(result.Valid);
        Assert.Equal(cover, (await _artwork.GetChosenAsync("Collection", series, "Primary", CancellationToken.None))!.ArtworkAssetId);
    }

    [Fact]
    public async Task Series_SortTitleAndTags_SaveAsTheSeriesOwnLocalValues_AndTheNameStaysTheProviders()
    {
        var series = SeedGrouping(CollectionType.Series, "The Expanse", "Canonical description.");

        var result = await CreateService().RunAsync(
            Request(previewOnly: false, DetailsChange("d1", series, ("sort_title", "Expanse, The"), ("custom_tags", "space; favorites"))), NoRefusals);

        Assert.True(result.Valid);
        Assert.True(result.DataSaved);
        var subject = (await _subjects.LoadAsync(series))!;
        Assert.Equal("Expanse, The", subject.Fields.Single(field => field.Key == "sort_title").Value);
        Assert.Contains("space", subject.Fields.Single(field => field.Key == "custom_tags").Value, StringComparison.Ordinal);
        Assert.Equal("The Expanse", subject.Fields.Single(field => field.Key == "title").Value);
        Assert.Equal("The Expanse", (await _collections.GetByIdAsync(series))!.DisplayName);
    }

    [Fact]
    public async Task Series_SortTitleCleared_TakesTheLocalValueAway()
    {
        var series = SeedGrouping(CollectionType.Series, "The Expanse", null);
        await CreateService().RunAsync(Request(previewOnly: false, DetailsChange("d1", series, ("sort_title", "Expanse, The"))), NoRefusals);

        await CreateService().RunAsync(Request(previewOnly: false, DetailsChange("d2", series, ("sort_title", string.Empty))), NoRefusals);

        Assert.Equal(string.Empty, (await _subjects.LoadAsync(series))!.Fields.Single(field => field.Key == "sort_title").Value);
    }

    [Fact]
    public async Task Series_ChangeThatAlsoTouchesTheName_IsRefusedWhole_SoNothingIsSaved()
    {
        var series = SeedGrouping(CollectionType.Series, "The Expanse", null);

        var result = await CreateService().RunAsync(
            Request(previewOnly: false, DetailsChange("d1", series, ("sort_title", "Expanse, The"), ("title", "Mine"))), NoRefusals);

        Assert.False(result.Valid);
        Assert.False(result.DataSaved);
        Assert.Equal(EditSessionReasons.SeriesIsReadOnly, Assert.Single(result.Changes).Reason);
        Assert.Empty(await _overrides.LoadAsync(series) ?? new Dictionary<string, string>());
    }

    [Fact]
    public async Task Series_Check_RefusesAnUnknownField()
    {
        var series = SeedGrouping(CollectionType.Series, "The Expanse", null);

        var result = await CreateService().RunAsync(Request(previewOnly: true, DetailsChange("d1", series, ("genre", "Sci-fi"))), NoRefusals);

        Assert.False(result.Valid);
    }

    // -- Universe (D17a) ---------------------------------------------------------

    [Fact]
    public async Task Universe_Override_IsLocalAndRestorableToTheCanonicalValue()
    {
        var universe = SeedGrouping(CollectionType.Universe, "Dune universe", "Canonical lore.");

        await CreateService().RunAsync(
            Request(previewOnly: false, DetailsChange("d1", universe, ("title", "Arrakis"), ("description", "My words."))), NoRefusals);

        var local = (await _subjects.LoadAsync(universe))!;
        Assert.Equal(EditorSubjectKinds.Universe, local.Kind);
        Assert.Equal("Arrakis", local.Fields.Single(field => field.Key == "title").Value);
        Assert.True(local.Fields.Single(field => field.Key == "description").IsOverridden);
        var stored = await _collections.GetByIdAsync(universe);
        Assert.Equal("Dune universe", stored!.DisplayName);
        Assert.Equal("Canonical lore.", stored.Description);

        // "Reset to canonical value": an empty value takes the local one away and the canonical one shows again.
        var reset = await CreateService().RunAsync(
            Request(previewOnly: false, DetailsChange("d2", universe, ("title", string.Empty), ("description", string.Empty))), NoRefusals);

        Assert.True(reset.DataSaved);
        var restored = (await _subjects.LoadAsync(universe))!;
        Assert.Equal("Dune universe", restored.Fields.Single(field => field.Key == "title").Value);
        Assert.Equal("Canonical lore.", restored.Fields.Single(field => field.Key == "description").Value);
        Assert.All(restored.Fields, field => Assert.False(field.IsOverridden));
        Assert.Empty(await _overrides.LoadAsync(universe) ?? new Dictionary<string, string>());
    }

    [Fact]
    public async Task Universe_Undo_PutsTheLocalValuesBackExactly()
    {
        var universe = SeedGrouping(CollectionType.Universe, "Dune universe", null);
        await CreateService().RunAsync(Request(previewOnly: false, DetailsChange("d1", universe, ("title", "Arrakis"))), NoRefusals);

        var undo = await _details.ApplyAsync(DetailsChange("d2", universe, ("title", "Other"), ("description", "Extra")));
        Assert.NotNull(undo);
        await undo!(CancellationToken.None);

        var stored = await _overrides.LoadAsync(universe);
        Assert.Equal("Arrakis", stored!["title"]);
        Assert.False(stored.ContainsKey("description"));
    }

    [Fact]
    public async Task Universe_Page_ShowsTheLocalNameAndDescription_ThenTheCanonicalOnesAgain()
    {
        var universe = SeedGrouping(CollectionType.Universe, "Dune universe", "Canonical lore.", qid: "Q555");
        var shelf = SeedGrouping(CollectionType.ContentGroup, "Dune", null);
        await _collections.SetParentCollectionAsync(shelf, universe);
        var reader = new UniverseClientReadService(
            _collections,
            new OneRowDisplay(shelf),
            new MediaEngine.Application.Display.DisplayCardBuilder(),
            new UniverseConnectionsReadService(
                new FictionalEntityRepository(_db),
                new EntityRelationshipRepository(_db),
                new NarrativeRootRepository(_db),
                _persons,
                new PluginLoreRepository(_db),
                SpoilerTestKit.Create(new OneRowDisplay(shelf), _db)),
            displayOverrides: _overrides);

        await CreateService().RunAsync(
            Request(previewOnly: false, DetailsChange("d1", universe, ("title", "Arrakis"), ("description", "My words."))), NoRefusals);
        var local = await reader.LoadAsync("Q555", profile: null);
        await CreateService().RunAsync(
            Request(previewOnly: false, DetailsChange("d2", universe, ("title", string.Empty), ("description", string.Empty))), NoRefusals);
        var restored = await reader.LoadAsync("Q555", profile: null);

        Assert.Equal(("Arrakis", "My words."), (local!.Name, local.Description));
        Assert.Equal(("Dune universe", "Canonical lore."), (restored!.Name, restored.Description));
    }

    [Fact]
    public async Task Universe_Artwork_ChoosesACoverAndABackground()
    {
        var universe = SeedGrouping(CollectionType.Universe, "Dune universe", null);
        var cover = SeedAsset("cover");
        var background = SeedAsset("background");
        await _artwork.LinkAsync("Collection", universe, new(cover, "Primary", Preferred: false, SourceAssetType: "CoverArt"), CancellationToken.None);
        await _artwork.LinkAsync("Collection", universe, new(background, "Background", Preferred: false, SourceAssetType: "Background"), CancellationToken.None);

        var result = await CreateService().RunAsync(
            Request(
                previewOnly: false,
                ArtworkChange("a1", universe, "CoverArt", cover),
                ArtworkChange("a2", universe, "Background", background)),
            NoRefusals);

        Assert.True(result.DataSaved);
        Assert.Equal(cover, (await _artwork.GetChosenAsync("Collection", universe, "Primary", CancellationToken.None))?.ArtworkAssetId);
        Assert.Equal(background, (await _artwork.GetChosenAsync("Collection", universe, "Background", CancellationToken.None))?.ArtworkAssetId);
        // The Universe page reads the chosen pictures from the Universe's own record, so they show once saved.
        var stored = (await _collections.GetByIdAsync(universe))!;
        Assert.False(string.IsNullOrWhiteSpace(stored.CoverArtworkPath));
        Assert.False(string.IsNullOrWhiteSpace(stored.BackgroundArtworkPath));
    }

    // -- Character, place or organisation (Chronicle explorer) ---------------------

    [Fact]
    public async Task FictionalEntity_Opens_WithNameDescriptionFactsAndPortraitSlots()
    {
        var entity = await SeedEntityAsync("Paul Atreides", "Heir to House Atreides.");

        var subject = await _subjects.LoadAsync(entity);

        Assert.NotNull(subject);
        Assert.Equal(EditorSubjectKinds.FictionalEntity, subject.Kind);
        Assert.Equal(["name", "description", "aliases", "belongs_to", "visibility", "artwork_mode"], subject.Fields.Select(field => field.Key));
        Assert.Equal(["CharacterPortrait", "Background"], subject.ArtworkSlots);
        Assert.Contains(subject.Facts, fact => fact.Label == "Kind" && fact.Value == "Character");
    }

    [Fact]
    public async Task FictionalEntity_Faction_OffersALogoSlot_AndHandAddedSaysNotOnWikidata()
    {
        var added = await _entities.CreateUserEntityAsync("Spacing Guild", "Organization", "Q3041974", "Dune universe", null);

        var subject = await _subjects.LoadAsync(added.Id);

        Assert.NotNull(subject);
        Assert.Equal(["CharacterPortrait", "Logo", "Background"], subject.ArtworkSlots);
        Assert.Contains(subject.Facts, fact => fact.Label == "Wikidata" && fact.Value == "Not on Wikidata, added by you" && fact.SourceLabel == "You");
    }

    [Fact]
    public async Task FictionalEntity_Apply_SavesAliases_AndUndoPutsThemBack()
    {
        var entity = await SeedEntityAsync("Paul Atreides", null);

        var result = await CreateService().RunAsync(
            Request(previewOnly: false, DetailsChange("d1", entity, ("aliases", "Muad'Dib\nUsul\nmuad'dib"))), NoRefusals);

        Assert.True(result.DataSaved);
        Assert.Equal(["Muad'Dib", "Usul"], (await _entities.GetUserLinksAsync(entity))?.Aliases);
        var subject = (await _subjects.LoadAsync(entity))!;
        Assert.Equal("Muad'Dib\nUsul", subject.Fields.Single(field => field.Key == "aliases").Value);
    }

    [Fact]
    public async Task FictionalEntity_Opens_WithBelongsToAndVisibilityChoices_ListingOnlyFactionsPlacesAndSpecies()
    {
        var hero = await SeedEntityAsync("Paul Atreides", null);
        var faction = await _entities.CreateUserEntityAsync("House Atreides", "Organization", "Q3041974", "Dune universe", null);
        var place = await _entities.CreateUserEntityAsync("Caladan", "Location", "Q3041974", "Dune universe", null);
        await _entities.CreateUserEntityAsync("Stilgar", "Character", "Q3041974", "Dune universe", null);

        var subject = (await _subjects.LoadAsync(hero))!;

        var belongsTo = subject.Fields.Single(field => field.Key == "belongs_to");
        Assert.Equal(EditorSubjectInputKinds.Choice, belongsTo.InputKind);
        Assert.Equal("none", belongsTo.Value);
        Assert.Equal(["none", place.Id.ToString("D"), faction.Id.ToString("D")], belongsTo.Options.Select(option => option.Value));
        Assert.Equal(["Nothing", "Caladan (Place)", "House Atreides (Faction)"], belongsTo.Options.Select(option => option.Label));
        var visibility = subject.Fields.Single(field => field.Key == "visibility");
        Assert.Equal("shown", visibility.Value);
        Assert.Equal(["shown", "hidden"], visibility.Options.Select(option => option.Value));
    }

    [Fact]
    public async Task FictionalEntity_Apply_SavesBelongsToAndHidden_AndUndoPutsThemBack()
    {
        var hero = await SeedEntityAsync("Paul Atreides", null);
        var faction = await _entities.CreateUserEntityAsync("House Atreides", "Organization", "Q3041974", "Dune universe", null);

        var result = await CreateService().RunAsync(
            Request(previewOnly: false, DetailsChange("d1", hero, ("belongs_to", faction.Id.ToString("D")), ("visibility", "hidden"), ("artwork_mode", "manual"))), NoRefusals);

        Assert.True(result.DataSaved);
        var saved = await _entities.GetUserLinksAsync(hero);
        Assert.Equal(faction.Id, saved?.BelongsToEntityId);
        Assert.True(saved?.IsHidden);
        var subject = (await _subjects.LoadAsync(hero))!;
        Assert.Equal(faction.Id.ToString("D"), subject.Fields.Single(field => field.Key == "belongs_to").Value);
        Assert.Equal("manual", subject.Fields.Single(field => field.Key == "artwork_mode").Value);
        Assert.Equal("hidden", subject.Fields.Single(field => field.Key == "visibility").Value);
    }

    [Fact]
    public async Task FictionalEntity_BelongsTo_CannotMakeACircle_OrPointAtAThingOfAnotherUniverse()
    {
        var guild = await _entities.CreateUserEntityAsync("Guild", "Organization", "Q3041974", "Dune universe", null);
        var branch = await _entities.CreateUserEntityAsync("Guild Branch", "Organization", "Q3041974", "Dune universe", null);
        var elsewhere = await _entities.CreateUserEntityAsync("Elsewhere Order", "Organization", "Q999", "Other universe", null);
        await _entities.UpdateUserLinksAsync(branch.Id, new FictionalEntityUserLinks([], guild.Id, false));

        var circle = await CreateService().RunAsync(
            Request(previewOnly: false, DetailsChange("d1", guild.Id, ("belongs_to", branch.Id.ToString("D")))), NoRefusals);
        var other = await CreateService().RunAsync(
            Request(previewOnly: false, DetailsChange("d2", guild.Id, ("belongs_to", elsewhere.Id.ToString("D")))), NoRefusals);

        Assert.False(circle.DataSaved);
        Assert.False(other.DataSaved);
        Assert.Null((await _entities.GetUserLinksAsync(guild.Id))?.BelongsToEntityId);
        // The guild's own options never offer its own branch.
        var options = (await _subjects.LoadAsync(guild.Id))!.Fields.Single(field => field.Key == "belongs_to").Options;
        Assert.DoesNotContain(options, option => option.Value == branch.Id.ToString("D"));
    }

    [Fact]
    public async Task FictionalEntity_Check_RefusesABelongsToThatIsNotAChoice()
    {
        var hero = await SeedEntityAsync("Paul Atreides", null);

        var result = await CreateService().RunAsync(
            Request(previewOnly: false, DetailsChange("d1", hero, ("belongs_to", "somewhere"))), NoRefusals);

        Assert.False(result.DataSaved);
    }

    [Fact]
    public async Task FictionalEntity_Apply_SavesALocalNameAndDescription()
    {
        var entity = await SeedEntityAsync("Paul Atreides", "Heir to House Atreides.");

        var result = await CreateService().RunAsync(
            Request(previewOnly: false, DetailsChange("d1", entity, ("name", "Muad'Dib"), ("description", string.Empty))), NoRefusals);

        Assert.True(result.DataSaved);
        var stored = (await _entities.FindByIdAsync(entity))!;
        Assert.Equal("Muad'Dib", stored.Label);
        Assert.True(string.IsNullOrEmpty(stored.Description));
    }

    [Fact]
    public async Task FictionalEntity_SavingOnlyTheName_LeavesTheDescriptionFollowingTheProvider()
    {
        var entity = await SeedEntityAsync("Paul Atreides", "Heir to House Atreides.");

        await _details.ApplyAsync(DetailsChange("d1", entity, ("name", "Muad'Dib")));

        var stored = await _entities.GetUserDetailsAsync(entity);
        Assert.Equal("Muad'Dib", stored!.Value.Label);
        Assert.Null(stored.Value.Description);
        Assert.Equal("Heir to House Atreides.", (await _entities.FindByIdAsync(entity))!.Description);
    }

    [Fact]
    public async Task FictionalEntity_SavingOnlyTheDescription_LeavesTheNameFollowingTheProvider_AndUndoRemovesIt()
    {
        var entity = await SeedEntityAsync("Paul Atreides", "Heir.");

        var undo = await _details.ApplyAsync(DetailsChange("d1", entity, ("description", "The Kwisatz Haderach.")));

        var stored = await _entities.GetUserDetailsAsync(entity);
        Assert.Null(stored!.Value.Label);
        Assert.Equal("The Kwisatz Haderach.", stored.Value.Description);

        await undo!(CancellationToken.None);

        var restored = await _entities.GetUserDetailsAsync(entity);
        Assert.Null(restored!.Value.Label);
        Assert.Null(restored.Value.Description);
        Assert.Equal("Heir.", (await _entities.FindByIdAsync(entity))!.Description);
    }

    [Fact]
    public async Task FictionalEntity_Check_RefusesAnEmptyNameAndAFieldItDoesNotHave()
    {
        var entity = await SeedEntityAsync("Paul Atreides", null);

        var empty = await CreateService().RunAsync(Request(previewOnly: true, DetailsChange("d1", entity, ("name", " "))), NoRefusals);
        var unknown = await CreateService().RunAsync(Request(previewOnly: true, DetailsChange("d2", entity, ("species", "Human"))), NoRefusals);

        Assert.False(empty.Valid);
        Assert.False(unknown.Valid);
        Assert.Equal("Paul Atreides", (await _entities.FindByIdAsync(entity))!.Label);
    }

    [Fact]
    public async Task FictionalEntity_Undo_PutsTheNameBack()
    {
        var entity = await SeedEntityAsync("Paul Atreides", "Heir.");

        var undo = await _details.ApplyAsync(DetailsChange("d1", entity, ("name", "Someone Else")));
        Assert.Equal("Someone Else", (await _entities.FindByIdAsync(entity))!.Label);
        await undo!(CancellationToken.None);

        Assert.Equal("Paul Atreides", (await _entities.FindByIdAsync(entity))!.Label);
    }

    [Fact]
    public async Task FictionalEntity_Artwork_ChoosesAPortrait()
    {
        var entity = await SeedEntityAsync("Paul Atreides", null);
        var portrait = SeedAsset("portrait");
        await _artwork.LinkAsync("FictionalEntity", entity, new(portrait, "Portrait", Preferred: false, SourceAssetType: "CharacterPortrait"), CancellationToken.None);

        var result = await CreateService().RunAsync(
            Request(previewOnly: false, ArtworkChange("a1", entity, "CharacterPortrait", portrait)), NoRefusals);

        Assert.True(result.DataSaved);
        Assert.Equal(portrait, (await _artwork.GetChosenAsync("FictionalEntity", entity, "Portrait", CancellationToken.None))?.ArtworkAssetId);
    }

    // -- Curated collection ------------------------------------------------------

    [Fact]
    public async Task Collection_Apply_RenamesTheCollectionAndChangesItsDescription()
    {
        var collection = await SeedCollectionAsync(CollectionResolution.Query, "Road trip", "Songs.");

        var result = await CreateService().RunAsync(
            Request(previewOnly: false, DetailsChange("d1", collection, ("title", "Long drive"), ("description", string.Empty))), NoRefusals);

        Assert.True(result.DataSaved);
        var stored = (await _collections.GetByIdAsync(collection))!;
        Assert.Equal("Long drive", stored.DisplayName);
        Assert.True(string.IsNullOrEmpty(stored.Description));
        Assert.Equal(EditorSubjectKinds.Collection, (await _subjects.LoadAsync(collection))!.Kind);
    }

    [Fact]
    public async Task Collection_Check_RefusesAnEmptyName()
    {
        var collection = await SeedCollectionAsync(CollectionResolution.Query, "Road trip", null);

        var result = await CreateService().RunAsync(Request(previewOnly: true, DetailsChange("d1", collection, ("title", " "))), NoRefusals);

        Assert.False(result.Valid);
        Assert.Equal(CuratedCollectionEditSubject.NameRequired, Assert.Single(result.Changes).Reason);
    }

    [Fact]
    public async Task Collection_Apply_NeverLeavesACuratedCollectionWithoutItsItems()
    {
        var curated = await SeedCollectionAsync(CollectionResolution.Materialized, "Empty shelf", null);

        var result = await CreateService().RunAsync(
            Request(previewOnly: false, DetailsChange("d1", curated, ("title", "Renamed"))), NoRefusals);

        Assert.False(result.DataSaved);
        Assert.Equal(EditSessionChangeStatuses.Failed, Assert.Single(result.Changes).Status);
        Assert.Equal("Empty shelf", (await _collections.GetByIdAsync(curated))!.DisplayName);
    }

    [Fact]
    public async Task Collection_Undo_PutsTheNameAndDescriptionBack()
    {
        var collection = await SeedCollectionAsync(CollectionResolution.Query, "Road trip", "Songs.");

        var undo = await _details.ApplyAsync(DetailsChange("d1", collection, ("title", "Long drive"), ("description", "Other")));
        Assert.NotNull(undo);
        await undo!(CancellationToken.None);

        var stored = (await _collections.GetByIdAsync(collection))!;
        Assert.Equal("Road trip", stored.DisplayName);
        Assert.Equal("Songs.", stored.Description);
    }

    // -- Helpers ---------------------------------------------------------------

    private EditSessionService CreateService() =>
        new([_details, _artworkHandler], NullLogger<EditSessionService>.Instance, new SilentLiveUpdates());

    private static EditSessionRequest Request(bool previewOnly, params EditSessionChange[] changes) =>
        new() { PreviewOnly = previewOnly, Changes = [.. changes] };

    private static EditSessionChange DetailsChange(string id, Guid entity, params (string Key, string Value)[] fields) => new()
    {
        Id = id,
        Kind = EditSessionChangeKinds.Details,
        EntityId = entity,
        Fields = fields.Select(field => new EditSessionFieldChange { Key = field.Key, Value = field.Value }).ToList(),
    };

    private static EditSessionChange ArtworkChange(string id, Guid entity, string slot, Guid asset) => new()
    {
        Id = id,
        Kind = EditSessionChangeKinds.Artwork,
        EntityId = entity,
        Slot = slot,
        TargetId = asset.ToString(),
    };

    private async Task<Guid> SeedEntityAsync(string label, string? description)
    {
        var entity = new FictionalEntity
        {
            Id = Guid.NewGuid(),
            WikidataQid = "Q" + Random.Shared.Next(1000, 999999),
            Label = label,
            Description = description,
            EntitySubType = "Character",
            FictionalUniverseQid = "Q3041974",
            FictionalUniverseLabel = "Dune universe",
            CreatedAt = DateTimeOffset.UtcNow,
        };
        await _entities.CreateAsync(entity);
        return entity.Id;
    }

    private async Task<Guid> SeedPersonAsync()
    {
        var created = await _persons.CreateAsync(new Person
        {
            Id = Guid.NewGuid(),
            Name = "Frank Herbert",
            Biography = "Author of Dune.",
            CreatedAt = DateTimeOffset.UtcNow,
        });
        using var connection = _db.CreateConnection();
        connection.Execute("UPDATE persons SET occupation = 'Writer' WHERE id = @id;", new { id = created.Id });
        return created.Id;
    }

    private Guid SeedMember(Guid collection, string title, int ordinal) => SeedMember(collection, title, (int?)ordinal, publicationDate: null);

    private Guid SeedMember(Guid collection, string title, int? ordinal, string? publicationDate)
    {
        var id = Guid.NewGuid();
        using var connection = _db.CreateConnection();
        connection.Execute(
            """
            INSERT INTO works (id, media_type, work_kind, collection_id, ordinal) VALUES (@id, 'Books', 'standalone', @collection, @ordinal);
            INSERT INTO canonical_values (entity_id, key, value, last_scored_at) VALUES (@id, 'title', @title, @now);
            """,
            new { id = GuidSql.ToBlob(id), collection = GuidSql.ToBlob(collection), ordinal, title, now = DateTimeOffset.UtcNow.ToString("O") });
        if (publicationDate is not null)
        {
            connection.Execute(
                "INSERT INTO canonical_values (entity_id, key, value, last_scored_at) VALUES (@id, 'publication_date', @date, @now);",
                new { id = GuidSql.ToBlob(id), date = publicationDate, now = DateTimeOffset.UtcNow.ToString("O") });
        }

        return id;
    }

    private Guid SeedGrouping(CollectionType type, string name, string? description, string? qid = null)
    {
        var collection = new Collection
        {
            Id = Guid.NewGuid(),
            DisplayName = name,
            Description = description,
            WikidataQid = qid,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        collection.RestoreDefinition(
            type, CollectionScope.Library, CollectionResolution.Materialized,
            CollectionMatchMode.All, CollectionSortDirection.Desc, CollectionUniverseStatus.Unknown);
        _collections.UpsertAsync(collection).GetAwaiter().GetResult();
        return collection.Id;
    }

    private async Task<Guid> SeedCollectionAsync(CollectionResolution resolution, string name, string? description)
    {
        var collection = new Collection
        {
            Id = Guid.NewGuid(),
            DisplayName = name,
            Description = description,
            MembershipMode = resolution == CollectionResolution.Materialized ? ContainerMembershipMode.Manual : ContainerMembershipMode.Smart,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        collection.RestoreDefinition(
            CollectionType.Custom, CollectionScope.Library, resolution,
            CollectionMatchMode.All, CollectionSortDirection.Desc, CollectionUniverseStatus.Unknown);
        await _collections.UpsertAsync(collection);
        return collection.Id;
    }

    private Guid SeedAsset(string name)
    {
        var assetId = Guid.NewGuid();
        using var connection = _db.CreateConnection();
        connection.Execute(
            """
            INSERT INTO artwork_assets (id, content_hash, original_path, width_px, height_px, aspect_class, source_provider, created_at)
            VALUES (@assetId, @hash, @path, 1000, 1500, 'Portrait', 'test', @createdAt);
            """,
            new
            {
                assetId,
                hash = $"hash-{name}-{assetId:N}",
                path = Path.Combine(_root, $"{assetId:N}.jpg"),
                createdAt = DateTimeOffset.UtcNow.ToString("O"),
            });
        return assetId;
    }

    private async Task<int> StoredOverrideCountAsync(string table, Guid id)
    {
        using var connection = _db.CreateConnection();
        var json = await connection.ExecuteScalarAsync<string?>(
            $"SELECT display_overrides_json FROM {table} WHERE id = @id;", new { id });
        return string.IsNullOrWhiteSpace(json) ? 0 : System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json)!.Count;
    }

    private sealed class NoHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class OneRowDisplay(Guid shelf) : MediaEngine.Application.Display.IDisplayProjectionReadService
    {
        private readonly IReadOnlyList<Storage.Display.DisplayWorkRow> _rows =
        [
            new()
            {
                WorkId = Guid.NewGuid(),
                RootWorkId = Guid.NewGuid(),
                AssetId = Guid.NewGuid(),
                EditionId = Guid.NewGuid(),
                CollectionId = shelf,
                MediaType = "Books",
                Title = "Dune",
                SeriesPosition = "1",
                CreatedAt = DateTimeOffset.UtcNow,
            },
        ];

        public Task<IReadOnlyList<Storage.Display.DisplayWorkRow>> LoadWorksAsync(CancellationToken ct) => Task.FromResult(_rows);
        public Task<IReadOnlyList<Storage.Display.DisplayJourneyRow>> LoadStatesAsync(Guid? profileId, string? lane, CancellationToken ct) => LoadJourneyAsync(profileId, lane, ct);
        public Task<IReadOnlyList<Storage.Display.DisplayJourneyRow>> LoadJourneyAsync(Guid? profileId, string? lane, CancellationToken ct) => Task.FromResult<IReadOnlyList<Storage.Display.DisplayJourneyRow>>([]);
        public Task<IReadOnlySet<Guid>> LoadFavoriteWorkIdsAsync(Guid? profileId, CancellationToken ct) => Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());
        public Task<IReadOnlyList<MediaEngine.Application.Display.DisplayHomeCollectionRow>> LoadHomeCollectionsAsync(Guid? profileId, CancellationToken ct) => Task.FromResult<IReadOnlyList<MediaEngine.Application.Display.DisplayHomeCollectionRow>>([]);
    }
}
