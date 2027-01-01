using Dapper;
using MediaEngine.AI.Configuration;
using MediaEngine.AI.Infrastructure;
using MediaEngine.AI.Whisper;
using MediaEngine.Application.LocalAi;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests;

public sealed class ReadingSyncTests
{
    [Theory]
    [InlineData(32)]
    [InlineData(63)]
    [InlineData(95)]
    [InlineData(96)]
    [InlineData(257)]
    [InlineData(3601)]
    [InlineData(14400)]
    public void NarrationWindowsCoverEverySecondExactlyOnce(int duration)
    {
        var plan = new NarrationPlan(duration);
        var seen = new HashSet<long>();
        for (var i = 0; i < plan.Count; i++)
        {
            var (start, length) = plan.Window(i);
            Assert.InRange(length, 1, 31);
            for (var t = start; t < start + length; t++)
            {
                Assert.True(seen.Add(t));
            }
            Assert.Equal(seen.Count, plan.Covered(i + 1));
        }
        Assert.Equal(duration, seen.Count);
        Assert.Equal(0, seen.Min());
        Assert.Equal(duration - 1, seen.Max());
        if (duration >= 3601)
        {
            Assert.Equal(200, plan.Window(24).Start);
        }
    }

    [Fact]
    public void OverlapUsesOneObservedTimingAndPreservesOtherEvidence()
    {
        var middle = new ReadingSyncAnchorDto(0, 2, 7, 1300, 3500, 6, 42) { IsSentence = true };
        var first = middle with { StartMs = 1000, EndMs = 3200 };
        var last = middle with { StartMs = 1500, EndMs = 3800 };
        var repeated = middle with { StartMs = 5000, EndMs = 7500 };
        var passage = first with { IsSentence = false };
        var conflict = first with { WordCheck = 52 };
        var section = first with { SpineIndex = 1 };
        var hits = ReadingSyncCoverage.Reconcile([last, repeated, passage, conflict, middle, first, section]);
        Assert.Equal([passage, conflict, section, middle, repeated], hits);
        Assert.Equal([first], ReadingSyncCoverage.Reconcile([last, first]));
        Assert.Equal([first, last with { EndMs = 5000 }],
            ReadingSyncCoverage.Reconcile([first, last with { EndMs = 5000 }]));
    }

    [Fact]
    public void IdleOpportunityRequiresReturnAndQuietPeriodAndIsConsumedOnce()
    {
        var visits = new ReadingSyncVisits();
        var pair = new SyncPair(Guid.NewGuid(), Guid.NewGuid(), "r");
        visits.Visit(pair, 1000, 0);
        visits.Visit(pair, 13000, 12000);
        visits.Visit(pair with { Revision = "next" }, 1000, 50000);
        Assert.Null(visits.Take(120000));
        visits.Visit(pair, 1200, 130000);
        Assert.Null(visits.Take(189999));
        Assert.Equal((pair, 12000L), visits.Take(190000)!.Value);
        Assert.Null(visits.Take(190000));
        visits.Visit(pair, 1200, 200000);
        visits.Visit(pair, 1200, 250000);
        Assert.Null(visits.Take(90000000));
        visits.Visit(pair, 1200, 90000001);
        visits.Visit(pair, 1200, 90100001);
        visits.Clear();
        Assert.Null(visits.Take(90200001));
    }

    [Fact]
    public void SpeechTimingStartsConservativelyAndSmoothsAndBoundsTheLead()
    {
        var sync = new ReadingSyncService(null!, null!, null!);
        Assert.Equal(8000, sync.PredictionLeadMs);
        sync.RecordSpeechTime(2500);
        Assert.Equal(8000, sync.PredictionLeadMs);
        sync.RecordSpeechTime(5500);
        Assert.Equal(16000, sync.PredictionLeadMs);
        sync.RecordSpeechTime(5500);
        Assert.Equal(16000, sync.PredictionLeadMs);
        sync.RecordSpeechTime(7500);
        sync.RecordSpeechTime(7500);
        Assert.Equal(24000, sync.PredictionLeadMs);
        for (var i = 0; i < 20; i++)
        {
            sync.RecordSpeechTime(long.MaxValue);
        }
        Assert.Equal(30000, sync.PredictionLeadMs);
        for (var i = 0; i < 20; i++)
        {
            sync.RecordSpeechTime(500);
        }
        Assert.Equal(8000, sync.PredictionLeadMs);
    }

    [Theory]
    [InlineData("English", null, null, null, true)]
    [InlineData(null, "ENG", null, null, true)]
    [InlineData("und", null, "en_GB", null, true)]
    [InlineData(null, "und", "", "en-US", true)]
    [InlineData("fr", null, "en", null, false)]
    [InlineData(null, "spa", null, "en", false)]
    [InlineData(null, "unknown", null, null, false)]
    [InlineData(null, null, null, "de-DE", false)]
    public void EnglishAlignmentPrefersAudioThenBook(string? audio, string? stream, string? book, string? epub, bool expected)
    {
        var job = new SyncTask
        {
            BookPath = "",
            AudioPath = "",
            Revision = "",
            AudioLanguage = audio,
            BookLanguage = book,
        };
        Assert.Equal(expected, ReadingSyncProcessor.IsEnglish(job, stream, epub));
    }

