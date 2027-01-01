using Dapper;
using MediaEngine.AI.Whisper;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Tests;

public sealed class AdaptationAlignmentTests
{
    [Fact]
    public void ShortQuotesNeedDistinguishingWordsInsideTheQuote()
    {
        const string familiar = "I really do not know";
        const string specific = "Check the cobalt compass again";
        var filler = string.Join(" ", Enumerable.Repeat("rain", 4000));
        var index = new AdaptationIndex([filler, $"{familiar} why the bronze lantern fell. {specific}."], default);
        Assert.Empty(index.Match([new(0, 10000, 12000, $"Lantern? {familiar}")], [], default));
        Assert.Single(index.Match([new(0, 10000, 12000, specific)], [], default));
    }

    [Fact]
    public void ExchangesRequireDistinctDetailsCloseTogetherInOneUnambiguousPassage()
    {
        var filler = string.Join(" ", Enumerable.Repeat("rain", 4000));
        const string paragraph = "The cobalt compass was locked inside the amber lighthouse beside the bronze lantern.";
        string[] sections = [filler, paragraph];
        var index = new AdaptationIndex(sections, default);
        var first = new SubtitleLine(0, 10000, 12000, "Look at the cobalt compass.");
        var last = new SubtitleLine(1, 13000, 15000, "Try the amber lighthouse.");
        SubtitleLine[] lines = [first, last];
        var hit = Assert.Single(index.AddExchanges([], lines, default));
        Assert.Equal(1, hit.Book.SpineIndex);
        Assert.Equal(10000, hit.Screen.Start);
        Assert.Equal(15000, hit.Screen.End);
        Assert.Equal(0, hit.PhraseLength);
        Assert.Equal(4, hit.SharedWords);
        Assert.Equal(hit, Assert.Single(index.AddExchanges([hit], lines, default)));
        Assert.Empty(index.Exchanges([first, last with { Text = first.Text }], default));
        Assert.Empty(index.Exchanges([first, last with { StartMs = 16000, EndMs = 18000 }], default));
        Assert.Empty(new AdaptationIndex([filler, paragraph, paragraph], default).Exchanges(lines, default));

        var book = new AdaptationAlignmentService.DialogueBook(sections);
        Assert.Empty(book.Exchanges(lines, null, null, 14999, default));
        Assert.Equal(hit, Assert.Single(book.Exchanges(lines, null, null, 15000, default)).Item);
        Assert.Empty(book.Exchanges(lines, 0, 1, 0, default));
        Assert.Equal(hit, Assert.Single(book.Exchanges(lines, 1, 1, 0, default)).Item);
    }

    [Fact]
    public void RecapEvidenceRequiresContinuousDialogueOutsideTheEarlierOpening()
    {
        const string caption = "The crew watched a ship appear in the harbour.";
        var first = new SubtitleLine(0, 100000, 102000, "The crew watched a ship");
        var last = new SubtitleLine(1, 103000, 105000, "appear in the harbour.");
        Assert.True(AdaptationAlignmentService.RepeatsDialogue(caption, [first, last], default));
        Assert.False(AdaptationAlignmentService.RepeatsDialogue(first.Text, [first, last], default));
        Assert.False(AdaptationAlignmentService.RepeatsDialogue(caption,
            [first, last with { StartMs = 106000, EndMs = 109000 }], default));
        Assert.False(AdaptationAlignmentService.RepeatsDialogue(caption, [new(0, 10000, 13000, caption)], default));
    }

    [Fact]
    public void AutomaticQuotesRequireDistinctiveContinuousDialogueUniqueInBothFiles()
    {
        const string line = "The crew watched a ship appear in the harbour.";
        var book = new AdaptationAlignmentService.DialogueBook([line]);
        var cue = new SubtitleLine(0, 10000, 12000, line);
        Assert.Single(book.Quotes([cue], null, null, 12000, default));
        Assert.Empty(book.Quotes([cue, cue with { StartMs = 70000, EndMs = 72000 }], null, null, 12000, default));
        Assert.Empty(new AdaptationAlignmentService.DialogueBook([line, line]).Quotes([cue], 0, 1, 0, default));
        Assert.Empty(book.Quotes([cue with { Text = "The crew watched a ship" },
            new(1, 18000, 19000, "appear in the harbour.")], 0, 1, 0, default));
        Assert.Empty(book.Quotes([cue with { Text = "The crew watched a ship appear in the" }], 0, 1, 0, default));
        Assert.Empty(book.Quotes([cue], 1, 1, 0, default));
    }

