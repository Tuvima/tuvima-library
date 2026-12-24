using Dapper;
using MediaEngine.Application.Music;
using MediaEngine.Storage.Music;

namespace MediaEngine.Application.Tests.Music;

/// <summary>The background fingerprinting (spec music-similar-songs-and-radio WP2, D3): a few songs at a time, only Ready songs, never twice, never during playback.</summary>
public sealed class SongAnalysisTests
{
    [Fact]
    public async Task ABatch_FingerprintsOnlyAsManySongsAsAsked_AndProgressCountsThem()
    {
        using var world = new MusicWorld();
        for (var i = 0; i < 5; i++)
        {
            world.AddSong($"Song {i}", artists: ["Band"], genres: ["rock"]);
        }

        Assert.Equal(new SongAnalysisProgress(5, 0, false), await world.Analysis.GetProgressAsync(default));

        Assert.Equal(2, await world.Analysis.RunBatchAsync(2, default));
        var halfway = await world.Analysis.GetProgressAsync(default);
        Assert.Equal(2, halfway.Analysed);
        Assert.False(halfway.IsComplete);

        await world.AnalyseEverythingAsync();

        var done = await world.Analysis.GetProgressAsync(default);
        Assert.Equal(5, done.Analysed);
        Assert.True(done.IsComplete);
        Assert.Equal(0, await world.Analysis.RunBatchAsync(10, default));
    }

    [Fact]
    public async Task ASongThatIsNotReady_OrIsNotMusic_IsNeverFingerprinted()
    {
        using var world = new MusicWorld();
        var ready = world.AddSong("Ready", genres: ["rock"]);
        world.AddSong("Waiting for artwork", genres: ["rock"], ready: false);
        var movie = world.AddSong("Not music", genres: ["rock"]);
        using (var connection = world.Database.CreateConnection())
        {
            connection.Execute("UPDATE works SET media_type = 'Movies' WHERE id = @movie;", new { movie });
        }

        Assert.Equal(1, (await world.Analysis.GetProgressAsync(default)).TotalSongs);
        await world.AnalyseEverythingAsync();

        Assert.Equal([ready], (await world.Index.GetAllAsync(default)).Select(print => print.WorkId).ToArray());
    }

    [Fact]
    public async Task AFingerprint_HoldsTheSongsTags_ReadFromItsOwnValuesThenItsAlbums()
    {
        using var world = new MusicWorld();
        var album = world.AddAlbum("Discovery");
        using (var connection = world.Database.CreateConnection())
        {
            connection.Execute(
                "INSERT INTO canonical_value_arrays(entity_id, key, ordinal, value) VALUES (@album, 'genre', 0, 'Electronic');",
                new { album });
        }

        var song = world.AddSong("One More Time", artists: ["Daft Punk feat. Romanthony"], moods: ["Happy"], year: 2000, album: album);

        await world.AnalyseEverythingAsync();

        var print = (await world.Index.FindAsync(song, default))!.Fingerprint;
        Assert.Equal(["Electronic"], print.Tags.Genres);
        Assert.Equal(["Happy"], print.Tags.Moods);
        Assert.Equal(["Daft Punk", "Romanthony"], print.Tags.Artists);
        Assert.Equal("Discovery", print.Tags.Album);
        Assert.Equal(2000, print.Tags.Year);
        Assert.Null(print.Sound);
    }

    [Fact]
    public async Task ChangedAudioIsReanalysedAndMissingVectorsRetryAfterOneDay()
    {
        var analyser = new FakeSoundAnalyser();
        using var world = new MusicWorld(analyser);
        var song = world.AddSong("Different audio");
        var asset = world.AssetOf(song);
        Assert.Equal(1, await world.Analysis.RunBatchAsync(1, default));
        Assert.Equal(0, await world.Analysis.RunBatchAsync(1, default));
        world.Clock.Advance(TimeSpan.FromHours(25));
        analyser.Vectors[asset] = [1, 2];
        Assert.Equal(1, await world.Analysis.RunBatchAsync(1, default));
        Assert.Equal(0, await world.Analysis.RunBatchAsync(1, default));
        using (var connection = world.Database.CreateConnection())
        {
            connection.Execute("UPDATE media_assets SET content_hash = 'replacement' WHERE id = @asset;", new { asset });
        }

        analyser.Vectors[asset] = [2, 1];
        Assert.Equal(1, await world.Analysis.RunBatchAsync(1, default));
        var replacement = await world.Index.FindAsync(song, default);
        Assert.Equal([2f, 1f], replacement!.Fingerprint.Sound!);
    }