    [Fact]
    public async Task NarrationIsBoundedAndInvalidatesOnRosterChangeOrReplacement()
    {
        var path = Path.Combine(Path.GetTempPath(), $"narration-{Guid.NewGuid():N}.db");
        try
        {
            using var database = new DatabaseConnection(path);
            database.InitializeSchema();
            using var db = database.CreateConnection();
            var ct = CancellationToken.None;
            var store = new ReadingSyncRepository(database);
            var asset = Guid.NewGuid();
            db.Execute("""
                INSERT INTO narrative_roots(qid,label,level,created_at) VALUES('Q20','Test','Universe',datetime('now'));
                INSERT INTO collections(id,universe_qid) VALUES(@series,'Q20');
                INSERT INTO works(id,media_type,collection_id,wikidata_qid) VALUES(@work,'Audiobooks',@series,'Q30');
                INSERT INTO editions(id,work_id) VALUES(@edition,@work);
                INSERT INTO media_assets(id,edition_id,content_hash,file_path_root) VALUES(@asset,@edition,'a','first.mp3');
                INSERT INTO canonical_values(entity_id,key,value,last_scored_at) VALUES(@asset,'duration_sec','192',datetime('now'));
                INSERT INTO fictional_entities(id,wikidata_qid,label,entity_sub_type,fictional_universe_qid,created_at)
                  VALUES(@person,'Q40','Jim Holden','Character','Q20',datetime('now'));
                """, new { asset, series = Guid.NewGuid(), work = Guid.NewGuid(), edition = Guid.NewGuid(), person = Guid.NewGuid() });

            Assert.Equal("Jim Holden", Assert.Single(store.NarrationCast("Q20")).Name);
            var starts = new long[] { 8, 72, 136, 32, 96, 160, 0, 56, 120, 184 };
            for (var i = 0; i < starts.Length; i++)
            {
                var sample = store.NextNarration(ct)!;
                Assert.Equal(i, sample.Samples);
                Assert.Equal(starts[i], sample.StartSeconds);
                await store.ReserveAsync(sample, ct);
                Assert.Null(store.NextNarration(ct));
                await store.FinishNarrationAsync(sample, "[]", ct);
            }
            Assert.Null(store.NextNarration(ct));
            db.Execute("UPDATE fictional_entities SET label='James Holden' WHERE wikidata_qid='Q40'");
            var reset = store.NextNarration(ct)!;
            Assert.Equal(0, reset.Samples);
            await store.ReserveAsync(reset, ct);
            db.Execute("UPDATE media_assets SET content_hash='b' WHERE id=@asset", new { asset });
            await store.FinishNarrationAsync(reset, "[]", ct);
            Assert.Equal(0, store.NextNarration(ct)!.Samples);
            await store.ReserveAsync(store.NextNarration(ct)!, ct);
            await store.ClearAsync(ct);
            Assert.NotNull(store.NextNarration(ct));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task BookTurnsSurviveRestartsAndProgressiveChecksYieldToDemand()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sync-{Guid.NewGuid():N}.db");
        try
        {
            using var database = new DatabaseConnection(path);
            database.InitializeSchema();
            using var db = database.CreateConnection();
            var ct = CancellationToken.None;
            var store = new ReadingSyncRepository(database);
            Guid Asset(bool audio)
            {
                var id = Guid.NewGuid();
                db.Execute("""
                    INSERT INTO works(id,media_type,work_kind,ownership) VALUES(@work,@kind,'standalone','Owned');
                    INSERT INTO editions(id,work_id) VALUES(@edition,@work);
                    INSERT INTO media_assets(id,edition_id,content_hash,file_path_root) VALUES(@id,@edition,@hash,@file);
                    """, new
                {
                    work = Guid.NewGuid(),
                    edition = Guid.NewGuid(),
                    id,
                    hash = id.ToString("N"),
                    kind = audio ? "Audiobooks" : "Books",
                    file = id + (audio ? ".m4b" : ".epub")
                });
                return id;
            }
            var multi = Asset(false);
            var single = Asset(false);
            foreach (var book in new[] { multi, multi, multi, single })
            {
                var audio = Asset(true);
                db.Execute("INSERT INTO reading_sync_pairs(book_id,audio_id,revision) VALUES(@book,@audio,'2:test')", new { book, audio });
            }
            while (store.Next(false, false) is { } file)
            {
                await store.SeedAsync(file, file.BookId == multi ? 120000 : 240000, [new(0, 1)], ct);
            }

            var first = store.Next(true, false)!;
            await store.FinishAsync(first, "[{}]", ct);
            store = new ReadingSyncRepository(database);
            Assert.NotEqual(first.BookId, store.Next(true, false)!.BookId);
            while (store.Next(true, false) is { } opening)
            {
                await store.FinishAsync(opening, "[{}]", ct);
            }
            Assert.True(await store.ExpandAsync(ct));
            Assert.False(await store.ExpandAsync(ct));
            Assert.Null(store.Next(true, false));
            var background = store.Next(true, true)!;
            Assert.Equal(4, background.Priority);
            Assert.Equal(background.DurationMs / 2, background.StartMs);
            await store.FinishAsync(background, null, ct);
            Assert.True(await store.RequestAsync(background.BookId, background.AudioId, 32000, ct));
            Assert.True(store.Pending(background.BookId, background.AudioId, 32000));
            var settings = new AiSettings { AudioPackEnabled = true, ReadingSyncSpeechEnabled = true };
            var inventory = new ModelInventory(settings, NullLogger<ModelInventory>.Instance);
            inventory.SetState(AiModelRole.Audio, AiModelState.Ready);
            var sync = new ReadingSyncService(store, settings, inventory);
            var visible = new HashSet<Guid> { background.AudioId };
            Assert.Null(sync.Target(background.AudioId, visible, 32000));
            visible.Add(background.BookId);
            Assert.True(sync.Target(background.AudioId, visible, 32000)?.Pending);
            Assert.False(sync.Target(background.AudioId, visible, 50000)?.Pending);
            settings.ReadingSyncPaused = true;
            Assert.Null(sync.Target(background.AudioId, visible, 32000));
            var request = store.Next(true, false)!;
            Assert.Equal(0, request.Priority);
            Assert.Equal(30000, request.StartMs);
            await store.FinishAsync(request, "[]", ct);
            Assert.False(store.Pending(background.BookId, background.AudioId, 32000));
            Assert.False(await store.RequestAsync(background.BookId, background.AudioId, 32000, ct));
            Assert.Null(store.Next(false, true));

            db.Execute("UPDATE reading_sync_windows SET retry_at=0");
            for (var round = 0; round < 12; round++)
            {
                while (store.Next(true, true) is { } job)
                {
                    await store.FinishAsync(job, "[]", ct);
                }
                if (!await store.ExpandAsync(ct))
                {
                    break;
                }
            }
            Assert.Null(store.Next(true, true));
            Assert.False(await store.ExpandAsync(ct));
            using var pool = new Microsoft.Data.Sqlite.SqliteConnection(db.ConnectionString);
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(pool);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private const string Passage = "The light by the window had gone out";

    private static TranscriptionSegment[] Narrate(string text) =>
        text.Split(' ').Select((word, i) => new TranscriptionSegment
        {
            Text = word,
            StartMs = 200 + i * 300,
            EndMs = 500 + i * 300,
        }).ToArray();

    [Fact]
    public void FocusedRepairRetainsBookChecksumAndRealEdgesWithoutChangingExactPassages()
    {
        const string printed = "Doctor Clark carried a heavy lantern past Mira and walked down the old road to the empty station.";
        const string spoken = "Dr Clark carried a heavy lantern past Meera and walked down the old road to the empty station.";
        var index = new ReadingSyncIndex([printed]);
        var exact = Assert.Single(index.Align(Narrate(printed), 5000, true), a => a.IsSentence);
        var hits = index.Align(Narrate(spoken), 5000, true);
        Assert.Equal(exact, Assert.Single(hits, a => a.IsSentence));
        Assert.DoesNotContain(hits, a => !a.IsSentence && a.FirstWord <= 7 && a.LastWord >= 7);
        Assert.DoesNotContain(index.Align(Narrate(spoken), 5000), a => a.IsSentence);
        Assert.Empty(new ReadingSyncIndex([printed, printed]).Align(Narrate(spoken), 5000, true));
        var bad = Narrate(spoken);
        bad[0] = new() { Text = "Dr", StartMs = 0, EndMs = 500 };
        Assert.DoesNotContain(index.Align(bad, 5000, true), a => a.IsSentence);
    }

    [Theory]
    [InlineData("She took the letter from Maya and carried it past Rowan to the other end of the empty hall.", true)]
    [InlineData("He took the letter from Maya and carried it past Rowan to the other end of the empty hall.", false)]
    [InlineData("She took the letter from Maya and carried it past Rowan to the other end of the empty wall.", false)]
    [InlineData("She took the letter from Maya then carried it past Rowan to the other end of the empty hall.", false)]
    [InlineData("She took the letter from Maya and carried it past Rowan to the other side of the empty hall.", false)]
    public void InteriorErrorsRequireStableEdgesAndAnExactRun(string speech, bool recovered)
    {
        var index = new ReadingSyncIndex(["She took the letter from Maia and carried it past Roan to the other end of the empty hall."]);
        Assert.Equal(recovered, index.Align(Narrate(speech), 1000, true).Any(a => a.IsSentence));
    }

    [Fact]
    public void RepeatedJoinedNameNeedsTheSameMappingAndEquivalentNumber()
    {
        const string text = "We left the Red Cliff station shortly after two thousand travelers boarded the final train to Red Cliff station. Then the light by the window had gone out.";
        const string speech = "We left the Redclif station shortly after 2,000 travelers boarded the final train to Redclif station. Then the light by the window had gone out.";
        var index = new ReadingSyncIndex([text]);
        bool First(string words) => index.Align(Narrate(words), 0, true).Any(a => a.IsSentence && a.FirstWord == 0);
        Assert.True(First(speech));
        Assert.False(First(speech.Replace("2,000", "3,000", StringComparison.Ordinal)));
        Assert.False(First(speech.Replace("to Redclif", "to Redford", StringComparison.Ordinal)));
    }

    [Fact]
    public void NearClippedOnsetRequiresAdjacentSentenceInEarlierWindow()
    {
        var index = new ReadingSyncIndex(["Behind them. The light by the window had gone out."]);
        var words = Narrate(Passage);
        var preceding = new ReadingSyncAnchorDto(0, 0, 1, 8000, 9500, 2, 42) { IsSentence = true };
        bool IsTimed(ReadingSyncAnchorDto earlier, long onset = 30)
        {
            words[0] = new() { Text = "The", StartMs = onset, EndMs = 500 };
            return index.Align(words, 10000, true, () => [earlier]).Any(a => a.IsSentence);
        }
        Assert.True(IsTimed(preceding));
        Assert.False(IsTimed(preceding, 0));
        Assert.False(IsTimed(preceding with { SpineIndex = 1 }));
        Assert.False(IsTimed(preceding with { LastWord = 0 }));
        Assert.False(IsTimed(preceding with { EndMs = 8900 }));
        Assert.False(IsTimed(preceding with { IsSentence = false }));
        Assert.DoesNotContain(index.Align(words, 10000, true), a => a.IsSentence);
    }

    [Fact]
    public void OnlyUniqueOrderedSpeechYieldsCoordinates()
    {
        TranscriptionSegment[] words = [new() { Text = Passage, StartMs = 300, EndMs = 4300 }];
        Assert.Null(new ReadingSyncIndex([Passage, Passage]).Match(words, 10000));
        Assert.Null(new ReadingSyncIndex(["the window"]).Match(words, 10000));
        var hit = new ReadingSyncIndex(["intro", "At dawn, " + Passage + "."]).Match(words, 10000);
        Assert.NotNull(hit);
        Assert.Equal(1, hit.SpineIndex);
        Assert.Equal(2, hit.FirstWord);
        Assert.Equal(9, hit.LastWord);
        Assert.Equal(10300, hit.StartMs);
        Assert.Equal(14300, hit.EndMs);
        Assert.Equal(3203308822u, hit.WordCheck);
    }

    [Fact]
    public void FocusedCheckRecoversShortDialogueBeyondARecognitionError()
    {
        const string text = "The light by the window had gone out. Suddenly they ran outside. Stay here. Nobody saw them leave.";
        var index = new ReadingSyncIndex([text]);
        var words = text.Replace("Suddenly", "Eventually", StringComparison.Ordinal).Split(' ')
            .Select((word, i) => new TranscriptionSegment { Text = word, StartMs = 250 * i, EndMs = 250 * (i + 1) }).ToArray();
        var hits = index.Align(words, 10000, focused: true);
        var dialogue = Assert.Single(hits, hit => hit.FirstWord == 12 && hit.IsSentence);
        Assert.Equal((13, 13000L, 13500L, 2), (dialogue.LastWord, dialogue.StartMs, dialogue.EndMs, dialogue.ContextBefore));
        Assert.NotNull(dialogue.ContextCheck);
        Assert.DoesNotContain(hits, hit => hit.FirstWord <= 8 && hit.LastWord >= 8);
        Assert.Empty(new ReadingSyncIndex([text, text]).Align(words, 0, focused: true));
        Assert.Empty(index.Align(words[12..14], 0, focused: true));
    }

    [Fact]
    public void InteriorPointTimingPreservesOnlyASentenceWithRealEdges()
    {
        var index = new ReadingSyncIndex([Passage + "."]);
        var segments = Passage.Split(' ').Select((text, i) =>
            new TranscriptionSegment { Text = text, StartMs = 200 + i * 300, EndMs = 500 + i * 300 }).ToArray();
        var point = segments[3].StartMs;
        segments[3] = new() { Text = segments[3].Text, StartMs = point, EndMs = point };
        Assert.DoesNotContain(index.Align(segments, 0), a => a.IsSentence);
        segments[4] = new() { Text = segments[4].Text, StartMs = point, EndMs = segments[4].EndMs };
        var sentence = Assert.Single(index.Align(segments, 0), a => a.IsSentence);
        Assert.Equal((200L, 2600L, 3203308822u), (sentence.StartMs, sentence.EndMs, sentence.WordCheck));
        segments[4] = new() { Text = segments[4].Text, StartMs = point, EndMs = point };
        segments[5] = new() { Text = segments[5].Text, StartMs = point, EndMs = segments[5].EndMs };
        Assert.DoesNotContain(index.Align(segments, 0), a => a.IsSentence);
    }

    [Fact]
    public void CompoundWordUsesOneIntervalWithoutSplittingASentenceBoundary()
    {
        const string text = "Her hand-made compass pointed to the river.";
        var segments = text.Split(' ').Select((word, i) =>
            new TranscriptionSegment { Text = word, StartMs = i * 300, EndMs = (i + 1) * 300 }).ToArray();
        var sentence = Assert.Single(new ReadingSyncIndex([text]).Align(segments, 0), a => a.IsSentence);
        Assert.Equal(8, sentence.MatchedWords);
        Assert.DoesNotContain(new ReadingSyncIndex(["Her hand. Made compass pointed to the river."])
            .Align(segments, 0, true), a => a.IsSentence);
        segments[1] = new() { Text = "hand made", StartMs = 300, EndMs = 600 };
        Assert.DoesNotContain(new ReadingSyncIndex([text]).Align(segments, 0), a => a.IsSentence);
    }

    [Fact]
    public void CommonTriplesExtendOnlyAnEstablishedExactRun()
    {
        const string common = "On the far side of the";
        const string unique = "orchard a lantern flickered between two yellow trees.";
        var index = new ReadingSyncIndex(Enumerable.Repeat(common, 10).Append(common + " " + unique));
        var segments = (common + " " + unique).Split(' ').Select((word, i) =>
            new TranscriptionSegment { Text = word, StartMs = i * 300, EndMs = (i + 1) * 300 }).ToArray();
        Assert.Empty(index.Align(segments[..6], 0));
        Assert.Equal(0, Assert.Single(index.Align(segments, 0), a => a.IsSentence).FirstWord);
        segments[2] = new() { Text = "near", StartMs = 600, EndMs = 900 };
        Assert.DoesNotContain(index.Align(segments, 0), a => a.IsSentence);
    }

    [Fact]
    public void DecoderPaddingCannotAuthorizeASeekPastTheExcerpt()
    {
        TranscriptionSegment[] words = [
            new() { Text = "end", StartMs = 23500, EndMs = 24040 },
            new() { Text = "extra", StartMs = 24040, EndMs = 24800 }
        ];
        Assert.Equal(24000, Assert.Single(ReadingSyncProcessor.WithinExcerpt(words, 24000)).EndMs);
        Assert.Empty(ReadingSyncProcessor.WithinExcerpt(words, 23500));
        Assert.Empty(ReadingSyncProcessor.WithinExcerpt(words, 23600));
    }

    [Fact]
    public void OnlyCompleteTimedSentencesGainTheirOwnStart()
    {
        const string text = "At noon the door closed. The light by the window had gone out. Nobody had seen it.";
        var index = new ReadingSyncIndex([text]);
        var words = ("door closed " + Passage + " Nobody had").Split(' ')
            .Select((word, i) => new TranscriptionSegment { Text = word, StartMs = 250 * i, EndMs = 250 * (i + 1) }).ToArray();
        var hits = index.Align(words, 10000);
        Assert.Equal(2, hits.Count);
        Assert.False(hits[0].IsSentence);
        var sentence = hits[1];
        Assert.True(sentence.IsSentence);
        Assert.Equal((5, 12, 10500L, 12500L), (sentence.FirstWord, sentence.LastWord, sentence.StartMs, sentence.EndMs));
        Assert.Equal(3203308822u, sentence.WordCheck);

        words[3] = new() { Text = "light", StartMs = 500, EndMs = 1000 };
        Assert.False(Assert.Single(index.Align(words, 10000)).IsSentence);
        Assert.False(Assert.Single(index.Align([new() { Text = text, EndMs = 5000 }], 0)).IsSentence);
        Assert.Empty(new ReadingSyncIndex([text, text]).Align(words, 0));
    }

    [Fact]
    public void UnmarkedRecordingUsesWordCountsForBulkSearchOnly()
    {
        var section = string.Join(' ', Enumerable.Repeat(Passage, 50));
        var index = new ReadingSyncIndex([section, section]);
        var windows = ReadingSyncProcessor.Plan(index, 7200000, []);
        Assert.Contains(new SyncWindow(3596000, 3), windows);
        var marked = ReadingSyncProcessor.Plan(index, 7200000, [new MediaProbeChapter(1, "002", 3570, null)]);
        Assert.Contains(new SyncWindow(3570000, 1), marked);
        Assert.DoesNotContain(marked, x => x.Priority == 3);
    }

    [Fact]
    public void PredictionNeedsTwoOrderedMatchesInOneRecordingAndSection()
    {
        var audio = Guid.NewGuid();
        var left = new ReadingSyncMatchDto(Guid.NewGuid(), audio, Guid.NewGuid(), new(3, 20, 28, 4000, 6400, 9, 42));
        var right = left with { Anchor = new(3, 100, 110, 28000, 30000, 11, 12) };
        Assert.Equal((audio, 16000L), ReadingSyncHint.Estimate([right, left], 60));
        Assert.Null(ReadingSyncHint.Estimate([left, right], 10));
        Assert.Null(ReadingSyncHint.Estimate([left, right], 120));
        Assert.Null(ReadingSyncHint.Estimate([left, right with { AudioId = Guid.NewGuid() }], 60));
        Assert.Null(ReadingSyncHint.Estimate([left, right with { Anchor = right.Anchor with { SpineIndex = 4 } }], 60));
        Assert.Null(ReadingSyncHint.Estimate([left, right with { Anchor = right.Anchor with { StartMs = 200 } }], 60));
    }

    [Fact]
    public void MemoryHeadroomAppliesOnlyOneReserve()
    {
        const long gib = 1024L * 1024 * 1024;
        Assert.Equal(3072, ReadingSyncSchedule.AvailableMb(30000, 32 * gib, 29 * gib));
        Assert.Equal(400, ReadingSyncSchedule.AvailableMb(400, 32 * gib, 29 * gib));
        Assert.Equal(0, ReadingSyncSchedule.AvailableMb(4000, gib, 2 * gib));
        Assert.Equal(2048, ReadingSyncSchedule.AvailableMb(2048, gib, 0));
    }

    [Fact]
    public void PlaybackTakesPriorityEvenInsideMaintenanceHours()
    {
        Assert.True(ReadingSyncSchedule.InWindow("23:00-03:00", new TimeOnly(1, 30)));
        Assert.False(ReadingSyncSchedule.InWindow("23:00-03:00", new TimeOnly(3, 0)));
        Assert.False(ReadingSyncSchedule.InWindow("invalid", new TimeOnly(1, 30)));
        Assert.True(ReadingSyncSchedule.CanRun(false, [], .2, 4096));
        Assert.True(ReadingSyncSchedule.CanRun(false, [true], .2, 4096));
        Assert.False(ReadingSyncSchedule.CanRun(false, [false], .2, 4096));
        Assert.False(ReadingSyncSchedule.CanRun(false, [true, true], .2, 4096));
        Assert.False(ReadingSyncSchedule.CanRun(false, [true], .8, 4096));
        Assert.False(ReadingSyncSchedule.CanRun(false, [], .9, 4096));
        Assert.False(ReadingSyncSchedule.CanRun(false, [], .1, 512));
        Assert.False(ReadingSyncSchedule.CanRun(true, [], .1, 4096));
    }

    [Fact]
    public async Task AdminChangesSurviveOtherSettingsAndOnlyClearWhenPausedAndIdle()
    {
        var folder = Directory.CreateTempSubdirectory("reading-sync-");
        try
        {
            var loader = new ConfigurationDirectoryLoader(folder.FullName);
            var settings = new AiSettings { ModelsDirectory = folder.FullName };
            loader.SaveAi(settings);
            var ai = new AiConfigurationService(settings, loader);
            var models = new ModelInventory(settings, NullLogger<ModelInventory>.Instance);
            var signals = new WorkSignal();
            var sync = new ReadingSyncService(null!, settings, models);
            Assert.False(sync.Ready);
            Assert.False(await sync.ChangeAsync("enable", ai.ChangeReadingSync, signals, default));
            Assert.False(await sync.ChangeAsync("clear", ai.ChangeReadingSync, signals, default));
            Assert.False(await sync.ChangeAsync("unknown", ai.ChangeReadingSync, signals, default));
            settings.AudioPackEnabled = true;
            models.SetState(AiModelRole.Audio, AiModelState.Ready);
            Assert.False(sync.Ready);
            Assert.True(await sync.ChangeAsync("enable", ai.ChangeReadingSync, signals, default));
            Assert.True(sync.MayCheck(false));
            Assert.True(sync.MayPredict(false));
            Assert.True(await sync.ChangeAsync("manual", ai.ChangeReadingSync, signals, default));
            Assert.False(sync.MayPredict(false));
            Assert.True(sync.MayCheck(false));
            Assert.False(loader.LoadAi<AiSettings>()!.ReadingSyncPredictionEnabled);
            Assert.True(await sync.ChangeAsync("predict", ai.ChangeReadingSync, signals, default));
            Assert.True(await sync.ChangeAsync("maintenance", ai.ChangeReadingSync, signals, default));
            Assert.False(sync.MayCheck(false));
            Assert.False(sync.MayPredict(false));
            Assert.True(sync.MayPredict(true));
            Assert.True(sync.MayCheck(true));
            Assert.True(sync.TryBegin());
            Assert.True(await sync.ChangeAsync("pause", ai.ChangeReadingSync, signals, default));
            Assert.False(sync.MayCheck(true));
            Assert.False(await sync.ChangeAsync("clear", ai.ChangeReadingSync, signals, default));
            sync.End();

            var general = new AiSettings { AudioPackEnabled = true, ModelsDirectory = folder.FullName };
            Assert.Empty(ai.Save(general));
            var afterRestart = loader.LoadAi<AiSettings>()!;
            Assert.True(afterRestart.ReadingSyncSpeechEnabled);
            Assert.True(afterRestart.ReadingSyncPaused);
            Assert.True(afterRestart.ReadingSyncMaintenanceOnly);
            Assert.True(await sync.ChangeAsync("resume", ai.ChangeReadingSync, signals, default));
            Assert.True(sync.MayCheck(true));
            Assert.True(await sync.ChangeAsync("disable", ai.ChangeReadingSync, signals, default));
            Assert.False(sync.MayCheck(true));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EitherArrivalOrderPersistsWindowsAndRejectsStaleWrites(bool audioFirst)
    {
        var path = Path.Combine(Path.GetTempPath(), $"sync-{Guid.NewGuid():N}.db");
        string? connectionString = null;
        try
        {
            using var database = new DatabaseConnection(path);
            database.InitializeSchema();
            using var db = database.CreateConnection();
            connectionString = db.ConnectionString;
            var store = new ReadingSyncRepository(database);
            var ct = CancellationToken.None;
            Guid Add(bool audio, string? qid)
            {
                var id = Guid.NewGuid();
                db.Execute("""
                    INSERT INTO works(id,media_type,work_kind,ownership,wikidata_qid) VALUES(@work,@kind,'standalone','Owned',@qid);
                    INSERT INTO editions(id,work_id) VALUES(@edition,@work);
                    INSERT INTO media_assets(id,edition_id,content_hash,file_path_root) VALUES(@id,@edition,@hash,@file);
                    INSERT INTO canonical_values(entity_id,key,value,last_scored_at) VALUES(@id,'title',@title,datetime('now'));
                    """, new
                {
                    work = Guid.NewGuid(),
                    edition = Guid.NewGuid(),
                    id,
                    qid,
                    hash = Guid.NewGuid().ToString("N"),
                    kind = audio ? "Audiobooks" : "Books",
                    file = audio ? "sample.m4b" : "sample.epub",
                    title = audio ? "Test: A Novella" : "Test"
                });
                return id;
            }
            var first = Add(audioFirst, "Q123");
            await store.ReconcileAsync(ct);
            Assert.Null(store.Next(true, true));
            var second = Add(!audioFirst, null);
            var recording = audioFirst ? first : second;
            db.Execute("""
                INSERT INTO canonical_values(entity_id,key,value,last_scored_at)
                  SELECT entity_id,@key,value,last_scored_at FROM canonical_values WHERE entity_id=@recording AND key='title';
                UPDATE canonical_values SET value='Chapter 30' WHERE entity_id=@recording AND key='title';
                """, new { recording, key = audioFirst ? "book_title" : "album" });
            await store.ReconcileAsync(ct);
            var seed = Assert.IsType<SyncTask>(store.Next(false, false));
            var profile = Guid.NewGuid();
            void Visit(Guid asset, string at) => db.Execute("""
                INSERT INTO user_states(user_id,asset_id,content_hash,last_accessed)
                SELECT @profile,id,content_hash,@at FROM media_assets WHERE id=@asset
                """, new { profile, asset, at });
            Visit(recording, "2026-01-01T12:00:00Z");
            Assert.Equal(recording, store.LatestNarration(profile, seed.BookId));
            Assert.Null(store.LatestNarration(Guid.NewGuid(), seed.BookId));
            Visit(seed.BookId, "2026-01-01T12:01:00Z");
            Assert.Null(store.LatestNarration(profile, seed.BookId));
            Assert.True(await store.RequestAsync(seed.BookId, seed.AudioId, 3000, ct));
            Assert.True(await store.RequestAsync(seed.BookId, seed.AudioId, 90000, ct));
            Assert.Equal(0, store.Next(true, false)!.DurationMs);
            await store.SeedAsync(seed, 60000, [new(0, 1), new(32000, 3)], ct);
            Assert.True(store.Pending(seed.BookId, seed.AudioId, 3000));
            Assert.False(store.Pending(seed.BookId, seed.AudioId, 90000));
            Assert.Null(store.Next(false, true));
            await store.ReconcileAsync(ct);
            var task = Assert.IsType<SyncTask>(store.Next(true, false));
            await store.FinishAsync(task, "[{}]", ct);
            var reopened = new ReadingSyncRepository(database);
            Assert.Single(reopened.Results(task.BookId, task.AudioId));
            Assert.Equal(task.Pair, Assert.Single(reopened.PairsFor(task.BookId)));
            Assert.Equal(task.Pair, Assert.Single(reopened.PairsFor(task.AudioId)));
            var sync = new ReadingSyncService(reopened, null!, null!);
            var visible = new Dictionary<Guid, Guid> { [task.BookId] = Guid.NewGuid() };
            Assert.Empty(sync.Matches(task.BookId, visible));
            visible[task.AudioId] = Guid.NewGuid();
            Assert.Equal(visible[task.AudioId], Assert.Single(sync.Matches(task.BookId, visible)).AudioWorkId);
            visible.Remove(task.BookId);
            Assert.Empty(sync.Matches(task.AudioId, visible));
            Assert.Null(reopened.Next(true, false));
            Assert.True(await reopened.RequestAsync(task.BookId, task.AudioId, 32000, ct));
            Assert.Equal(0, reopened.Next(true, false)!.Priority);
            // The on-demand sample is distinct from the opening and bulk samples.
            Assert.Equal((1, 0, 3, 1, 1, 1, 0), reopened.Progress());
            var paused = new ReadingSyncService(reopened, new AiSettings { ReadingSyncPaused = true }, null!);
            Assert.Equal("paused", paused.Status("01:00-05:00", default, true).State);
            Assert.True(await paused.ChangeAsync("clear", _ => throw new InvalidOperationException(), new WorkSignal(), ct));
            Assert.Equal((1, 1, 0, 0, 0, 0, 0), reopened.Progress());
            Assert.Empty(reopened.Results(task.BookId, task.AudioId));
            await reopened.SeedAsync(reopened.Next(false, true)!, 60000, [new(0, 1)], ct);
            await reopened.FinishAsync(task, "[{}]", ct);
            Assert.Single(reopened.Results(task.BookId, task.AudioId));
            var settings = new AiSettings { AudioPackEnabled = true, ReadingSyncSpeechEnabled = true };
            var inventory = new ModelInventory(settings, NullLogger<ModelInventory>.Instance);
            inventory.SetState(AiModelRole.Audio, AiModelState.Ready);
            var predictive = new ReadingSyncService(reopened, settings, inventory);
            var signals = new WorkSignal();
            var hint = new ReadingSyncHint(profile, 12000, null, null);
            var access = new HashSet<Guid> { task.AudioId };
            Task<bool> Predict() => predictive.PredictAsync(task.AudioId, hint, access, true, signals, ct);
            Assert.False(await Predict());
            access.Add(task.BookId);
            using (var canceled = new CancellationTokenSource())
            {
                var pending = predictive.PredictAsync(task.AudioId, hint, access, true, signals, canceled.Token);
                Assert.NotNull(predictive.WaitingPrediction);
                Assert.False(await Predict());
                canceled.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
                Assert.Null(predictive.WaitingPrediction);
                Assert.Null(reopened.Next(true, true));
            }
            var request = Predict();
            var next = Assert.IsType<ReadingSyncService.Prediction>(predictive.WaitingPrediction);
            var excerpt = Assert.IsType<SyncTask>(reopened.Prediction(next.Pair, next.Position));
            Assert.False(reopened.Pending(task.BookId, task.AudioId, next.Position));
            Assert.True(await reopened.RequestAsync(task.BookId, task.AudioId, next.Position, ct));
            await reopened.SavePredictionAsync(excerpt, "[]", ct);
            predictive.EndPrediction(next, Environment.TickCount64, true);
            Assert.True(await request);
            Assert.Null(reopened.Prediction(next.Pair, next.Position));
            Assert.Null(reopened.Next(true, true));
            hint = hint with { PositionMs = 42000 };
            using (var moved = new CancellationTokenSource())
            {
                var delayed = predictive.PredictAsync(task.AudioId, hint, access, true, signals, moved.Token);
                Assert.False(delayed.IsCompleted);
                Assert.Null(predictive.WaitingPrediction);
                Assert.False(await Predict());
                moved.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => delayed);
            }
            var settled = Predict();
            Assert.False(settled.IsCompleted);
            Assert.Null(predictive.WaitingPrediction);
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                while (predictive.WaitingPrediction == null)
                {
                    await Task.Delay(25, deadline.Token);
                }
            }
            var released = Assert.IsType<ReadingSyncService.Prediction>(predictive.WaitingPrediction);
            Assert.Equal(42000, released.Position);
            predictive.EndPrediction(released, Environment.TickCount64, true);
            Assert.True(await settled);

            var cached = Assert.IsType<SyncTask>(reopened.Prediction(task.Pair, 24000));
            var sentence = new ReadingSyncAnchorDto(0, 1, 6, 30000, 33000, 6, 42) { IsSentence = true };
            var passage = sentence with { IsSentence = false, StartMs = 24000, EndMs = 40000 };
            await reopened.SavePredictionAsync(cached, System.Text.Json.JsonSerializer.Serialize(new[] { sentence, passage }), ct);
            Assert.Null(predictive.Candidate(task.Pair, 23000, 31000));
            Assert.NotNull(predictive.Candidate(task.Pair, 23000, null));
            Assert.NotNull(predictive.Candidate(task.Pair, 28000, 36000));
            Assert.NotNull(predictive.Candidate(task.Pair, 22000, 33000));
            Assert.Empty(reopened.Nearby(task.Pair with { Revision = "old" }, 31000));

            // A different hint start would ordinarily admit another clip. The
            // verified sentence at the projected point avoids that work.
            hint = hint with { PositionMs = 23000 };
            Assert.False(await Predict());
            Assert.Null(predictive.WaitingPrediction);
            var idle = new ReadingSyncService(reopened, settings, inventory);
            idle.Visits.Visit(task.Pair, 29000, 0);
            idle.Visits.Visit(task.Pair, 30000, 40000);
            Assert.Null(idle.IdleCheck(99000));
            var gap = Assert.IsType<SyncTask>(idle.IdleCheck(100000));
            Assert.Equal(26000, gap.StartMs);
            Assert.Null(reopened.Next(true, true));
            Assert.Null(idle.IdleCheck(200000));
            idle.Visits.Visit(task.Pair, 29000, 210000);
            idle.Visits.Visit(task.Pair, 29000, 250000);
            settings.ReadingSyncPredictionEnabled = false;
            Assert.Null(idle.IdleCheck(320000));
            settings.ReadingSyncPredictionEnabled = true;
            db.Execute("UPDATE media_assets SET content_hash='replacement' WHERE id=@first", new { first });
            Assert.Empty(reopened.Results(task.BookId, task.AudioId));
            await reopened.ReconcileAsync(ct);
            await reopened.SeedAsync(reopened.Next(false, true)!, 60000, [new(0, 1)], ct);
            await reopened.FinishAsync(task, "[{}]", ct);
            Assert.Empty(reopened.Results(task.BookId, task.AudioId));
            await reopened.SavePredictionAsync(excerpt, "[{}]", ct);
            Assert.Empty(reopened.Results(task.BookId, task.AudioId));
            var identified = Add(false, "Q123");
            await reopened.ReconcileAsync(ct);
            if (audioFirst)
            {
                // One exact work identity takes precedence over a title-only candidate.
                Assert.Equal(identified, reopened.Next(true, true)!.BookId);
                Add(false, "Q123");
                await reopened.ReconcileAsync(ct);
            }
            Assert.Null(reopened.Next(true, true));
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