    [Fact]
    public void LocalEventHintsRequireSharedEvidenceAndRejectInventedParticipants()
    {
        const string screen = "[wheels squeal] Nora wants to protect the harbour";
        string[] book = ["nora", "protect", "harbour", "squeal"];
        string[] clues = ["harbour", "squeal"];
        var finding = new AdaptationIndex.Finding("Nora", "Protect", "harbour", "same");
        Assert.Equal(new EventEvidence("protect", "Nora", true, "harbour"),
            AdaptationIndex.Ground(finding, screen, book, clues, true));
        Assert.Null(AdaptationIndex.Ground(finding with { Focus = "squeal" }, screen, book, clues, true));
        Assert.Null(AdaptationIndex.Ground(finding with { Focus = "pirate" }, screen, book, clues, true));
        Assert.Null(AdaptationIndex.Ground(finding with { Match = "different" }, screen, book, clues, true));
        var unsupported = AdaptationIndex.Ground(finding with { Person = "Dana", Action = "sail" }, screen, book, clues, false);
        Assert.Null(unsupported!.Action);
        Assert.Null(unsupported.Participant);
        Assert.Null(AdaptationIndex.Ground(finding, screen, ["harbour"], clues, true)!.Participant);
    }

    [Fact]
    public void ExtraLocalSuggestionsStayPendingEvenWhenTheWordScoreIsHigh()
    {
        var extra = new AdaptationCandidate(0, new(PlacementKind.Time, 124000),
            new(PlacementKind.Passage, 0, 89, 1, 1), AlignmentEvidence.Similarity, 10, 8, .7,
            Event: new("rescue", "Nora", true, "harbour"));
        var result = Assert.Single(SceneEvents.Assess([extra], []));
        Assert.Equal(SceneAssessment.CheckContext, result.Assessment);
        Assert.Equal(AlignmentDecision.Pending, result.Decision);
    }

    [Fact]
    public void CrossScreenEvidenceKeepsSecondaryAppearancesAndNeverChangesReviewState()
    {
        var scene = new AdaptationCandidate(0, new(PlacementKind.Time, 150000),
            new(PlacementKind.Passage, 35, 124, 2, 12), AlignmentEvidence.Phrase, 9, 6, .33);
        var repeated = scene with { Score = .66, Book = scene.Book with { Start = 70, End = 159 } };
        var assessed = SceneEvents.Assess([scene], [[repeated], [repeated with { Book = scene.Book with { SpineIndex = 3 } }]]);
        Assert.Equal(SceneAssessment.PossibleReference, assessed[0].Assessment);
        Assert.Equal(1, assessed[0].OtherScreens);
        Assert.Equal(AlignmentDecision.Pending, assessed[0].Decision);
        Assert.Equal(SceneAssessment.LikelyEvent, SceneEvents.Assess([repeated], [[scene]])[0].Assessment);
        Assert.Equal(SceneAssessment.RepeatedPassage, SceneEvents.Assess([scene], [[scene]])[0].Assessment);
    }

