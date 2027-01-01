using System.IO.Compression;
using Dapper;
using MediaEngine.AI.Whisper;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Display;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Tests;

public sealed class StoryMomentTests
{
    [Fact]
    public void ReorderingRequiresDistinctNonoverlappingKeptSpans()
    {
        var first = new AdaptationCandidate(0, new(PlacementKind.Time, 0, 1000),
            new(PlacementKind.Passage, 100, 120, 0, 5), AlignmentEvidence.Phrase, 8, 7, .5, AlignmentDecision.Keep);
        var second = first with { Index = 1, Screen = new(PlacementKind.Time, 2000, 3000), Book = new(PlacementKind.Passage, 0, 20, 0, 8) };
        Assert.True(StoryMomentReader.OutOfOrder([first, second], first.Book, 0));
        Assert.True(StoryMomentReader.OutOfOrder([first, second], second.Book, 2000));
        Assert.False(StoryMomentReader.OutOfOrder([first, second with { Decision = AlignmentDecision.Pending }], first.Book, 0));
        Assert.False(StoryMomentReader.OutOfOrder([first, second with { Book = second.Book with { End = 110 } }], first.Book, 0));
        Assert.False(StoryMomentReader.OutOfOrder([first, second, second], first.Book, 0));
    }

    [Fact]
    public void ComparisonRequiresExactSentenceAndIndependentProgressForItsEdition()
    {
        const string words = "Seven short words in this particular sentence";
        var anchor = new ReadingSyncAnchorDto(0, 1, 7, 100, 900, 7,
            ReadingSyncIndex.Check(ReadingSyncIndex.Words(words)))
        { IsSentence = true };
        Assert.Equal(words, ReadingSyncIndex.VerifiedText($"Title {words}. A later reveal.", anchor));
        Assert.Null(ReadingSyncIndex.VerifiedText($"Title {words}!", anchor with { IsSentence = false }));
        Assert.Null(ReadingSyncIndex.VerifiedText($"Title {words}!", anchor with { FirstWord = 2 }));
        Assert.Null(ReadingSyncIndex.VerifiedText("Title a different line in another edition instead.", anchor));
        var read = new MediaEngine.Domain.Entities.UserState
        {
            ContentHash = "A",
            ProgressPct = 70,
            ExtendedProperties = new() { ["cfi"] = "epubcfi(/6/4!/4/2/1:0)", ["position_seconds"] = "17.4" }
        };
        Assert.True(StoryMomentReader.Reached(read, "A", 0, null));
        Assert.False(StoryMomentReader.Reached(read, "A", 1, null));
        Assert.True(StoryMomentReader.Reached(read, "A", null, 17300));
        Assert.False(StoryMomentReader.Reached(read, "A", null, 17500));
        Assert.False(StoryMomentReader.Reached(read, "B", 0, null));
        Assert.False(StoryMomentReader.Reached(null, "A", 0, null));
    }

