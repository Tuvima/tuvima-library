using System.Text.Json;
using Dapper;
using MediaEngine.AI.Whisper;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Playback;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Tests;

public sealed class AudiobookHeadingTests
{
    [Fact]
    public void OnlyExplicitOpeningHeadingsCanReplaceAnAbsentNavigationLabel()
    {
        Assert.Equal("Chapter Two: Rivers", ReadingSyncProcessor.StructuredHeading(
            "<html><body><section><h1>Chapter Two: <span>Rivers</span></h1><p>Opening.</p></section></body></html>"));
        Assert.Equal("Chapter 27", ReadingSyncProcessor.StructuredHeading(
            "<html><head><title>Chapter 27, A Title</title></head><body><p>Opening.</p></body></html>"));
        Assert.Null(ReadingSyncProcessor.StructuredHeading("<html><body><h1>First</h1><h1>Second</h1></body></html>"));
        Assert.Null(ReadingSyncProcessor.StructuredHeading("<html><body><p>Story</p><h1>Later</h1></body></html>"));
        Assert.Null(ReadingSyncProcessor.StructuredHeading("<html><body><h1>Malformed"));
    }

    [Fact]
    public void MatchRequiresAnUnambiguousOpeningInThisMarker()
    {
        var labels = new Dictionary<int, string> { [1] = "The Lake" };
        var hit = new ReadingSyncAnchorDto(1, 4, 14, 63000, 69000, 11, 0);
        string? Label(params ReadingSyncAnchorDto[] hits) =>
            ReadingSyncProcessor.MatchedHeading(hits, labels, 60000, 96000);
        Assert.Equal("The Lake", Label(hit));
        Assert.Null(Label(hit with { FirstWord = 300, LastWord = 310 }));
        Assert.Null(Label(hit with { StartMs = 85000, EndMs = 92000 }));
        Assert.Null(Label(hit, hit with { SpineIndex = 2 }));
        Assert.Null(Label(hit with { StartMs = 59000 }));
        Assert.Null(Label(hit with { EndMs = 97000 }));
        Assert.Null(Label(hit with { MatchedWords = 4 }));
        Assert.True(ReadingSyncProcessor.GenericTitle("Track 01"));
        Assert.False(ReadingSyncProcessor.GenericTitle("Chapter 3: The River"));
    }

    [Theory]
    [InlineData("Chapter", "Twelve", 480, "Chapter Twelve")]
    [InlineData("Chapter", "Twelve", 0, null)]
    [InlineData("Opening", "Credits.", 600, "Opening Credits")]
    [InlineData("The", "garden", 600, null)]
    [InlineData("Chapter", "ahead", 600, null)]
    public void SpokenNamesNeedExplicitWordsAndAPause(string first, string second, int gap, string? expected)
    {
        var segments = new TranscriptionSegment[]
        {
            new() { Text = first, StartMs = 500, EndMs = 820 },
            new() { Text = second, StartMs = 880, EndMs = 1250 },
            new() { Text = "Later", StartMs = 1250 + gap, EndMs = 2000 + gap },
        };
        Assert.Equal(expected, ReadingSyncProcessor.SpokenHeading(segments));
    }

    [Fact]
    public async Task DisplayLabelsFollowRecordingRevisionPairVisibilityAndManualOverrides()
    {
        var path = Path.Combine(Path.GetTempPath(), $"headings-{Guid.NewGuid():N}.db");
        try
        {
            using var database = new DatabaseConnection(path);
            database.InitializeSchema();
            using var db = database.CreateConnection();
            var store = new ReadingSyncRepository(database);
            var service = new ReadingSyncService(store, null!, null!);
            var audio = Guid.NewGuid();
            var book = Guid.NewGuid();
            var work = Guid.NewGuid();
            var ct = CancellationToken.None;
            db.Execute("""
                INSERT INTO works(id,media_type) VALUES(@work,'Audiobooks'),(@novel,'Books');
                INSERT INTO editions(id,work_id) VALUES(@edition,@work),(@epub,@novel);
                INSERT INTO media_assets(id,edition_id,content_hash,file_path_root)
                    VALUES(@audio,@edition,'A','track.m4b'),(@book,@epub,'B','book.epub');
                """, new { audio, book, work, novel = Guid.NewGuid(), edition = Guid.NewGuid(), epub = Guid.NewGuid() });
            var solo = store.NextHeading(ct)!;
            Assert.Equal(audio, solo.Audio);
            await store.ReserveHeadingAsync(solo, ct);
            var json = JsonSerializer.Serialize(new[] { new ReadingChapterLabelDto(audio, 0, 0, "Prologue") });
            await store.FinishHeadingAsync(solo, -1, json, ct);
            Assert.Null(store.NextHeading(ct));
            Assert.Single(service.ChapterLabels(audio, new HashSet<Guid> { audio }));

            db.Execute("INSERT INTO reading_sync_pairs(book_id,audio_id,revision,duration_ms) VALUES(@book,@audio,'2:B:A',120000)", new { book, audio });
            Assert.Empty(store.HeadingRows(audio));
            var paired = store.NextHeading(ct)!;
            await store.ReserveHeadingAsync(paired, ct);
            await store.FinishHeadingAsync(paired, -1, json, ct);
            Assert.Empty(service.ChapterLabels(audio, new HashSet<Guid> { audio }));
            var visible = new HashSet<Guid> { audio, book };
            Assert.Single(service.ChapterLabels(audio, visible));
            db.Execute("""
                INSERT INTO audiobook_chapter_title_overrides(work_id,asset_id,chapter_index,title,title_source,updated_at)
                VALUES(@work,@audio,0,'My heading','Override',datetime('now'))
                """, new { work, audio });
            Assert.Empty(service.ChapterLabels(audio, visible));
            db.Execute("UPDATE media_assets SET content_hash='C' WHERE id=@book", new { book });
            Assert.Empty(store.HeadingRows(audio));
            Assert.Null(store.NextHeading(ct)!.Book);
            await store.ClearAsync(ct);
            Assert.Equal(1, db.ExecuteScalar<int>("SELECT count(*) FROM audiobook_chapter_title_overrides"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