    [Fact]
    public void TwoAnchorsAndANewNameCanResolveRepeatedWordsButNotOverrideACorrection()
    {
        const string oath = "will defend the harbour through every storm";
        var filler = string.Join(" ", Enumerable.Repeat("waves", 125));
        var index = new AdaptationIndex(["Clara " + oath, filler + " Margo " + oath + " " + filler,
            .. Enumerable.Repeat("water wind rain boats sail harbour", 18)], default);
        var anchor = new AdaptationCandidate(0, new(PlacementKind.Time, 1000),
            new(PlacementKind.Passage, 0, 89, 1, 1), AlignmentEvidence.Phrase, 7, 7, .5);
        var middle = anchor with { Index = 1, Book = anchor.Book with { SpineIndex = 0 }, Screen = new(PlacementKind.Time, 60000) };
        var last = anchor with { Index = 2, Book = anchor.Book with { Start = 210, End = 269 } };
        AdaptationCandidate Resolve(AdaptationCandidate candidate, string name) =>
            index.ResolveRepeatedDialogue([anchor, candidate, last], [new(0, 60000, 62000, name + " " + oath)], default)[1];
        Assert.True(Resolve(middle, "Margo").ContextAdjusted);
        Assert.Equal(1, Resolve(middle, "Margo").Book.SpineIndex);
        Assert.Equal(middle, Resolve(middle, "Clara"));
        Assert.False(Resolve(middle with { Corrected = true }, "Margo").ContextAdjusted);
    }

    [Fact]
    public void CommonDialogueCannotBorrowAnUnrelatedRareTermFromAnotherCue()
    {
        var index = new AdaptationIndex([.. Enumerable.Repeat("we have been there many times before", 80),
            "we have been there many times before lighthouse"], default);
        string[] words = ["we", "have", "been", "there", "many", "times", "before", "lighthouse"];
        SubtitleLine[] lines = [new(0, 0, 900, "We have been there many times before"),
            new(1, 12000, 13000, "The lighthouse")];
        Assert.False(index.HasLocalEvidence(words, lines, 0));
        Assert.True(index.HasLocalEvidence(words, lines, 12000));
    }

    private const string Scene = "Those seven fishing boats left the harbour before the storm arrived";
    private static readonly SubtitleLine[] Lines = [new(1, 12000, 15000, Scene)];

    [Fact]
    public void EvidencePreservesWordingAndChecksCorrectedPositionsAgainstTheEdition()
    {
        Assert.Equal("A Very Long Heading with More Than Seven Words & Punctuation",
            AdaptationPreview.Heading("<title>A Very Long Heading with More Than Seven Words &amp; Punctuation</title>"));
        Assert.Null(AdaptationPreview.Heading("<p>No chapter title</p>"));
        string[] sections = ["", "It’s cold. " + Scene + ".", "", "Beyond the ridge the rescue crew waited."];
        var source = new AdaptationIndex(sections, default).Match(Lines, [], default).Single().Book;
        var first = AdaptationPreview.Find(sections, source, null, "The boat", default)!;
        Assert.StartsWith("It’s cold.", first.Text);
        Assert.Null(first.Previous);
        Assert.Equal(3, first.Next!.SpineIndex);
        var replacement = AdaptationPreview.Find(sections, source, "rescue crew", null, default)!;
        Assert.Equal(first.Next, replacement.Position);
        Assert.Equal(first.Position, replacement.Previous);
        Assert.Null(AdaptationPreview.Find(sections, source with { WordCheck = source.WordCheck + 1 }, null, null, default));
        Assert.Null(AdaptationPreview.Find(sections, source, "not present", null, default));
    }

    private sealed class SampleEncoder : ILocalPassageEncoder
    {
        public float[][] Encode(IReadOnlyList<string> windows, CancellationToken ct) =>
            windows.Select(_ => new float[] { 1, 0 }).ToArray();
    }

    [Fact]
    public void SemanticRankingIsExplicitAndStillRequiresMatchingWords()
    {
        var lexical = new AdaptationIndex([Scene], default);
        var semantic = new AdaptationIndex([Scene], default, new SampleEncoder());
        var baseline = Assert.Single(lexical.Match(Lines, [], default));
        var enhanced = Assert.Single(semantic.Match(Lines, [], default));
        Assert.Equal(baseline.Book, enhanced.Book);
        Assert.True(enhanced.Score > baseline.Score);
        Assert.Empty(semantic.Match([new(1, 100, 200, "An unrelated passage without shared terms")], [], default));
    }