    [Fact]
    public async Task WithASoundAnalyser_EachFingerprintAlsoHoldsTheSoundVector_AndWithoutOneItDoesNot()
    {
        var analyser = new FakeSoundAnalyser();
        using var world = new MusicWorld(analyser);
        var song = world.AddSong("Loud", genres: ["rock"]);
        analyser.Vectors[world.AssetOf(song)] = [1, 2, 3];

        await world.AnalyseEverythingAsync();

        var print = (await world.Index.FindAsync(song, default))!.Fingerprint;
        Assert.Equal([1f, 2f, 3f], print.Sound!);
        Assert.Equal("fake", print.SoundAnalyser);
        Assert.True((await world.Analysis.GetProgressAsync(default)).SoundAnalysisAvailable);
    }

    [Fact]
    public async Task Rebuilding_ForgetsEveryFingerprint_SoTheJobMakesThemAgain()
    {
        using var world = new MusicWorld();
        world.AddSong("A", genres: ["rock"]);
        world.AddSong("B", genres: ["rock"]);
        await world.AnalyseEverythingAsync();
        Assert.Equal(2, (await world.Index.GetAllAsync(default)).Count);

        Assert.Equal(2, await world.Analysis.RebuildAsync(default));

        Assert.Empty(await world.Index.GetAllAsync(default));
        Assert.Equal(0, (await world.Analysis.GetProgressAsync(default)).Analysed);
        await world.AnalyseEverythingAsync();
        Assert.Equal(2, (await world.Index.GetAllAsync(default)).Count);
    }

    [Fact]
    public async Task AFingerprintFromAnOlderRecipe_IsMadeAgain()
    {
        using var world = new MusicWorld();
        var song = world.AddSong("A", genres: ["rock"]);
        await world.AnalyseEverythingAsync();
        using (var connection = world.Database.CreateConnection())
        {
            connection.Execute("UPDATE song_fingerprints SET fingerprint_version = 0;");
        }

        Assert.Equal(0, (await world.Analysis.GetProgressAsync(default)).Analysed);
        Assert.Equal(1, await world.Analysis.RunBatchAsync(10, default));
        Assert.Equal(1, (await world.Analysis.GetProgressAsync(default)).Analysed);
        Assert.NotNull(await world.Index.FindAsync(song, default));
    }

    [Fact]
    public async Task DeletingASong_RemovesItsFingerprint()
    {
        using var world = new MusicWorld();
        var song = world.AddSong("A", genres: ["rock"]);
        await world.AnalyseEverythingAsync();

        using (var connection = world.Database.CreateConnection())
        {
            connection.Execute("DELETE FROM works WHERE id = @song;", new { song });
        }

        Assert.Empty(await world.Index.GetAllAsync(default));
    }

    [Fact]
    public async Task SomeoneListening_IsSeenFromAFreshPlayingHeartbeat_OnlyWhilePlaying()
    {
        using var world = new MusicWorld();
        var profile = world.AddProfile();
        var window = TimeSpan.FromSeconds(90);
        Assert.False(await world.Fingerprints.IsAnyoneListeningAsync(MusicWorld.Start, window));

        using (var connection = world.Database.CreateConnection())
        {
            connection.Execute(
                "INSERT INTO player_sessions(profile_id, session_id, device_id, client, playback_state, last_heartbeat_at) VALUES (@profile, @session, 'd', 'web', 'playing', @at);",
                new { profile, session = Guid.NewGuid(), at = MusicWorld.Start.AddSeconds(-30).UtcDateTime.ToString("O") });
        }

        Assert.True(await world.Fingerprints.IsAnyoneListeningAsync(MusicWorld.Start, window));
        Assert.False(await world.Fingerprints.IsAnyoneListeningAsync(MusicWorld.Start.AddMinutes(5), window));
        using (var connection = world.Database.CreateConnection())
        {
            connection.Execute("UPDATE player_sessions SET playback_state = 'paused';");
        }

        Assert.False(await world.Fingerprints.IsAnyoneListeningAsync(MusicWorld.Start, window));
    }
}
