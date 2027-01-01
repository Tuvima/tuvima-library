using System.Text.Json;
using Dapper;
using MediaEngine.Api.Endpoints;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Api.Tests;

public sealed class PrivateWorldTests
{
    [Fact]
    public void OnlyLocalTransferFieldsAreAccepted()
    {
        var options = JsonSerializerOptions.Web;
        var transfer = JsonSerializer.Deserialize<WorldTransfer>("""{"version":"1","import":{"format":1,"facts":[]}}""", options);
        Assert.Equal(1, transfer?.Import?.Format);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<WorldTransfer>(
            """{"version":"1","package":{"file":"AQ=="}}""", options));
    }

    private readonly Guid _owner = Guid.NewGuid();
    private readonly Guid _work = Guid.NewGuid();
    private readonly Guid _library = Guid.NewGuid();
    private StoryAccount Scope => new(_owner, _library, _work, _work);
    private PrivateWorld Read(WorldFile file, params WorldChange[] rows) =>
        PrivateWorldService.Prepare(Scope, file, rows, null, DateTimeOffset.UtcNow, out _);
    private static CrewEdit Example(string version) => new(version, Guid.NewGuid(), Name: "James Holden",
        Vessel: "Canterbury", Type: "spacecraft", Role: "executive_officer", Reference: "Chapter one",
        Confirmed: true, Introduction: true);
    private PrivateWorld Save(WorldFile file, WorldChange[] rows, CrewEdit edit, out WorldChange? row) =>
        PrivateWorldService.Prepare(Scope, file, rows, edit, DateTimeOffset.UtcNow, out row);

    [Fact]
    public void BeaconFollowsOnlyTheSelectedProfileDeviceAndExactCopy()
    {
        var asset = Guid.NewGuid();
        var device = new CompanionLiveDeviceDto { DeviceId = "screen", AssetId = asset, PositionSeconds = 40, DurationSeconds = 200 };
        var request = new BeaconRequest(_owner, "screen");
        LensRequest? ReadDevice(params CompanionLiveDeviceDto[] devices) => PrivateWorldEndpoints.LivePosition(
            new() { ProfileId = _owner, Devices = devices }, asset, request);
        Assert.Equal(20, ReadDevice(device)!.Percent);
        Assert.Equal(1, ReadDevice(device with { PositionSeconds = 2 })!.Percent);
        Assert.Null(ReadDevice(device with { DurationSeconds = null })!.Percent);
        Assert.Null(ReadDevice(device with { AssetId = Guid.NewGuid() }));
        Assert.Null(ReadDevice(device with { PlaybackState = "stopped" }));
        Assert.Null(ReadDevice(device with { DeviceId = "second" }));
        Assert.Null(ReadDevice(device, device));
        Assert.Null(ReadDevice());
        Assert.Null(PrivateWorldEndpoints.LivePosition(new() { ProfileId = Guid.NewGuid(), Devices = [device] }, asset, request));
    }

    [Fact]
    public void BiographyIsIndependentReversibleEvidenceAndCannotCreateAGraphNode()
    {
        var file = new WorldFile { Work = _work, Edition = Guid.NewGuid(), Position = 100 };
        var view = Save(file, [], Example(Read(file).Version), out var crew);
        var id = crew!.Character!.Value;
        var now = DateTimeOffset.UtcNow;
        var edit = new WorldArticleEdit(id, "Answers the distress call.", "Jim Holden", "Chapter two", false, 45);
        WorldChange? Write(WorldArticleEdit input) => PrivateWorldService.WriteArticle(view, [crew], input, now);
        Assert.Null(Write(edit with { Entry = Guid.NewGuid() }));
        Assert.Null(Write(edit with { Reference = " " }));
        Assert.Null(Write(edit with { SafeFromStart = true }));
        var article = Write(edit)!;
        var rows = new[] { crew, article };
        var visible = Read(file, rows);
        Assert.Equal(2, visible.Links.Length);
        Assert.Equal("Jim Holden", visible.Links.Single(x => x.From == id).Article?.Aliases);
        Assert.All(Read(file with { Position = 44 }, rows).Links, x => Assert.Null(x.Article));
        var reveal = PrivateWorldService.Lens(Scope, file, rows, [], SpoilerLevel.Strict, new(_owner, 10, article.Operation));
        Assert.Equal(edit.Introduction, reveal.Detail?.Target);
        Assert.All(reveal.Links, x => Assert.Null(x.Article));
        Assert.Null(PrivateWorldService.WriteArticle(visible, rows, edit, now));
        var replacement = PrivateWorldService.WriteArticle(visible, rows, edit with
        {
            Replace = article.Operation,
            Introduction = "A correction."
        }, now)!;
        var revised = Read(file, crew, article, replacement);
        var restored = Save(file, [crew, article, replacement], new(revised.Version, Guid.NewGuid(), Undo: replacement.Operation), out _);
        Assert.Equal(edit.Introduction, restored.Links.Single(x => x.From == id).Article?.Introduction);
    }

    [Fact]
    public void PortablePositionsRejectWrongKindsAndTextExcerpts()
    {
        Assert.True(PrivateWorldService.ValidPlacement(new("time", 4.5), "TV"));
        Assert.True(PrivateWorldService.ValidPlacement(new("page", 14), "Comics"));
        Assert.True(PrivateWorldService.ValidPlacement(new("text", 0, "epubcfi(/6/14!/4/2/6/1:20)"), "Books"));
        Assert.False(PrivateWorldService.ValidPlacement(new("text", 0, "epubcfi(/6/14!/4/2/6/1:20[private])"), "Books"));
        Assert.False(PrivateWorldService.ValidPlacement(new("page", 2.5), "Books"));
        Assert.False(PrivateWorldService.ValidPlacement(new("time", 10), "Comics"));
        Assert.False(PrivateWorldService.ValidPlacement(new("time", double.PositiveInfinity), "Movies"));
    }

    [Fact]
    public void PortableStoryRequiresTheReviewedCopyAndPreservesOrderWithoutLocalIds()
    {
        var file = new WorldFile { Work = _work, Edition = Guid.NewGuid(), Hash = "copy-one", Media = "Books", Position = 5 };
        var now = DateTimeOffset.UtcNow;
        var package = new WorldFileExchange(2, [
            new("Holden", "individual", "Crew", "executive_officer", "Canterbury", "spacecraft", "Opening", null),
            new("Distress call", "event", "TakesPlace", null, "Canterbury", "spacecraft", "Chapter two", 40),
            new("Holden", "individual", "Participates", null, "Distress call", "event", "Chapter two", 40)
        ], PrivateWorldService.PlacementKey(file));
        List<WorldChange>? Import(WorldFile destination, WorldFileExchange contents) =>
            PrivateWorldService.ImportStory(Scope, destination, [], contents, now);
        Assert.Null(Import(file with { Hash = "other-cut" }, package));
        Assert.Null(Import(file with { Hash = "" }, package with { CopyKey = null }));
        Assert.Null(Import(file, package with { Facts = [.. package.Facts, package.Facts[0]] }));
        var first = Import(file, package)!;
        var second = Import(file with { Edition = Guid.NewGuid() }, package)!;
        Assert.NotEqual(first[0].Craft, second[0].Craft);
        Assert.Equal(first[0].Craft, first[1].Craft);
        Assert.Equal(first[1].Character, first[2].Craft);
        Assert.Null(PrivateWorldService.ImportStory(Scope, file, first, package, now));
        Assert.Equal(2, Read(file, [.. first]).Links.Length);
        Assert.Equal(package.Facts.Select(x => x.Name), Read(file with { Position = 40 }, [.. first])
            .Links.Where(x => x.Forward).Select(x => x.Name));
    }

    [Fact]
    public void CanterburyRoundTripUsesOneShipAndOnlyVerifiedCurrentReveals()
    {
        var file = new WorldFile { Work = _work, Edition = Guid.NewGuid(), Position = 100 };
        var names = new[] { "Holden", "Naomi", "Alex", "Amos", "Shed" };
        var roles = new[] { "executive_officer", "chief_engineer", "pilot", "engineer", "medic" };
        var facts = names.Select((name, i) => new PortableWorldFact(name, "individual", "Crew", roles[i],
            "Canterbury", "spacecraft", "Leviathan Wakes", null)).ToArray();
        var rows = PrivateWorldService.Stage(Scope, file, [], facts, DateTimeOffset.UtcNow)!;
        Assert.Equal(5, rows.Count);
        Assert.Single(rows.Select(x => x.Craft).Distinct());
        Assert.Null(PrivateWorldService.Stage(Scope, file, rows, facts, DateTimeOffset.UtcNow));
        Assert.Null(PrivateWorldService.Stage(Scope, file, [], [facts[0] with { Reveal = 60 }], DateTimeOffset.UtcNow));
        rows[1] = rows[1] with { Reveal = 40 };
        rows[2] = rows[2] with { Reveal = 65 };
        LensView View(double? at, Guid? reveal = null, SpoilerLevel level = SpoilerLevel.Strict) =>
            PrivateWorldService.Lens(Scope, file, rows, [], level, new(_owner, at, reveal));
        Assert.Equal(rows[1].Operation, Assert.Single(View(null).Hidden));
        Assert.Equal(rows[2].Operation, Assert.Single(View(40).Hidden));
        Assert.Null(View(10, rows[2].Operation).Detail);
        Assert.Equal(6, View(null).Links.Length);
        Assert.Equal(8, View(40).Links.Length);
        Assert.Equal(10, View(70).Links.Length);
        Assert.Equal(10, View(0, level: SpoilerLevel.Everything).Links.Length);
        var rewind = View(10, rows[1].Operation, SpoilerLevel.UpToProgress);
        Assert.Equal("Naomi", rewind.Detail?.Name);
        Assert.Equal(6, rewind.Links.Length);
        Assert.DoesNotContain("Alex", JsonSerializer.Serialize(rewind), StringComparison.Ordinal);
        Assert.Null(View(10).Detail);
    }

    [Fact]
    public void MemoryUsesNumericCfiRangeEndsAndCannotExposePartialPassages()
    {
        var request = new LensRequest(_owner, Locator: "epubcfi(/6/4!/4/12/1:15)");
        Assert.True(PrivateWorldService.Reached(new("text", 0, "epubcfi(/6/4!/4/8,/1:1,/1:100)"), request));
        Assert.True(PrivateWorldService.Reached(new("text", 0, "epubcfi(/6/4!/4/12,/1:1,/1:15)"), request));
        Assert.False(PrivateWorldService.Reached(new("text", 0, "epubcfi(/6/4!/4/12,/1:1,/1:16)"), request));
        Assert.False(PrivateWorldService.Reached(new("text", 0, "epubcfi(/6/4!/4/12,/1:19,/1:1)"), request));
        Assert.False(PrivateWorldService.Reached(new("text", 0, "opaque"), request));
        Assert.False(PrivateWorldService.Reached(new("page", 4), request));
        Assert.True(PrivateWorldService.Reached(new("page", 4), request with { Page = 5 }));
        var live = PrivateWorldEndpoints.LivePosition(new()
        {
            ProfileId = _owner,
            Devices = [new() { DeviceId = "screen", AssetId = _work, PositionSeconds = 2, DurationSeconds = 10 }]
        }, _work, new(_owner, "screen", Recall: true, Selection: "James"));
        Assert.True(live!.Recall);
        Assert.False(live.IncludePassages);
    }

    [Fact]
    public async Task TitleContextRequiresAnAuthorizedExactWorkAndNeverCreatesAnEncounter()
    {
        DapperConfiguration.Configure();
        var path = Path.Combine(Path.GetTempPath(), $"lens-title-{Guid.NewGuid():N}.db");
        try
        {
            using var database = new DatabaseConnection(path);
            database.InitializeSchema();
            using var sql = database.CreateConnection();
            var asset = Guid.NewGuid();
            var args = new
            {
                work = _work,
                library = _library.ToString(),
                asset,
                edition = Guid.NewGuid(),
                other = Guid.NewGuid(),
                wikidata = MediaEngine.Domain.WellKnownProviders.Wikidata,
            };
            sql.Execute("""
                INSERT INTO works(id,media_type,wikidata_qid) VALUES(@work,'Books','Q100');
                INSERT INTO editions(id,work_id) VALUES(@edition,@work);
                INSERT INTO media_assets(id,edition_id,library_id,content_hash,file_path_root)
                    VALUES(@asset,@edition,@library,'original','synthetic');
                INSERT INTO canonical_values(entity_id,key,value,last_scored_at)
                    VALUES(@asset,'wikidata_qid','Q100',CURRENT_TIMESTAMP);
                INSERT INTO canonical_values(entity_id,key,value,last_scored_at,winning_provider_id) VALUES
                    (@work,'series','The crossing',CURRENT_TIMESTAMP,@wikidata),
                    (@work,'series_qid','Q110::The crossing',CURRENT_TIMESTAMP,@wikidata),
                    (@work,'franchise','Voyages',CURRENT_TIMESTAMP,@wikidata),
                    (@work,'franchise_qid','Q109::Voyages',CURRENT_TIMESTAMP,@wikidata);
                INSERT INTO canonical_value_arrays(entity_id,key,ordinal,value,value_qid) VALUES
                    (@work,'characters',0,'Mira','Q101'),(@work,'narrative_location',0,'Port','Q102'),
                    (@work,'main_subject',0,'Exploration','Q103'),(@work,'characters',1,'No match',NULL),
                    (@work,'based_on',0,'Original novel','Q106'),(@work,'derivative_work',0,'Film','Q107'),
                    (@work,'fictional_universe',0,'The islands','Q108'),(@work,'genre',0,'Fantasy','Q111'),
                    (@work,'set_in_period',0,'Victorian era','Q113'),
                    (@work,'based_on',1,'Self','Q100'),(@work,'genre',1,'Fantasy','Q111'),
                    (@other,'derivative_work',0,'Another film','Q112'),
                    (@work,'characters',2,'Q104','Q104'),(@other,'characters',0,'Other title','Q105');
                """, args);
            var service = new PrivateWorldService(database);
            Task<LensView?> Read(SpoilerLevel level, bool allowed = true) =>
                service.LensAsync(asset, new(_owner, 100, Recall: true, Selection: "Mira"),
                    () => Task.FromResult(allowed), () => Task.FromResult(level), default);
            Assert.Null(await Read(SpoilerLevel.Everything, false));
            Assert.Empty((await Read(SpoilerLevel.Strict))!.Links);
            Assert.Empty((await Read(SpoilerLevel.UpToProgress))!.Links);
            var view = (await Read(SpoilerLevel.Everything))!;
            Assert.Equal(["Character", "Setting", "Subject", "BasedOn", "DerivativeWork", "Universe",
                "Franchise", "Series", "Period", "Genre"], view.Links.Where(x => x.Forward).Select(x => x.Relation));
            Assert.Equal(20, view.Links.Length);
            Assert.All(view.Links.Where(x => x.Forward), link =>
                Assert.Single(view.Links, inverse => !inverse.Forward && inverse.Relation == link.Relation));
            Assert.All(view.Links, link => Assert.Null(link.Placement));
            Assert.Empty(view.Memory!.Encounters);
            Assert.Empty(view.Memory.Timeline);
            sql.Execute("""
                UPDATE canonical_values SET needs_review=1 WHERE entity_id=@work AND key='series_qid';
                UPDATE canonical_values SET value='Renamed' WHERE entity_id=@work AND key='franchise';
                """, args);
            var changed = (await Read(SpoilerLevel.Everything))!;
            Assert.DoesNotContain(changed.Links, x => x.Relation is "Series" or "Franchise");
            Assert.Contains(changed.Links, x => x.Relation == "DerivativeWork");
            sql.Execute("UPDATE canonical_values SET needs_review=1 WHERE entity_id=@asset", args);
            Assert.Empty((await Read(SpoilerLevel.Everything))!.Links);
            sql.Execute("""
                UPDATE canonical_values SET needs_review=0 WHERE entity_id=@asset;
                INSERT INTO vault_libraries(library_id,adults_confirmed_at,created_at,updated_at)
                    VALUES(@library,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP);
                """, args);
            Assert.Empty((await Read(SpoilerLevel.Everything))!.Links);
        }
        finally
        {
            TestTemp.ReleaseSqlitePool(path);
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                File.Delete(path + suffix);
            }
        }
    }

    [Fact]
    public async Task HouseholdCopiesRespectProfileEditionAndIndependentBookmarkLabels()
    {
        DapperConfiguration.Configure();
        var path = Path.Combine(Path.GetTempPath(), $"lens-{Guid.NewGuid():N}.db");
        try
        {
            using var database = new DatabaseConnection(path);
            database.InitializeSchema();
            using var sql = database.CreateConnection();
            var asset = Guid.NewGuid();
            var reader = Guid.NewGuid();
            var other = Guid.NewGuid();
            var mark = Guid.NewGuid();
            var personal = Guid.NewGuid();
            var args = new
            {
                owner = _owner,
                work = _work,
                library = _library.ToString(),
                asset,
                reader,
                other,
                mark,
                personal,
                global = Guid.NewGuid(),
                edition = Guid.NewGuid(),
                home = Guid.NewGuid()
            };
            sql.Execute("""
                INSERT INTO households(id,name,created_at) VALUES(@home,'Home',datetime('now'));
                INSERT INTO profiles(id,display_name,created_at,household_id) VALUES
                    (@owner,'Author',datetime('now'),@home),(@reader,'Reader',datetime('now'),@home),
                    (@other,'Other',datetime('now'),NULL);
                INSERT INTO works(id,media_type,wikidata_match_locked) VALUES(@work,'TV',1);
                INSERT INTO editions(id,work_id) VALUES(@edition,@work);
                INSERT INTO media_assets(id,edition_id,library_id,content_hash,file_path_root)
                    VALUES(@asset,@edition,@library,'original','synthetic');
                INSERT INTO audiobook_bookmarks(id,profile_id,work_id,asset_id,position_seconds,label,note,created_at,is_global)
                    VALUES(@mark,@owner,@work,@asset,30,'Private label','Private note',datetime('now'),0),
                          (@personal,@reader,@work,@asset,30,'Mine',NULL,datetime('now'),0),
                          (@global,@owner,@work,@asset,30,'Library',NULL,datetime('now'),1);
                """, args);
            var service = new PrivateWorldService(database);
            sql.Execute("INSERT INTO canonical_values(entity_id,key,value,last_scored_at) VALUES(@asset,'episode_number','4',CURRENT_TIMESTAMP)", args);
            var lookup = new LensRequest(_owner, 99, Seconds: 30, Page: 15, Source: new("episode", 4));
            var viewed = await service.LensAsync(asset, lookup, () => Task.FromResult(true),
                () => Task.FromResult(SpoilerLevel.Strict), default);
            Assert.Equal(new LensPosition("episode", 4), viewed?.Position);
            Assert.Empty(viewed!.Marks!);
            Assert.Null(await service.LensAsync(asset, lookup with { Source = new("episode", 3) }, () => Task.FromResult(true),
                () => Task.FromResult(SpoilerLevel.Strict), default));
            Assert.Null(await service.LensAsync(asset, lookup, () => Task.FromResult(false),
                () => Task.FromResult(SpoilerLevel.Strict), default));
            var chapter = lookup with { Source = new("chapter", 2) };
            Assert.True(PrivateWorldService.Reached(new("text", 0, "epubcfi(/6/2!/4/2/1:0)"), chapter));
            Assert.False(PrivateWorldService.Reached(new("text", 0, "epubcfi(/6/4!/4/2/1:0)"), chapter));
            Task<Guid?> Owner() => Task.FromResult<Guid?>(_owner);
            Task<bool> Allow() => Task.FromResult(true);
            Task<LensView?> ReadLens(double seconds) => service.LensAsync(asset, new(reader, Seconds: seconds),
                Allow, () => Task.FromResult(SpoilerLevel.Strict), default);
            var empty = await service.ExecuteAsync(asset, null, Owner, _ => Allow(), default);
            var saved = await service.ExecuteAsync(asset, Example(empty!.Version), Owner, _ => Allow(), default);
            var member = saved!.Links.Single(x => x.Forward);
            var moment = new WorldEventEdit(mark, "Distress signal", member.To, [member.From], "Chapter one", 35);
            Assert.NotNull(await service.TransferAsync(asset, new(saved.Version, Event: moment), Owner, default));
            var atPoint = await service.LensAsync(asset, new(_owner, 35, Seconds: 30), Allow,
                () => Task.FromResult(SpoilerLevel.Strict), default);
            var point = atPoint!.Links.Single(x => x.Forward && x.Relation == "TakesPlace").Placement;
            Assert.Equal(new PortableWorldPlacement("time", 30), point);
            Assert.Contains(atPoint.Marks!, x => x.Category == "World" && x.Label == "Distress signal");
            Assert.Null(atPoint.Memory);
            sql.Execute("""
                INSERT INTO user_states(user_id,asset_id,content_hash,progress_pct,last_accessed)
                    VALUES(@owner,@asset,'original',35,datetime('now','-8 days'));
                UPDATE user_states SET last_accessed=datetime('now') WHERE user_id=@owner;
                INSERT INTO fictional_entities(id,wikidata_qid,label,entity_sub_type,created_at)
                    VALUES(@entity,'Q123','James Holden','Character',datetime('now'));
                INSERT INTO subtitle_index_tracks(id,asset_id,source_kind,state,source_stamp,indexed_at)
                    VALUES(@track,@asset,'Embedded','Indexed','example',datetime('now'));
                INSERT INTO subtitle_lines(track_id,line_index,start_ms,end_ms,text) VALUES
                    (@track,0,5000,6000,'Meet James Holden'),(@track,1,8000,9000,'James Holden: Yes'),
                    (@track,2,29000,31000,'James Holden: too early'),(@track,3,38000,40000,'James Holden!');
                INSERT INTO subtitle_name_tags(track_id,entity_id,window_start_ms,window_end_ms,first_line_index,last_line_index,mention_count,matched_text)
                    VALUES(@track,@entity,5000,40000,0,3,4,'James Holden');
                """, new { owner = _owner, asset, entity = Guid.NewGuid(), track = Guid.NewGuid() });
            sql.Execute("""
                UPDATE works SET wikidata_qid='Q456' WHERE id=@work;
                INSERT INTO fictional_entity_work_links(id,appearance_key,entity_id,work_qid)
                    SELECT @id,'test',id,'Q456' FROM fictional_entities WHERE wikidata_qid='Q123';
                """, new { work = _work, id = Guid.NewGuid() });
            var recall = new LensRequest(_owner, 35, Seconds: 30, Recall: true, Selection: "James Holden");
            foreach (var level in new[] { SpoilerLevel.Strict, SpoilerLevel.UpToProgress, SpoilerLevel.Everything })
            {
                var memory = await service.LensAsync(asset, recall, Allow, () => Task.FromResult(level), default);
                Assert.True(memory!.OfferRecap);
                Assert.Contains(memory.Memory!.Timeline, item => item.Kind == "Bookmark" && item.Source == "Library");
                Assert.Equal(["Mention", "Speaker", "Appearance"], memory.Memory!.Encounters.Select(row => row.Kind));
                Assert.Contains(memory.Memory.Timeline, item => item.Kind == "Event" && item.Label == "Distress signal");
                Assert.DoesNotContain("Private note", JsonSerializer.Serialize(memory));
                var rewind = await service.LensAsync(asset, recall with { Seconds = 7 }, Allow, () => Task.FromResult(level), default);
                Assert.Equal("Mention", Assert.Single(rewind!.Memory!.Encounters).Kind);
                Assert.Empty(rewind.Memory.Timeline);
                Assert.Equal("James", rewind.Scene?.Name);
                Assert.Null(rewind.Scene?.Speaker);
            }
            // These words have no entity or ingestion tags. The second reference spans two cues.
            sql.Execute("""
                UPDATE subtitle_index_tracks SET language='eng' WHERE asset_id=@asset;
                INSERT INTO subtitle_lines(track_id,line_index,start_ms,end_ms,text)
                    SELECT id,4,42000,44000,'Visit Port Meridian tonight' FROM subtitle_index_tracks WHERE asset_id=@asset
                    UNION ALL SELECT id,5,45000,46000,'Return to Port' FROM subtitle_index_tracks WHERE asset_id=@asset
                    UNION ALL SELECT id,6,47000,48000,'Meridian at dusk' FROM subtitle_index_tracks WHERE asset_id=@asset
                    UNION ALL SELECT id,7,49000,50000,'Port Meridianville' FROM subtitle_index_tracks WHERE asset_id=@asset
                    UNION ALL SELECT id,8,51000,52000,'Port' FROM subtitle_index_tracks WHERE asset_id=@asset
                    UNION ALL SELECT id,9,60000,61000,'Meridian' FROM subtitle_index_tracks WHERE asset_id=@asset;
                INSERT INTO subtitle_index_tracks(id,asset_id,source_kind,state,source_stamp,language,indexed_at)
                    VALUES(@alternate,@asset,'Embedded','Indexed','second','fra',datetime('now'));
                INSERT INTO subtitle_lines(track_id,line_index,start_ms,end_ms,text)
                    VALUES(@alternate,0,1000,2000,'Port Meridian');
                """, new { asset, alternate = Guid.NewGuid() });
            async Task<LensMoment[]> Lookup(double seconds, string term = "port meridian") =>
                (await service.LensAsync(asset, recall with { Selection = term, Seconds = seconds }, Allow,
                    () => Task.FromResult(SpoilerLevel.Strict), default))!.Memory!.Encounters;
            Assert.Equal("Event", Assert.Single(await Lookup(30, "signal")).Kind);
            Assert.Empty(await Lookup(29, "signal"));
            Assert.Equal("Bookmark", Assert.Single(await Lookup(30, "label")).Kind);
            Assert.Empty(await Lookup(29, "label"));
            Assert.Empty(await Lookup(30, "note"));
            sql.Execute("""
                INSERT INTO notebook_annotations(id,profile_id,asset_id,original_hash,source_json,notebook,created_at)
                    VALUES(@id,@owner,@asset,'original',@save,@details,datetime('now'));
                """, new
            {
                id = Guid.NewGuid(),
                owner = _owner,
                asset,
                save = """{"Kind":"lens","Position":{"Seconds":12.5,"EndSeconds":25},"Label":"Harbour scene"}""",
                details = """{"Note":"Do not share"}""",
            });
            async Task<LensView> Timeline(double seconds, bool include = true) =>
                (await service.LensAsync(asset, recall with { Selection = "Harbour", Seconds = seconds, IncludePassages = include },
                    Allow, () => Task.FromResult(SpoilerLevel.Strict), default))!;
            Assert.Empty((await Timeline(24)).Memory!.Encounters);
            Assert.Empty((await Timeline(25, false)).Memory!.Encounters);
            var completed = await Timeline(25);
            var scene = Assert.Single(completed.Memory!.Encounters);
            Assert.Equal(12.5, scene.Position.Position);
            Assert.Contains(scene, completed.Memory.Timeline);
            Assert.DoesNotContain("Do not share", JsonSerializer.Serialize(completed));
            var places = await Lookup(62);
            Assert.Equal([42d, 45d], places.Select(x => x.Position.Position));
            Assert.All(places, place => Assert.Equal(("Mention", "Subtitle", null), (place.Kind, place.Source, place.Reference)));
            Assert.Equal(42d, Assert.Single(await Lookup(47.999)).Position.Position);
            Assert.Empty(await Lookup(43));
            sql.Execute("""
                INSERT INTO fictional_entity_user_overrides(entity_id,is_hidden)
                    SELECT id,1 FROM fictional_entities WHERE wikidata_qid='Q123';
                """);
            Assert.Empty(await Lookup(10, "Holden"));
            var otherProfile = await service.LensAsync(asset, recall with { Profile = reader }, Allow,
                () => Task.FromResult(SpoilerLevel.Strict), default);
            Assert.False(otherProfile!.OfferRecap);
            Assert.DoesNotContain("Private label", JsonSerializer.Serialize(otherProfile));
            Assert.DoesNotContain("Distress signal", JsonSerializer.Serialize(otherProfile));
            var hiddenEvent = await service.LensAsync(asset, recall with { Percent = 34 }, Allow,
                () => Task.FromResult(SpoilerLevel.Strict), default);
            var oneOff = await service.LensAsync(asset, recall with { Percent = 34, Reveal = Assert.Single(hiddenEvent!.Hidden) },
                Allow, () => Task.FromResult(SpoilerLevel.Strict), default);
            Assert.NotNull(oneOff!.Detail);
            Assert.DoesNotContain("Distress signal", JsonSerializer.Serialize(oneOff.Memory));
            var early = await service.LensAsync(asset, new(_owner, 34, Seconds: 30), Allow, () => Task.FromResult(SpoilerLevel.Strict), default);
            Assert.DoesNotContain("Distress signal", JsonSerializer.Serialize(early), StringComparison.Ordinal);
            var reached = await service.LensAsync(asset, new(_owner, 35), Allow, () => Task.FromResult(SpoilerLevel.Strict), default);
            Assert.Equal(2, reached!.Links.Count(x => x.Name == "Distress signal"));
            var current = await service.ExecuteAsync(asset, null, Owner, _ => Allow(), default);
            var transfer = new WorldTransfer(current!.Version, reader, [saved.Receipt!.Value], "");
            Assert.Null(await service.TransferAsync(asset, transfer with { Recipient = other }, Owner, default));
            Assert.NotNull(await service.TransferAsync(asset, transfer, Owner, default));
            Assert.Null(await service.TransferAsync(asset, transfer, Owner, default));
            Assert.True(await service.CopyAsync(asset, new(_owner, mark, reader, "Shared", "Signal"), Allow, default));
            Assert.False(await service.CopyAsync(asset, new(_owner, mark, other, "Shared", "Signal"), Allow, default));
            Assert.False(await service.CopyAsync(asset, new(reader, mark, reader, "World", "Borrowed"), Allow, default));
            Assert.True(await service.CopyAsync(asset, new(reader, personal, reader, "World", "Ship"), Allow, default));
            var lens = await ReadLens(30);
            Assert.Equal(2, lens!.Links.Length);
            Assert.Equal(["Library", "Personal", "Shared", "World"], lens.Marks!.Select(x => x.Category));
            Assert.DoesNotContain("Private", JsonSerializer.Serialize(lens), StringComparison.Ordinal);
            Assert.Empty((await ReadLens(29))!.Marks!);
            Assert.Null(await service.LensAsync(asset, new(reader), () => Task.FromResult(false),
                () => Task.FromResult(SpoilerLevel.Everything), default));
            sql.Execute("UPDATE media_assets SET content_hash='another cut' WHERE id=@asset", args);
            var changed = await ReadLens(30);
            Assert.Empty(changed!.Links);
            Assert.DoesNotContain(changed.Marks!, x => x.Category is "World" or "Shared");
            var replaced = await service.LensAsync(asset, recall, Allow, () => Task.FromResult(SpoilerLevel.Strict), default);
            Assert.Empty(await Lookup(62));
            Assert.Empty(replaced!.Memory!.Encounters);
            Assert.Empty(replaced.Memory.Timeline);
            Assert.False(replaced.OfferRecap);
        }
        finally
        {
            TestTemp.ReleaseSqlitePool(path);
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                File.Delete(path + suffix);
            }
        }
    }

    [Theory]
    [InlineData("Books")]
    [InlineData("Movies")]
    [InlineData("Audiobooks")]
    [InlineData("Comics")]
    [InlineData("TV")]
    [InlineData("Music")]
    public async Task OfflineSaveRestartRollbackRaceAndUndo(string media)
    {
        DapperConfiguration.Configure();
        var path = Path.Combine(Path.GetTempPath(), $"private-world-{Guid.NewGuid():N}.db");
        var restore = path + ".copy";
        try
        {
            var asset = Guid.NewGuid();
            var edition = Guid.NewGuid();
            var work = _work;
            var library = _library.ToString();
            PrivateWorld result;
            CrewEdit edit;
            using (var db = new DatabaseConnection(path))
            {
                db.InitializeSchema();
                using var sql = db.CreateConnection();
                sql.Execute("INSERT INTO profiles(id,display_name,created_at) VALUES(@owner,'Author',datetime('now'))", new { owner = _owner });
                sql.Execute("""
                    INSERT INTO works (id, media_type, wikidata_match_locked) VALUES (@work,@media,1);
                    INSERT INTO editions (id,work_id) VALUES (@edition,@work);
                    INSERT INTO media_assets (id,edition_id,library_id,content_hash,file_path_root)
                        VALUES (@asset,@edition,@library,'test','synthetic');
                    """, new { asset, edition, work, media, library });
                using var first = new PrivateWorldStore(db);
                using var second = new PrivateWorldStore(db);
                first.Observe();
                second.Observe();
                var file = first.Resolve(work, _owner)!;
                Assert.Equal(asset, file.Asset);
                Assert.Equal(file, first.Resolve(asset, _owner));
                Assert.Null(first.Resolve(Guid.NewGuid(), _owner));
                edit = Example(Read(file).Version);
                result = Save(file, [], edit, out var row);
                Assert.Empty(first.Read(file, _owner));
                Assert.NotNull(row);
                Assert.Equal(2, result.Links.Length);
                Assert.Equal(result.Links[0].From, result.Links[1].To);
                Assert.Equal(result.Links[0].To, result.Links[1].From);
                sql.Execute("CREATE TRIGGER break_save AFTER INSERT ON private_world_changes BEGIN SELECT RAISE(ABORT,'interrupted'); END;");
                first.Observe();
                await Assert.ThrowsAsync<SqliteException>(() => first.AppendAsync(file, _owner, row, default));
                Assert.Empty(first.Read(file, _owner));
                sql.Execute("DROP TRIGGER break_save");
                first.Observe();
                second.Observe();
                var race = await Task.WhenAll(first.AppendAsync(file, _owner, row, default),
                    second.AppendAsync(file, _owner, row, default));
                Assert.Single(race, success => success);
                Assert.Single(first.Read(file, _owner));
                Assert.Empty(first.Read(file, Guid.NewGuid()));
                using var copy = new SqliteConnection($"Data Source={restore}");
                copy.Open();
                sql.BackupDatabase(copy);
            }

            foreach (var dbFile in new[] { path, restore })
            {
                using var reopened = new DatabaseConnection(dbFile);
                reopened.InitializeSchema();
                using var store = new PrivateWorldStore(reopened);
                using var sql = reopened.CreateConnection();
                sql.Execute("UPDATE works SET wikidata_qid='Q123' WHERE id=@work; INSERT INTO editions(id,work_id) VALUES(@id,@work)",
                    new { work, id = Guid.NewGuid() });
                var file = store.Resolve(work, _owner)!;
                var rows = store.Read(file, _owner).ToArray();
                var replay = Save(file, rows, edit, out var retry);
                Assert.Null(retry);
                Assert.Equal(result.Guide, replay.Guide);
                Assert.Equal(result.Receipt, replay.Receipt);
                Assert.Equal(result.Links, replay.Links);
                Assert.NotNull(Save(file, rows, edit with { Operation = Guid.NewGuid() }, out _).Error);
                Assert.NotNull(Save(file, rows, edit with { Name = "Changed" }, out _).Error);
                var undo = new CrewEdit(replay.Version, Guid.NewGuid(), edit.Operation);
                var undone = Save(file, rows, undo, out var reversal);
                Assert.Empty(undone.Links);
                store.Observe();
                Assert.True(await store.AppendAsync(file, _owner, reversal!, default));
                Assert.Empty(Read(file, store.Read(file, _owner).ToArray()).Links);
                Assert.Equal(1, sql.ExecuteScalar<int>("SELECT wikidata_match_locked FROM works WHERE id=@work", new { work }));
                Assert.Equal("synthetic", sql.ExecuteScalar<string>("SELECT file_path_root FROM media_assets WHERE id=@asset", new { asset }));
                store.Observe();
                sql.Execute("UPDATE media_assets SET content_hash='replaced' WHERE id=@asset", new { asset });
                Assert.False(store.Unchanged);
                Assert.Empty(store.Read(store.Resolve(work, _owner)!, _owner));
                sql.Execute("UPDATE media_assets SET is_orphaned=1 WHERE id=@asset", new { asset });
                Assert.Null(store.Resolve(work, _owner));
            }
        }
        finally
        {
            foreach (var file in new[] { path, restore })
            {
                TestTemp.ReleaseSqlitePool(file);
                foreach (var suffix in new[] { "", "-wal", "-shm" })
                {
                    File.Delete(file + suffix);
                }
            }
        }
    }

    [Fact]
    public void CorrectionsAndIdentityChangesReplayAgainstVisibleEvidenceOnly()
    {
        var file = new WorldFile { Work = _work, Edition = Guid.NewGuid(), Position = 70 };
        var edit = Example(Read(file).Version) with
        {
            Name = "Ember",
            Subject = "dragon",
            Relation = "LivesIn",
            Type = "valley",
            Vessel = "Glass Vale",
            Role = null
        };
        var one = Save(file, [], edit, out var first);
        var two = Save(file, [first!], edit with
        {
            Operation = Guid.NewGuid(),
            Version = one.Version,
            Name = "Red dragon",
            Vessel = "South",
            Introduction = false,
            Reveal = 65
        }, out var second);
        WorldChange[] rows = [first!, second!];
        var combine = edit with
        {
            Version = two.Version,
            Operation = Guid.NewGuid(),
            Relation = "Merge",
            Name = second!.Person,
            Character = second.Character,
            Craft = first!.Character,
            Vessel = first.Person,
            Type = "dragon",
            Reference = "Alias revealed"
        };
        var merged = Save(file, rows, combine, out var join);
        Assert.Single(merged.Joins!);
        Assert.Equal(2, merged.Links.Count(x => x.From == first.Character));
        var early = Read(file with { Position = 64 }, [.. rows, join!]);
        Assert.Empty(early.Joins!);
        Assert.Equal(one.Links, early.Links);
        Assert.DoesNotContain("Red dragon", JsonSerializer.Serialize(early), StringComparison.Ordinal);
        var split = Save(file, [.. rows, join!], new(merged.Version, Guid.NewGuid(), join!.Operation), out var separate);
        Assert.Equal(two.Links, split.Links);
        var correction = edit with
        {
            Version = split.Version,
            Operation = Guid.NewGuid(),
            Character = first.Character,
            Craft = first.Craft,
            Replace = first.Operation,
            Reference = "Updated"
        };
        var changed = Save(file, [.. rows, join, separate!], correction, out var corrected);
        Assert.Equal(4, changed.Links.Length);
        Assert.Contains(changed.Links, x => x.Reference == "Updated");
        Assert.DoesNotContain(changed.Links, x => x.Id == first.Operation);
        var restored = Save(file, [.. rows, join, separate!, corrected!], new(changed.Version, Guid.NewGuid(), corrected!.Operation), out _);
        Assert.Equal(two.Links, restored.Links);
    }

    [Theory]
    [InlineData("individual", "Member", "organization")]
    [InlineData("individual", "LivesIn", "place")]
    [InlineData("individual", "Protects", "dragon")]
    [InlineData("event", "TakesPlace", "valley")]
    [InlineData("dragon", "Species", "mythical")]
    [InlineData("individual", "Uses", "spell")]
    [InlineData("figurine", "Depicts", "individual")]
    public void EntryRulesApplyToBothDirections(string subject, string relation, string target)
    {
        var file = new WorldFile { Work = _work, Edition = Guid.NewGuid() };
        var edit = Example(Read(file).Version) with { Subject = subject, Relation = relation, Type = target, Role = null };
        var result = Save(file, [], edit, out _);
        Assert.Single(result.Links, x => x.Forward);
        Assert.Single(result.Links, x => !x.Forward);
        Assert.NotNull(Save(file, [], edit with { Type = "idea", Subject = "idea" }, out _).Error);
        Assert.NotNull(Save(file, [], edit with { Illustration = "invalid" }, out _).Error);
    }

    [Fact]
    public void RewindExcludesEntriesEvidenceAndCounts()
    {
        var file = new WorldFile { Work = _work, Edition = Guid.NewGuid(), Position = 55 };
        var edit = Example(Read(file).Version) with { Introduction = false, Reveal = 55 };
        var visible = Save(file, [], edit, out var row);
        Assert.Equal(2, visible.Links.Length);
        foreach (var position in new double?[] { null, 0, 54.99 })
        {
            var early = Read(file with { Position = position }, row!);
            Assert.Null(early.Guide);
            Assert.Empty(early.Links);
            var bytes = JsonSerializer.Serialize(early);
            foreach (var marker in new[] { "Holden", "Canterbury", "Chapter one", edit.Operation.ToString() })
            {
                Assert.DoesNotContain(marker, bytes, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void DuplicateRequiresExplicitReuseAndIndependentEvidenceSurvivesUndo()
    {
        var file = new WorldFile { Work = _work, Edition = Guid.NewGuid() };
        var initial = Example(Read(file).Version);
        var one = Save(file, [], initial, out var first);
        var next = Example(one.Version);
        Assert.NotNull(Save(file, [first!], next, out _).Error);
        next = next with { Character = first!.Character, Craft = first.Craft };
        Assert.NotNull(Save(file, [first], next, out _).Error);
        var two = Save(file, [first], next with { Reference = "Independent evidence" }, out var second);
        Assert.Equal(4, two.Links.Length);
        var left = Save(file, [first, second!], new(two.Version, Guid.NewGuid(), initial.Operation), out _);
        Assert.Equal(2, left.Links.Length);
        Assert.All(left.Links, link => Assert.Equal("Independent evidence", link.Reference));
        Assert.Equal(one.Guide, left.Guide);
        Assert.Equal(first.Craft, second!.Craft);
    }

    [Fact]
    public void OnlyExplicitQualifiedSupportedEditsAreAccepted()
    {
        var file = new WorldFile { Work = _work, Edition = Guid.NewGuid() };
        var edit = Example(Read(file).Version);
        foreach (var bad in new[] { edit with { Reference = " " }, edit with { Type = "ship" },
            edit with { Confirmed = false }, edit with { Character = Guid.NewGuid() },
            edit with { Introduction = false }, edit with { Reveal = 10 }, edit with { Role = "made_up" } })
        {
            Assert.NotNull(Save(file, [], bad, out var change).Error);
            Assert.Null(change);
        }
    }
}