    [Fact]
    public void NavigationPagesDoNotMatchOrRenumberBookSpines()
    {
        var contents = AdaptationIndex.SectionText($"<title>Contents</title><a>{Scene}</a>");
        var navigation = AdaptationIndex.SectionText($"<nav epub:type='toc'>{Scene}</nav>");
        var chapter = AdaptationIndex.SectionText($"<p>{Scene}</p>");
        var index = new AdaptationIndex([contents, navigation, chapter], default);
        Assert.Equal(2, Assert.Single(index.Match(Lines, [], default)).Book.SpineIndex);
    }

    [Fact]
    public void UntimedWordsShareOnlyTheNextIdenticalTimestampInTheClip()
    {
        var lines = new List<SubtitleLine>();
        LocalAdaptationSpeech.AppendTimedWords(lines,
        [
            new() { StartMs = 0, EndMs = 0, Text = "discard" },
            new() { StartMs = 100, EndMs = 100, Text = "The" },
            new() { StartMs = 100, EndMs = 100, Text = "clock" },
            new() { StartMs = 100, EndMs = 800, Text = "stopped" },
            new() { StartMs = 30000, EndMs = 30000, Text = "dangling" }
        ], 30000);
        Assert.Equal(new SubtitleLine(0, 30100, 30800, "The clock stopped"), Assert.Single(lines));
    }

    [Fact]
    public void SpeechAnchorCoversTheContinuousPhraseAndRejectsLongPauses()
    {
        var passage = ReadingSyncIndex.Words("A brass compass pointed toward the harbour");
        SubtitleLine[] cues = [new(0, 500, 1000, "brass compass"), new(1, 1100, 1800, "pointed"),
            new(2, 2000, 3300, "toward the harbour")];
        var found = AdaptationIndex.SpokenPhrase(cues, passage, out var length);
        Assert.Equal(6, length);
        Assert.Equal(500, found!.StartMs);
        Assert.Equal(3300, found.EndMs);
        cues[2] = new(2, 5000, 6000, "toward the harbour");
        Assert.Null(AdaptationIndex.SpokenPhrase(cues, passage, out _));
    }

    [Fact]
    public void TwoUniqueSpokenFragmentsCanSurviveAnEditButCannotCrossScenes()
    {
        const string chapter = "The missing silver compass was gone by the time the harbour bells rang twice.";
        const string first = "The missing silver compass";
        const string last = "harbour bells rang twice";
        var book = new AdaptationAlignmentService.DialogueBook([chapter]);
        SubtitleLine[] words = [new(0, 900, 1700, first), new(1, 1800, 2400, "listen"), new(2, 2500, 3900, last)];
        var candidate = Assert.Single(book.SpokenPairs(words, default));
        Assert.Equal(AlignmentDecision.Pending, candidate.Decision);
        Assert.Equal(900, candidate.Screen.Start);
        Assert.Equal(3900, candidate.Screen.End);
        Assert.NotNull(book.Preview(candidate.Book, default));
        Assert.Empty(book.SpokenPairs([.. words, new(3, 7000, 8000, first)], default));
        Assert.Empty(new AdaptationAlignmentService.DialogueBook([chapter, chapter]).SpokenPairs(words, default));
        Assert.Empty(book.SpokenPairs([words[0], words[1] with { Text = "never" }, words[2]], default));
        Assert.Empty(book.SpokenPairs([words[0] with { Text = last }, words[2] with { Text = first }], default));
        Assert.Empty(book.SpokenPairs([words[0], new(1, 9000, 10000, last)], default));
    }

    [Fact]
    public void SpeechPrefersEnglishProgrammeAudioEvenWhenTheDubIsDefault()
    {
        var dub = new MediaProbeAudioStream(0, null, "por", true);
        var commentary = new MediaProbeAudioStream(1, null, "eng", true, IsCommentary: true);
        var programme = new MediaProbeAudioStream(2, null, "en-US", false);
        Assert.Equal(programme, LocalAdaptationSpeech.SelectAudio([dub, commentary, programme]));
        Assert.Equal(dub, LocalAdaptationSpeech.SelectAudio([dub, commentary]));
        Assert.Null(LocalAdaptationSpeech.SelectAudio([commentary]));
    }

