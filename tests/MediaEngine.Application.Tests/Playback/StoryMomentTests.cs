using Dapper;
using MediaEngine.AI.Whisper;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Playback;
using MediaEngine.Storage;
using MediaEngine.Storage.Display;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Tests;

public sealed class StoryMomentTests
{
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
            var service = new StoryMomentReader(repo, new ReadingSyncRepository(database), null!);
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