    [Fact]
    public void OnlyCompleteVerifiedWholeWordMentionsThroughThePlayheadAreSuggested()
    {
        const string text = "A sailor saw the Canterbury leave the dock before the lights came on.";
        var words = text.Split(' ').Select((w, i) => new TranscriptionSegment
        { StartMs = i * 250, EndMs = (i + 1) * 250, Text = w }).ToArray();
        var a = Assert.Single(new ReadingSyncIndex([text]).Align(words, 0, true), hit => hit.IsSentence);
        var match = new ReadingSyncMatchDto(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), a);
        var matches = Enumerable.Range(0, 22).Select(i => match with
        {
            Anchor = a with { StartMs = i * 10000, EndMs = a.EndMs + i * 10000 }
        });
        StoryMention[] Search(string term, long end, string content = text) =>
            ReadingSyncIndex.Mentions(term, matches, end, _ => content);
        Assert.Empty(Search("Canterbury", a.EndMs - 1));
        Assert.Empty(Search("Canter", a.EndMs));
        Assert.Empty(Search("Canterbury", a.EndMs, text.Replace("dock", "pier")));
        Assert.Empty(ReadingSyncIndex.Mentions("Canterbury",
            [match with { Anchor = a with { IsSentence = false } }], a.EndMs, _ => text));
        Assert.Empty(ReadingSyncIndex.Mentions("", matches, long.MaxValue, _ => text, suggest: true));
        var later = match with { Anchor = a with { SpineIndex = 1, StartMs = 7000, EndMs = 10000 } };
        Assert.Equal(new StoryMention("Canterbury", later), Assert.Single(
            ReadingSyncIndex.Mentions("", [match, later], 10000, _ => text, suggest: true)));
        Assert.Equal(match, Assert.Single(Search("THE canterbury", a.EndMs)).Passage);
        Assert.Equal([210000L, 180000, 150000, 120000, 90000],
            Search("Canterbury", long.MaxValue).Select(m => m.Passage.Anchor.StartMs));
    }

    [Fact]
    public void RephrasedDialogueWithoutAKnownActionRequiresAnOrderedSequence()
    {
        var book = new AdaptationAlignmentService.DialogueBook(
            ["Bring the silver letter to the northern harbour by sunrise."]);
        const string line = "Bring that silver message into the northern port before dawn.";
        Assert.Single(book.Rewrites([new(0, 0, 900, line)], 0, 1, 0, default));
        Assert.Empty(book.Rewrites([new(0, 0, 900, "At dawn bring the northern port the silver message.")],
            0, 1, 0, default));
    }

    [Theory]
    [InlineData("fra", "À l’aube près du phare Mara a sauvé le marin.")]
    [InlineData("de-DE", "Mara rettete den Seemann am Leuchtturm im Morgengrauen.")]
    [InlineData("ita", "Mara salvò il marinaio al faro all’alba.")]
    [InlineData("pt-BR", "Ao amanhecer Mara salvou o marinheiro no farol.")]
    [InlineData("spa", "Mara salvó al marinero junto al faro al amanecer.")]
    public void SceneCluesWorkInBothLanguages(string language, string text)
    {
        const string original = "Mara rescued the stranded sailor beside the lighthouse at sunrise.";
        var book = new AdaptationAlignmentService.DialogueBook([original], "en");
        var translated = new AdaptationAlignmentService.DialogueBook([text], language);
        Assert.Single(book.Rewrites([new(0, 500, 2000, text)], 0, 4, 0, default, language));
        Assert.Single(translated.Rewrites([new(0, 500, 2000, original)], null, null, 2100, default, "eng"));
        Assert.Empty(book.Rewrites([new(0, 500, 2000, text)], 0, 4, 0, default, "und"));
    }

    [Fact]
    public void RewrittenEventsNeedDistinctiveAnchorsAndCompatibleActions()
    {
        var book = new AdaptationAlignmentService.DialogueBook(["Mara escaped the fortress and concealed the crown."]);
        const string scene = "After weeks inside the castle Mara broke free and tucked away the crown beneath loose stones.";
        Assert.Single(book.Rewrites([new(0, 0, 2000, scene)], 0, 3, 0, default));
        Assert.Empty(book.Rewrites([new(0, 0, 2000, scene.Replace("broke free", "never broke free"))], 0, 3, 0, default));
        Assert.Empty(book.Rewrites([new(0, 0, 2000, scene.Replace("broke free", "burned"))], 0, 3, 0, default));
        Assert.Empty(book.Rewrites([new(0, 0, 2000, "Mara não fugiu do castelo e escondeu a coroa.")],
            0, 3, 0, default, "pt-BR"));
        Assert.Empty(book.Rewrites([new(0, 0, 2000, "Mara no escapó del castillo y escondió la corona.")],
            0, 3, 0, default, "es"));
    }

    private sealed class SpanishSpeech : IAdaptationSpeech
    {
        public int Reads { get; private set; }
        public bool CanStart => true;

        public Task<(IReadOnlyList<SubtitleLine> Words, string? Language)> ReadAsync(string path, CancellationToken ct)
        {
            Reads++;
            const string scene = "Al amanecer junto al faro Mara salvó al marinero";
            var words = scene.Split(' ').Select((w, i) => new SubtitleLine(i, 10000 + i * 200, 10200 + i * 200, w)).ToArray();
            return Task.FromResult<(IReadOnlyList<SubtitleLine>, string?)>((words, "spa"));
        }
    }

    [Fact]
    public void CompressedSpeechUsesDistinctiveContextAndRetainsOnlyCoordinates()
    {
        var filler = string.Join(' ', Enumerable.Repeat("rain", 260));
        var passage = $"{filler} clockmaker brass raven {string.Join(' ', Enumerable.Repeat("rain", 70))} observatory {filler}";
        var book = new AdaptationAlignmentService.DialogueBook([passage]);
        const string scene = "At the observatory the clockmaker revealed a raven made of brass";
        var words = scene.Split(' ').Select((w, i) => new SubtitleLine(i, i * 300, i * 300 + 250, w)).ToArray();
        var candidate = Assert.Single(AdaptationAlignmentService.AddSpeechScenes(book, [], words, default));
        Assert.Equal(AlignmentDecision.Pending, candidate.Decision);
        Assert.Equal(AlignmentEvidence.Similarity, candidate.Evidence);
        Assert.Equal(words[^1].EndMs, candidate.Screen.End);
        Assert.NotNull(book.Preview(candidate.Book, default));
        Assert.DoesNotContain("clockmaker", System.Text.Json.JsonSerializer.Serialize(candidate));
        var cues = new SubtitleLine[] { new(0, 0, 4000, scene) };
        Assert.Equal(candidate.Book, Assert.Single(book.ContextMatches(cues, 0, 260, 0, default)).Item.Book);
        Assert.Empty(book.ContextMatches(cues, 0, 100, 0, default));
        Assert.Empty(book.ContextMatches(cues, null, null, 3999, default));
        Assert.Empty(book.ContextMatches([cues[0], new(1, 8000, 12000, scene)], null, null, 4000, default));
        Assert.Empty(new AdaptationAlignmentService.DialogueBook([passage, passage])
            .ContextMatches(cues, 0, 260, 0, default));
        Assert.Empty(new AdaptationAlignmentService.DialogueBook([passage.Replace("brass", "never brass")])
            .ContextMatches(cues, 0, 260, 0, default));
        Assert.Empty(AdaptationAlignmentService.AddSpeechScenes(book, [],
            words.Select(w => w.Index < 5 ? w : w with { StartMs = w.StartMs + 3000, EndMs = w.EndMs + 3000 }).ToArray(), default));
    }

    [Fact]
    public void ParallelCaptionsRejectDriftOverlapsAndUnreachedWords()
    {
        var quote = new AdaptationAlignmentService.Quote(0, 4, 11, 5000, 9000, "Quotation in book language");
        var line = new MediaEngine.Domain.Models.SubtitleLine(0, 5100, 9200, "Different language");
        Assert.NotNull(AdaptationAlignmentService.ParallelCaption([line], quote, 9200));
        Assert.Null(AdaptationAlignmentService.ParallelCaption([line], quote, 9000));
        Assert.Null(AdaptationAlignmentService.ParallelCaption([line with { StartMs = 5300 }], quote, null));
        Assert.Null(AdaptationAlignmentService.ParallelCaption([line, line], quote, null));
    }

    [Fact]
    public void RewriteRequiresDistinctiveDetailsAndAnActionInOneContinuousScene()
    {
        const string passage = "Mara rescued the stranded sailor beside the lighthouse at sunrise.";
        var book = new AdaptationAlignmentService.DialogueBook([passage]);
        const string scene = "At dawn near the lighthouse Mara saved the sailor.";
        Assert.Single(book.Rewrites([new(0, 0, 900, scene)], null, null, 900, default));
        Assert.Empty(book.Rewrites([new(0, 0, 900, scene), new(1, 60000, 61000, scene)], null, null, 900, default));
        Assert.Empty(new AdaptationAlignmentService.DialogueBook([passage, passage])
            .Rewrites([new(0, 0, 900, scene)], 0, 2, 0, default));
        Assert.Empty(book.Rewrites([new(0, 0, 900, scene.Replace("saved", "never saved"))], 0, 2, 0, default));
        Assert.Empty(book.Rewrites([new(0, 0, 900, scene.Replace("saved", "watched the stranded"))], 0, 2, 0, default));
        Assert.Empty(book.Rewrites([new(0, 0, 900, "At dawn near the lighthouse"),
            new(1, 5000, 6100, "Mara saved the sailor.")], 0, 2, 0, default));
    }

    [Theory]
    [InlineData("Movies", false)]
    [InlineData("TV", false)]
    [InlineData("Movies", true)]
    [InlineData("TV", true)]
    [InlineData("Movies", true, true)]
    [InlineData("TV", true, true)]
    [InlineData("Movies", true, true, "es-MX")]
    [InlineData("TV", true, true, "es-MX")]
    [InlineData("Movies", false, true, "speech")]
    [InlineData("TV", false, true, "speech")]
    [InlineData("Movies", true, true, "parallel")]
    [InlineData("TV", true, true, "parallel")]
    [InlineData("TV", true, false, "recap")]
    public async Task AutomaticAndReviewedPassagesRespectTheActiveProfileAndEdition(string kind, bool automatic,
        bool rewrite = false, string mode = "eng")
    {
        const string translated = "Los relojes del mercado sonaron juntos cuando llegaron los últimos viajeros.";
        var parallel = mode == "parallel";
        var language = parallel ? "es" : "en";
        var path = Path.Combine(Path.GetTempPath(), $"kept-{Guid.NewGuid():N}");
        var epub = path + ".epub";
        string? connectionString = null;
        try
        {
            using (var zip = ZipFile.Open(epub, ZipArchiveMode.Create))
            {
                void Add(string name, string text)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(text);
                }
                Add("mimetype", "application/epub+zip");
                Add("META-INF/container.xml", """
                    <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                    <rootfiles><rootfile full-path="book.opf" media-type="application/oebps-package+xml"/></rootfiles></container>
                    """);
                Add("book.opf", $"""
                    <package version="3.0" xmlns="http://www.idpf.org/2007/opf" unique-identifier="id">
                    <metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>At sea</dc:title>
                    <dc:identifier id="id">island</dc:identifier><dc:language>{language}</dc:language></metadata>
                    <manifest><item id="one" href="one.xhtml" media-type="application/xhtml+xml"/>
                    <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/></manifest>
                    <spine><itemref idref="one"/></spine></package>
                    """);
                Add("nav.xhtml", """
                    <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops"><head><title>Contents</title></head>
                    <body><nav epub:type="toc"><ol><li><a href="one.xhtml">At sea</a></li></ol></nav></body></html>
                    """);
                var line = parallel ? translated : rewrite ? "Mara rescued the stranded sailor beside the lighthouse at sunrise." :
                    "The crew watched a ship appear in the harbour.";
                Add("one.xhtml", $"""
                    <html xmlns="http://www.w3.org/1999/xhtml"><head><title>At sea</title></head>
                    <body><p>{line}</p></body></html>
                    """);
            }

            using var database = new DatabaseConnection(path);
            database.InitializeSchema();
            using var db = database.CreateConnection();
            connectionString = db.ConnectionString;
            var profile = Guid.NewGuid();
            db.Execute("INSERT INTO profiles(id,display_name,created_at) VALUES(@profile,'A',datetime('now'))", new { profile });
            DisplayWorkRow Insert(string type, string file)
            {
                var row = new DisplayWorkRow { AssetId = Guid.NewGuid(), EditionId = Guid.NewGuid(), WorkId = Guid.NewGuid(), MediaType = type };
                db.Execute("""
                    INSERT INTO works(id,media_type,work_kind,ownership) VALUES(@WorkId,@type,'standalone','Owned');
                    INSERT INTO editions(id,work_id) VALUES(@EditionId,@WorkId);
                    INSERT INTO media_assets(id,edition_id,content_hash,file_path_root) VALUES(@AssetId,@EditionId,@file,@file);
                    INSERT INTO canonical_values(entity_id,key,value,last_scored_at) VALUES(@WorkId,'title','At sea',datetime('now'));
                    """, new { row.WorkId, row.EditionId, row.AssetId, type, file });
                return row;
            }

            var film = Insert(kind, "test.mkv");
            var book = Insert("Books", epub);
            var repo = new AdaptationRepository(database);
            if (automatic)
            {
                var subtitlesForMatch = new SubtitleIndexRepository(database);
                var indexed = new SubtitleTrackSource(Guid.NewGuid(), film.AssetId, SubtitleSourceKind.Embedded,
                    null, 2, parallel || mode == "recap" ? "eng" : mode, "v1", null);
                if (parallel)
                {
                    await subtitlesForMatch.SaveIndexedTrackAsync(indexed with
                    {
                        TrackId = Guid.NewGuid(),
                        StreamIndex = 3,
                        Language = "spa"
                    }, [new(0, 10000, 12000, translated)], [], "", DateTimeOffset.UtcNow);
                }
                await subtitlesForMatch.SaveIndexedTrackAsync(indexed,
                    parallel ? [new(0, 10000, 12000, "The last arrivals heard the market clocks chime together.")] :
                    mode == "es-MX" ? [new(0, 10000, 11000, "Al amanecer junto al faro"), new(1, 11000, 12000, "Mara salvó al marinero.")] :
                    rewrite ? [new(0, 10000, 11000, "At dawn near the lighthouse"), new(1, 11000, 12000, "Mara saved the sailor.")] :
                    [new(0, 10000, 11000, "The crew watched a ship"), new(1, 11000, 12000, "appear in the harbour.")],
                    [], "", DateTimeOffset.UtcNow);
                var pair = new AdaptationAlignmentService(repo, subtitlesForMatch, null!, null!);
                var preferences = new UserPlaybackSettingsService(database, new ProfileRepository(database));
                var automaticReader = new StoryMomentReader(new(database), new(database), new MediaAssetRepository(database), repo);
                var state = new UserStateRepository(database);
                var page = new StoryMomentRequest(profile, book.WorkId, 0, CompareVersions: true, BookSpine: 0, BookWord: 5);
                var scene = new StoryMomentRequest(profile, film.WorkId, 12, CompareVersions: true);
                Task<VersionComparison?> Read(Guid id, StoryMomentRequest input, bool review = true) =>
                    automaticReader.CompareAsync(id, input, [film, book], review, null!, pair, state, preferences, default);
                await preferences.SetSpoilerLevelAsync(profile, SpoilerLevels.Everything);
                Assert.Null(await Read(book.AssetId, page));
                var show = film.WorkId;
                if (kind == "TV")
                {
                    show = Guid.NewGuid();
                    db.Execute("""
                        INSERT INTO works(id,media_type,work_kind,ownership) VALUES(@show,'TV','parent','Owned');
                        UPDATE works SET parent_work_id=@show,work_kind='child' WHERE id=@WorkId;
                        """, new { show, film.WorkId });
                }
                db.Execute("""
                    UPDATE works SET wikidata_qid='Q101', match_level='work' WHERE id=@show;
                    UPDATE works SET wikidata_qid='Q102', match_level='work' WHERE id=@WorkId;
                    INSERT INTO entity_relationships(id,statement_key,subject_qid,relationship_type,object_qid,
                        confidence,source_provider,provenance,is_supplemental,discovered_at)
                        VALUES(@edge,'work-adaptation|test','Q101',@predicate,'Q102',0.9,'wikidata','Wikidata',0,datetime('now'));
                    """, new { show, book.WorkId, edge = Guid.NewGuid(), predicate = kind == "TV" ? "derivative_work" : "based_on" });
                if (mode == "recap")
                {
                    film.RootWorkId = show;
                    film.SeasonNumber = "1";
                    film.EpisodeNumber = "2";
                    var original = Insert(kind, "original.mkv");
                    original.RootWorkId = show;
                    original.SeasonNumber = "1";
                    original.EpisodeNumber = "1";
                    db.Execute("UPDATE works SET parent_work_id=@show,work_kind='child' WHERE id=@WorkId",
                        new { show, original.WorkId });
                    await subtitlesForMatch.SaveIndexedTrackAsync(indexed with
                    {
                        TrackId = Guid.NewGuid(),
                        AssetId = original.AssetId,
                        Language = "eng"
                    }, [new(0, 240000, 243000, "The crew watched a ship appear in the harbour.")],
                        [], "", DateTimeOffset.UtcNow);
                    Task<VersionComparison?> Both(Guid id, StoryMomentRequest input) =>
                        automaticReader.CompareAsync(id, input, [film, original, book], true, null!, pair, state, preferences, default);
                    Assert.Null(await Both(film.AssetId, scene));
                    Assert.Equal(original.AssetId, (await Both(book.AssetId, page))?.ScreenAsset);
                    Assert.Equal(film.AssetId, (await Read(book.AssetId, page))?.ScreenAsset);
                    original.RootWorkId = Guid.NewGuid();
                    Assert.Null(await Both(book.AssetId, page));
                    return;
                }
                Assert.Null(await Read(book.AssetId, page, false));
                Assert.Null(await Read(film.AssetId, scene with { PositionSeconds = 11 }));
                var match = await Read(book.AssetId, page);
                Assert.Equal(!rewrite, match?.Automatic);
                Assert.Equal(rewrite, match?.Suggestion != null);
                if (mode != "eng")
                {
                    Assert.Equal(indexed.TrackId, match?.Suggestion?.SubtitleTrackId);
                    Assert.Contains(parallel ? "market clocks" : "salvó", match!.Second.Text);
                }
                Assert.Equal(film.AssetId, match!.ScreenAsset);
                Assert.Equal(10000, match.Second.AtMs);
                var fromVideo = await Read(film.AssetId, scene);
                Assert.Equal(match.Suggestion, fromVideo!.Suggestion);
                Assert.Equal(match.Second, fromVideo.First);
                Assert.Equal(match.First, fromVideo.Second);
                Assert.Null(await automaticReader.CompareAsync(book.AssetId, page, [book], true, null!, pair,
                    state, preferences, default));
                var alternate = path + "-alternate.epub";
                File.Copy(epub, alternate);
                var secondEdition = Insert("Books", alternate);
                secondEdition.WorkId = book.WorkId;
                db.Execute("UPDATE editions SET work_id=@WorkId WHERE id=@EditionId", new { book.WorkId, secondEdition.EditionId });
                Assert.Null(await automaticReader.CompareAsync(film.AssetId, scene, [book, film, secondEdition], true,
                    null!, pair, state, preferences, default));
                Assert.Equal(0, db.ExecuteScalar<int>("SELECT count(*) FROM adaptation_reviews"));
                Assert.Null(await state.GetAsync(profile, book.AssetId));
                Assert.Null(await state.GetAsync(profile, film.AssetId));
                await preferences.SetSpoilerLevelAsync(profile, SpoilerLevels.Strict);
                Assert.Null(await Read(book.AssetId, page));
                Assert.Null(await Read(film.AssetId, scene));
                await preferences.SetSpoilerLevelAsync(profile, SpoilerLevels.Everything);
                if (match.Suggestion is { } proposal)
                {
                    Assert.Null(match.ScreenWork);
                    var keep = kind == "TV";
                    Assert.True(await repo.ReviewAsync(film.AssetId, proposal with
                    { Decision = keep ? AlignmentDecision.Keep : AlignmentDecision.Reject }, default));
                    Assert.Equal(keep, (await Read(book.AssetId, page))?.ScreenWork == film.WorkId);
                    Assert.Equal(keep, (await Read(film.AssetId, scene))?.ScreenWork == film.WorkId);
                    Assert.Null((await Read(book.AssetId, page))?.Suggestion);
                    return;
                }
                var revision = repo.Resolve(film.AssetId, book.AssetId, null, false)!.Revision;
                Assert.True(await repo.ReviewAsync(film.AssetId, new(profile, book.AssetId, revision, 0,
                    AlignmentDecision.Reject, 0), default));
                Assert.Null(await Read(book.AssetId, page));
                Assert.Null(await Read(film.AssetId, scene));
                return;
            }
            if (mode == "speech")
            {
                var audio = new SpanishSpeech();
                var alignmentWithSpeech = new AdaptationAlignmentService(repo, new SubtitleIndexRepository(database), audio, null!);
                var speechPair = new AdaptationRequest(profile, book.AssetId, UseSpeech: true);
                var proposals = await alignmentWithSpeech.MatchAsync(film.AssetId, speechPair, default);
                var candidate = Assert.Single(proposals!.Candidates);
                Assert.Null(proposals.SubtitleTrackId);
                Assert.Equal(AlignmentDecision.Pending, candidate.Decision);
                var lens = new StoryMomentReader(new(database), new(database), new MediaAssetRepository(database), repo);
                var prefs = new UserPlaybackSettingsService(database, new ProfileRepository(database));
                await prefs.SetSpoilerLevelAsync(profile, SpoilerLevels.Everything);
                Task<VersionComparison?> Get(Guid id, StoryMomentRequest input) =>
                    lens.CompareAsync(id, input, [film, book], true, null!, alignmentWithSpeech,
                        new UserStateRepository(database), prefs, default);
                var reading = new StoryMomentRequest(profile, book.WorkId, 0, CompareVersions: true, BookSpine: 0, BookWord: 5);
                var watching = new StoryMomentRequest(profile, film.WorkId, 12, CompareVersions: true);
                Assert.Null(await Get(book.AssetId, reading));
                Assert.Null(await Get(film.AssetId, watching));
                Assert.True(await repo.ReviewAsync(film.AssetId, new(profile, book.AssetId, proposals.Revision,
                    candidate.Index, AlignmentDecision.Keep, 0, UseSpeech: true), default));
                var fromPage = await Get(book.AssetId, reading);
                Assert.Equal(candidate.Screen.Start, fromPage!.Second.AtMs);
                Assert.Null(fromPage.Second.Text);
                Assert.Equal(fromPage.First, (await Get(film.AssetId, watching))!.Second);
                Assert.Equal(1, audio.Reads);
                return;
            }
            var source = repo.Resolve(film.AssetId, book.AssetId, null, true)!;
            var position = AdaptationPreview.Find(["At sea The crew watched a ship appear in the harbour."],
                new(PlacementKind.Passage, 0, 8, 0, 1), "crew", null, default)!.Position;
            Assert.True(await repo.SaveAsync(source, [new(0, new(PlacementKind.Time, 10000, 12000), position,
                AlignmentEvidence.Phrase, 9, 8, .5)], default));
            Assert.True(await repo.ReviewAsync(film.AssetId, new(profile, book.AssetId, source.Revision,
                0, AlignmentDecision.Keep, 0, UseSpeech: true), default));
            var service = new StoryMomentReader(new(database), new(database), null!, repo);
            var request = new StoryMomentRequest(profile, film.WorkId, 10, RevealKeptScene: true);
            Assert.Null((await service.ReadAsync(film.AssetId, request, [film], default))!.KeptScene);
            var visible = new[] { film, book };
            Assert.Null((await service.ReadAsync(film.AssetId, request with { ProfileId = Guid.NewGuid() }, visible, default))!.KeptScene);
            var result = await service.ReadAsync(film.AssetId, request, visible, default);
            Assert.Contains("ship appear", result!.KeptScene!.Text);
            var subtitles = new SubtitleIndexRepository(database);
            var speechReader = new StoryMomentReader(new(database), new(database), new MediaAssetRepository(database), repo);
            var speechSettings = new UserPlaybackSettingsService(database, new ProfileRepository(database));
            var speechAlignment = new AdaptationAlignmentService(repo, subtitles, null!, null!);
            var speechStates = new UserStateRepository(database);
            Task<VersionComparison?> SpeechComparison(Guid id, StoryMomentRequest input) =>
                speechReader.CompareAsync(id, input, visible, true, null!, speechAlignment, speechStates, speechSettings, default);
            var speechBook = new StoryMomentRequest(profile, book.WorkId, 0, CompareVersions: true, BookSpine: 0, BookWord: 5);
            var speechScreen = new StoryMomentRequest(profile, film.WorkId, 12, CompareVersions: true);
            Assert.Null(await SpeechComparison(book.AssetId, speechBook));
            await speechSettings.SetSpoilerLevelAsync(profile, SpoilerLevels.Everything);
            Assert.Null(await SpeechComparison(film.AssetId, speechScreen with { PositionSeconds = 11 }));
            var keptSpeech = await SpeechComparison(book.AssetId, speechBook);
            Assert.Equal(10000, keptSpeech!.Second.AtMs);
            Assert.Null(keptSpeech.Second.Text);
            Assert.Equal(keptSpeech.First, (await SpeechComparison(film.AssetId, speechScreen))!.Second);
            var other = Guid.NewGuid();
            db.Execute("INSERT INTO profiles(id,display_name,created_at) VALUES(@other,'B',datetime('now'))", new { other });
            await speechSettings.SetSpoilerLevelAsync(other, SpoilerLevels.Everything);
            Assert.Null(await SpeechComparison(book.AssetId, speechBook with { ProfileId = other }));
            await speechSettings.SetSpoilerLevelAsync(profile, SpoilerLevels.Strict);
            var track = new SubtitleTrackSource(Guid.NewGuid(), film.AssetId, SubtitleSourceKind.Embedded,
                null, 2, "eng", "v1", null);
            await subtitles.SaveIndexedTrackAsync(track, [new(0, 10000, 12000, "A ship on the horizon.")], [], "", DateTimeOffset.UtcNow);
            var reviewed = repo.Resolve(film.AssetId, book.AssetId, null, false)!;
            Assert.True(await repo.SaveAsync(reviewed, [new(0, new(PlacementKind.Time, 10000, 12000), position,
                AlignmentEvidence.Phrase, 9, 8, .5)], default));
            Assert.True(await repo.ReviewAsync(film.AssetId, new(profile, book.AssetId, reviewed.Revision,
                0, AlignmentDecision.Keep, 0), default));
            var alignment = new AdaptationAlignmentService(repo, subtitles, null!, null!);
            var settings = new UserPlaybackSettingsService(database, new ProfileRepository(database));
            var reader = new StoryMomentReader(new(database), new(database), new MediaAssetRepository(database), repo);
            var fromBook = new StoryMomentRequest(profile, book.WorkId, 0, CompareVersions: true, BookSpine: 0, BookWord: 5);
            var fromScreen = new StoryMomentRequest(profile, film.WorkId, 12, CompareVersions: true);
            var states = new UserStateRepository(database);
            Task<VersionComparison?> Compare(Guid id, StoryMomentRequest input, bool review = true) =>
                reader.CompareAsync(id, input, visible, review, null!, alignment, states, settings, default);
            Assert.Null(await Compare(book.AssetId, fromBook));
            Assert.Null(await Compare(film.AssetId, fromScreen));
            await settings.SetSpoilerLevelAsync(profile, SpoilerLevels.Everything);
            Assert.Null(await Compare(book.AssetId, fromBook, false));
            var reverse = await Compare(book.AssetId, fromBook);
            Assert.Equal(position, reverse!.Passage);
            Assert.Contains("ship appear", reverse.First.Text);
            Assert.Equal("A ship on the horizon.", reverse.Second.Text);
            Assert.Equal(film.AssetId, reverse.ScreenAsset);
            var forward = await Compare(film.AssetId, fromScreen);
            Assert.Equal(reverse.First, forward!.Second);
            Assert.Equal(reverse.Second, forward.First);
            Task<bool> Decide(AlignmentDecision decision, int version) => repo.ReviewAsync(film.AssetId,
                new(profile, book.AssetId, reviewed.Revision, 0, decision, version), default);
            Assert.True(await Decide(AlignmentDecision.Reject, 1));
            Assert.Null(await Compare(book.AssetId, fromBook));
            Assert.Null(await Compare(film.AssetId, fromScreen));
            Assert.True(await Decide(AlignmentDecision.PassageOmitted, 2));
            Assert.Null(await Compare(film.AssetId, fromScreen));
            var omitted = await Compare(book.AssetId, fromBook);
            Assert.Equal("omitted", omitted!.Second.Kind);
            Assert.Null(omitted.Second.AtMs);
            Assert.Null(omitted.ScreenAsset);
            Assert.Null(omitted.Second.Text);
            Assert.Null(await Compare(book.AssetId, fromBook with { BookWord = 500 }));
            Assert.Null(await Compare(book.AssetId, fromBook, false));
            Assert.True(await Decide(AlignmentDecision.ScreenOnly, 3));
            Assert.Null(await Compare(book.AssetId, fromBook));
            var addition = await Compare(film.AssetId, fromScreen);
            Assert.Equal("screenOnly", addition!.Second.Kind);
            Assert.Null(addition.Passage);
            Assert.Null(addition.Second.Text);
            Assert.Null(await Compare(film.AssetId, fromScreen with { PositionSeconds = 13 }));
            await settings.SetSpoilerLevelAsync(profile, SpoilerLevels.Strict);
            Assert.Null(await Compare(film.AssetId, fromScreen));
            await settings.SetSpoilerLevelAsync(profile, SpoilerLevels.Everything);
            Assert.True(await Decide(AlignmentDecision.Pending, 4));
            Assert.Null(await Compare(film.AssetId, fromScreen));
            Assert.True(await Decide(AlignmentDecision.PassageOmitted, 5));
            Assert.Null(await states.GetAsync(profile, book.AssetId));
            Assert.Null(await states.GetAsync(profile, film.AssetId));
            db.Execute("UPDATE media_assets SET content_hash='changed' WHERE id=@id", new { id = book.AssetId });
            Assert.Null(await Compare(book.AssetId, fromBook));
            Assert.Null((await service.ReadAsync(film.AssetId, request, visible, default))!.KeptScene);
        }
        finally
        {
            if (connectionString != null)
            {
                using var pool = new Microsoft.Data.Sqlite.SqliteConnection(connectionString);
                Microsoft.Data.Sqlite.SqliteConnection.ClearPool(pool);
            }
            File.Delete(path + "-alternate.epub");
            File.Delete(epub);
            File.Delete(path);
        }
    }

    [Fact]
    public async Task EpisodeLinksArePersonalBidirectionalAndInvalidatedOnMoveOrDeletion()
    {
        var path = Path.Combine(Path.GetTempPath(), $"story-{Guid.NewGuid():N}.db");
        string? connectionString = null;
        try
        {
            using var database = new DatabaseConnection(path);
            database.InitializeSchema();
            using var db = database.CreateConnection();
            connectionString = db.ConnectionString;
            var profile = Guid.NewGuid();
            var second = Guid.NewGuid();
            db.Execute("INSERT INTO profiles(id,display_name,created_at) VALUES(@profile,'A','now'),(@second,'B','now')",
                new { profile, second });
            DisplayWorkRow FileRow(string kind, string file)
            {
                var row = new DisplayWorkRow
                {
                    AssetId = Guid.NewGuid(),
                    WorkId = Guid.NewGuid(),
                    EditionId = Guid.NewGuid(),
                    MediaType = kind
                };
                db.Execute("""
                    INSERT INTO works(id,media_type,work_kind,ownership) VALUES(@WorkId,@kind,'standalone','Owned');
                    INSERT INTO editions(id,work_id) VALUES(@EditionId,@WorkId);
                    INSERT INTO media_assets(id,edition_id,content_hash,file_path_root) VALUES(@AssetId,@EditionId,@file,@file);
                    """, new { row.WorkId, row.EditionId, row.AssetId, kind, file });
                return row;
            }
            Guid Add(DisplayWorkRow row, Guid owner, double position)
            {
                var id = Guid.NewGuid();
                db.Execute("""
                    INSERT INTO audiobook_bookmarks(id,profile_id,asset_id,work_id,position_seconds,label,created_at)
                    VALUES(@id,@owner,@AssetId,@WorkId,@position,'Canterbury',datetime('now'));
                    """, new { id, owner, row.AssetId, row.WorkId, position });
                return id;
            }
            var audio = FileRow("Audiobooks", "book.m4b");
            var episode = FileRow("TV", "episode.mkv");
            var scene = Add(episode, profile, 11);
            var moment = Add(audio, profile, 24);
            var foreign = Add(audio, second, 21);
            var repo = new AudiobookBookmarkRepository(database);
            var service = new StoryMomentReader(repo, new ReadingSyncRepository(database), null!, new AdaptationRepository(database));
            Task<bool> Connect(Guid target) => repo.LinkStoryAsync(profile, scene, episode.AssetId, target, audio.AssetId, default);
            async Task<StoryMoment> Read(DisplayWorkRow row, params DisplayWorkRow[] allowed) =>
                Assert.Single((await service.ReadAsync(row.AssetId, new(profile, row.WorkId, 30), allowed, default))!.Saved);
            Assert.False(await Connect(foreign));
            Assert.True(await Connect(moment));
            Assert.False(await Connect(moment));
            Assert.Empty((await service.ReadAsync(audio.AssetId, new(profile, audio.WorkId, 23), [audio, episode], default))!.Saved);
            Assert.Empty((await Read(episode, episode)).Related);
            Assert.Equal(moment, Assert.Single((await Read(episode, episode, audio)).Related).Id);
            Assert.Equal(scene, Assert.Single((await Read(audio, episode, audio)).Related).Id);
            var book = FileRow("Books", "book.epub");
            var hit = new ReadingSyncAnchorDto(8, 30, 39, 24000, 28000, 10, 42) { IsSentence = true };
            db.Execute("""
                INSERT INTO reading_sync_pairs(book_id,audio_id,revision) VALUES(@bookId,@audioId,'2:test');
                INSERT INTO reading_sync_windows(book_id,audio_id,start_ms,priority,result_json)
                VALUES(@bookId,@audioId,20000,1,@json);
                """, new { bookId = book.AssetId, audioId = audio.AssetId, json = System.Text.Json.JsonSerializer.Serialize(new[] { hit }) });
            Assert.Null((await Read(episode, episode, audio)).Passage);
            Assert.Equal(hit, (await Read(episode, episode, audio, book)).Passage!.Anchor);
            Assert.False(await repo.LinkStoryAsync(profile, scene, episode.AssetId, null, audio.AssetId, default, foreign));
            Assert.True(await repo.LinkStoryAsync(profile, scene, episode.AssetId, null, audio.AssetId, default, moment));
            Assert.Null((await Read(episode, episode, audio, book)).Passage);
            Assert.True(await Connect(moment));
            db.Execute("UPDATE audiobook_bookmarks SET position_seconds=25 WHERE id=@moment", new { moment });
            Assert.Empty((await Read(episode, episode, audio)).Related);
            Assert.True(await Connect(moment));
            db.Execute("UPDATE media_assets SET content_hash='replaced' WHERE id=@id", new { id = episode.AssetId });
            Assert.Empty((await Read(audio, episode, audio)).Related);
            Assert.True(await Connect(moment));
            db.Execute("DELETE FROM audiobook_bookmarks WHERE id=@moment", new { moment });
            Assert.Empty((await Read(episode, episode, audio)).Related);
        }
        finally
        {
            if (connectionString != null)
            {
                using var pool = new Microsoft.Data.Sqlite.SqliteConnection(connectionString);
                Microsoft.Data.Sqlite.SqliteConnection.ClearPool(pool);
            }
            File.Delete(path);
        }
    }
}