    [Fact]
    public void MatchesOutOfOrderWithNoChapterRatioOrDialogueInResults()
    {
        const string second = "Silence settled over the frozen valley as the lanterns faded away";
        var index = new AdaptationIndex([Scene, second], default);
        var matches = index.Match([new(0, 1000, 3000, second), new(1, 51000, 54000, Scene)], [], default);
        Assert.Equal([1, 0], matches.Select(x => x.Book.SpineIndex!.Value));
        Assert.All(matches, x =>
        {
            Assert.True(x.Screen.IsValid() && x.Book.IsValid());
            Assert.Equal(AlignmentEvidence.Phrase, x.Evidence);
            Assert.Equal(AlignmentDecision.Pending, x.Decision);
        });
        Assert.DoesNotContain("boats", System.Text.Json.JsonSerializer.Serialize(matches));
        Assert.Single(index.Match([], Lines, default));
        Assert.Empty(index.Match([new(1, 2000, 3500, "We are still here on the beach")], [], default));
        Assert.Empty(index.Match([new(1, 1000, 91000, Scene)], [], default));
        Assert.Empty(new AdaptationIndex([Scene, Scene], default).Match(Lines, [], default));
        Assert.Throws<OperationCanceledException>(() => index.Match(Lines, [], new CancellationToken(true)));
    }

    [Fact]
    public async Task CacheSurvivesReopenButNeverSharesReviewsOrReusesChangedSources()
    {
        var path = Path.Combine(Path.GetTempPath(), $"adaptation-{Guid.NewGuid():N}.db");
        string? connectionString = null;
        try
        {
            using var database = new DatabaseConnection(path);
            database.InitializeSchema();
            using var db = database.CreateConnection();
            connectionString = db.ConnectionString;
            var profile = Guid.NewGuid();
            db.Execute("INSERT INTO profiles(id,display_name,created_at) VALUES(@profile,'Reviewer','now')", new { profile });
            Guid Asset(string kind, string file)
            {
                var id = Guid.NewGuid();
                db.Execute("""
                    INSERT INTO works(id,media_type,work_kind,ownership) VALUES(@work,@kind,'standalone','Owned');
                    INSERT INTO editions(id,work_id) VALUES(@edition,@work);
                    INSERT INTO media_assets(id,edition_id,content_hash,file_path_root) VALUES(@id,@edition,@file,@file);
                    """, new { id, kind, file, work = Guid.NewGuid(), edition = Guid.NewGuid() });
                return id;
            }
            var screen = Asset("Movies", "video.mkv");
            var book = Asset("Books", "book.epub");
            var subtitles = new SubtitleIndexRepository(database);
            var track = new SubtitleTrackSource(Guid.NewGuid(), screen, SubtitleSourceKind.Embedded,
                null, 2, "eng", "v1", null);
            var repo = new AdaptationRepository(database);
            Assert.Null(repo.Resolve(screen, book, null, false));
            await subtitles.SaveIndexedTrackAsync(track, Lines, [], "", DateTimeOffset.UtcNow);
            Assert.Null(repo.Resolve(screen, book, Guid.NewGuid(), false));
            var source = repo.Resolve(screen, book, null, false)!;
            var matches = new AdaptationIndex([Scene], default).Match(Lines, [], default);
            Assert.True(await repo.SaveAsync(source, matches, default));
            var edit = new AdaptationReview(profile, book, source.Revision, 0, AlignmentDecision.Keep, 0);
            var assisted = repo.Resolve(screen, book, null, false, localAi: true)!;
            Assert.NotEqual(source.Revision, assisted.Revision);
            var at = matches.Single().Screen.Start;
            var visible = new HashSet<Guid> { book };
            Assert.Null(repo.KeptScene(screen, profile, visible, at, default));
            var screens = new HashSet<Guid> { screen };
            var passage = matches.Single().Book;
            var spine = passage.SpineIndex!.Value;
            var word = (int)passage.Start;
            Assert.Null(repo.KeptPassage(book, profile, screens, spine, word, default));
            Assert.Null(repo.Read(assisted, profile));
            Assert.True(await repo.SaveAsync(assisted, matches, default));
            Assert.False(await repo.ReviewAsync(screen, edit with { UseLocalAi = true }, default));
            Assert.True(await repo.ReviewAsync(screen, edit with { UseLocalAi = true, Revision = assisted.Revision }, default));
            Assert.Equal(matches.Single().Book, repo.KeptScene(screen, profile, visible, at, default)?.Book);
            Assert.Equal(at, repo.KeptPassage(book, profile, screens, spine, word, default)?.Screen.Start);
            Assert.Null(repo.KeptPassage(book, Guid.NewGuid(), screens, spine, word, default));
            Assert.Null(repo.KeptPassage(book, profile, new HashSet<Guid>(), spine, word, default));
            Assert.Null(repo.KeptPassage(book, profile, screens, spine + 1, word, default));
            Assert.Null(repo.KeptPassage(book, profile, screens, spine, (int)passage.End!.Value + 1, default));
            Assert.Null(repo.KeptScene(screen, Guid.NewGuid(), visible, at, default));
            Assert.Null(repo.KeptScene(screen, profile, new HashSet<Guid>(), at, default));
            Assert.Null(repo.KeptScene(screen, profile, visible, at - 1, default));
            Assert.Null(repo.KeptScene(screen, profile, visible, at + 45000, default));
            Assert.Equal(AlignmentDecision.Pending, repo.Read(source, profile)!.Candidates.Single().Decision);
            Assert.False(await repo.ReviewAsync(screen, edit with { Index = 1 }, default));
            Assert.True(await repo.ReviewAsync(screen, edit, default));
            Assert.False(await repo.ReviewAsync(screen, edit, default));
            var reopened = new AdaptationRepository(database);
            Assert.Equal(AlignmentDecision.Keep, reopened.Read(source, profile)!.Candidates.Single().Decision);
            Assert.Equal(AlignmentDecision.Pending, reopened.Read(source, Guid.NewGuid())!.Candidates.Single().Decision);
            var correction = new EditionPosition(PlacementKind.Passage, 15, 24, 2, 13);
            Assert.True(await repo.ReviewAsync(screen, edit with { ExpectedVersion = 1, Replacement = correction }, default));
            var adjusted = reopened.Read(source, profile)!.Candidates.Single();
            Assert.True(adjusted.Corrected);
            Assert.Equal(correction, adjusted.Book);
            Assert.Null(repo.KeptScene(screen, profile, visible, at, default));
            Assert.True(await repo.ReviewAsync(screen, edit with
            {
                Revision = assisted.Revision,
                UseLocalAi = true,
                ExpectedVersion = 1,
                Decision = AlignmentDecision.RelatedOnly
            }, default));
            Assert.Equal(correction, repo.KeptScene(screen, profile, visible, at, default)?.Book);
            Assert.Equal(matches.Single().Book, reopened.Read(source, Guid.NewGuid())!.Candidates.Single().Book);
            Assert.True(await repo.ReviewAsync(screen, edit with { ExpectedVersion = 2, Decision = AlignmentDecision.Pending }, default));
            Assert.Equal(matches.Single(), reopened.Read(source, profile)!.Candidates.Single());
            Assert.Null(repo.KeptScene(screen, profile, visible, at, default));
            Assert.Null(repo.Read(repo.Resolve(screen, book, null, true)!, profile));
            await subtitles.SaveIndexedTrackAsync(track with { SourceStamp = "v2" }, Lines, [], "", DateTimeOffset.UtcNow);
            Assert.Null(repo.Read(source, profile));
            Assert.False(await repo.SaveAsync(source, matches, default));
            Assert.False(await repo.ReviewAsync(screen, edit with { ExpectedVersion = 1 }, default));
            var fresh = repo.Resolve(screen, book, null, false)!;
            Assert.True(await repo.SaveAsync(fresh, matches, default));
            db.Execute("UPDATE media_assets SET content_hash='replacement' WHERE id=@book", new { book });
            Assert.Null(repo.Read(fresh, profile));
            Assert.False(await repo.SaveAsync(fresh, matches, default));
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
