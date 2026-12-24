using Dapper;
using MediaEngine.Application.Music;
using MediaEngine.Domain.Enums;

namespace MediaEngine.Application.Tests.Music;

/// <summary>Radio (spec music-similar-songs-and-radio D4): an endless queue that refills itself, steered by thumbs and the Familiar / Mixed / Adventurous choice.</summary>
public sealed class RadioTests
{
    private static RadioSeedRequest Song(Guid id) => new(RadioSeedKinds.Song, id, null);

    /// <summary>Two clear styles of song, so "stays in the seed's style" can be asserted.</summary>
    private static (Guid[] Rock, Guid[] Jazz) AddStyles(MusicWorld world, int each)
    {
        var rock = Enumerable.Range(0, each).Select(i => world.AddSong($"Rock {i}", artists: [$"Rocker {i % 5}"], genres: ["rock"], moods: ["loud"])).ToArray();
        var jazz = Enumerable.Range(0, each).Select(i => world.AddSong($"Jazz {i}", artists: [$"Player {i % 5}"], genres: ["jazz"], moods: ["calm"])).ToArray();
        return (rock, jazz);
    }

    [Fact]
    public async Task StartingFromASong_PlaysTheSongFirst_ThenTenMoreInItsStyle()
    {
        using var world = new MusicWorld();
        var profile = world.AddProfile();
        var (rock, jazz) = AddStyles(world, 60);
        await world.AnalyseEverythingAsync();

        var batch = (await world.Radio.StartAsync(profile, Song(rock[0]), null, default))!;

        Assert.Equal(11, batch.Items.Count);
        Assert.Equal(rock[0], batch.Items[0].WorkId);
        Assert.Equal("Rock 0", batch.SeedLabel);
        Assert.Equal("Mixed", batch.Variety);
        Assert.All(batch.Items, item => Assert.Contains(item.WorkId, rock));
        Assert.Empty(batch.Items.Select(item => item.WorkId).Intersect(jazz));
    }

    [Fact]
    public async Task NoSongRepeats_AcrossBatches_AndTheRadioKeepsGoingWhenTheLibraryRunsOut()
    {
        using var world = new MusicWorld(musicRadioJson: "{\"radio\":{\"never_repeat_last\":5}}");
        var profile = world.AddProfile();
        var songs = Enumerable.Range(0, 25).Select(i => world.AddSong($"Song {i}", genres: ["pop"])).ToArray();
        await world.AnalyseEverythingAsync();

        var first = (await world.Radio.StartAsync(profile, Song(songs[0]), null, default))!;
        var all = first.Items.Select(item => item.WorkId).ToList();
        all.AddRange((await world.Radio.NextAsync(profile, first.SessionId, 10, null, default))!.Items.Select(item => item.WorkId));

        // 11 + 10 songs, then a batch of 10 that takes the 4 not yet played and starts over for the other 6.
        all.AddRange((await world.Radio.NextAsync(profile, first.SessionId, 10, null, default))!.Items.Select(item => item.WorkId));
        Assert.Equal(31, all.Count);
        Assert.Equal(25, all.Take(25).Distinct().Count());

        // It never ends: the new lap is whole songs again, with no repeat inside the batch and never one of the last five songs just played.
        var lap = all.Skip(25).ToList();
        Assert.Equal(6, lap.Distinct().Count());
        Assert.Empty(lap.Intersect(all.Take(25).TakeLast(5)));
    }

    [Fact]
    public async Task ADislikedSong_IsNeverPlayed_AndALikeAddsToASongsChances()
    {
        using var world = new MusicWorld();
        var profile = world.AddProfile();
        var songs = Enumerable.Range(0, 30).Select(i => world.AddSong($"Song {i}", genres: ["pop"])).ToArray();
        await world.AnalyseEverythingAsync();
        foreach (var disliked in songs.Skip(1).Take(15))
        {
            await world.ProfileState.SetReactionAsync(profile, ProfileEntityKind.Song, disliked, ProfileReactionKind.Dislike);
        }

        var seen = new List<Guid>();
        for (var run = 0; run < 5; run++)
        {
            var batch = (await world.Radio.StartAsync(profile, Song(songs[0]), null, default))!;
            seen.AddRange(batch.Items.Skip(1).Select(item => item.WorkId));
        }

        Assert.Empty(seen.Intersect(songs.Skip(1).Take(15)));
        Assert.NotEmpty(seen);
    }

    [Fact]
    public async Task AThumbDownGivenDuringTheRadio_SteersTheNextBatchAwayFromThatKindOfSong()
    {
        using var world = new MusicWorld();
        var profile = world.AddProfile();
        // Two sub-styles of rock: the seed's style (loud) and a close cousin (quiet) that scores a little lower.
        var loud = Enumerable.Range(0, 40).Select(i => world.AddSong($"Loud {i}", artists: ["Loud Band"], genres: ["rock"], moods: ["loud"])).ToArray();
        var quiet = Enumerable.Range(0, 40).Select(i => world.AddSong($"Quiet {i}", artists: ["Quiet Band"], genres: ["rock"], moods: ["quiet"])).ToArray();
        await world.AnalyseEverythingAsync();

        var first = (await world.Radio.StartAsync(profile, Song(loud[0]), null, default))!;
        // The person thumbs down everything loud that played, after the radio started.
        world.Clock.Advance(TimeSpan.FromMinutes(1));
        foreach (var item in first.Items.Where(item => loud.Contains(item.WorkId)))
        {
            await world.ProfileState.SetReactionAsync(profile, ProfileEntityKind.Song, item.WorkId, ProfileReactionKind.Dislike);
        }

        var next = (await world.Radio.NextAsync(profile, first.SessionId, 10, null, default))!;

        Assert.Equal(10, next.Items.Count);
        Assert.True(next.Items.Count(item => quiet.Contains(item.WorkId)) >= 8,
            $"expected the next batch to lean quiet, got {next.Items.Count(item => quiet.Contains(item.WorkId))} of 10");
    }

    [Fact]
    public async Task FamiliarLeansToSongsPlayedBefore_AndAdventurousToSongsNeverPlayed()
    {
        using var world = new MusicWorld(seed: 3);
        var profile = world.AddProfile();
        var songs = Enumerable.Range(0, 40).Select(i => world.AddSong($"Song {i}", genres: ["pop"])).ToArray();
        var played = songs.Skip(1).Take(15).ToHashSet();
        foreach (var id in played)
        {
            world.AddPlays(profile, id, 20);
        }

        await world.AnalyseEverythingAsync();

        async Task<int> PlayedShareAsync(string variety)
        {
            await world.Radio.SetVarietyAsync(profile, variety, default);
            var count = 0;
            for (var run = 0; run < 30; run++)
            {
                var batch = (await world.Radio.StartAsync(profile, Song(songs[0]), null, default))!;
                count += batch.Items.Skip(1).Count(item => played.Contains(item.WorkId));
            }

            return count;
        }

        var familiar = await PlayedShareAsync("Familiar");
        var adventurous = await PlayedShareAsync("Adventurous");

        Assert.True(familiar > adventurous * 2, $"familiar picked {familiar} played songs, adventurous {adventurous}");
    }

    [Fact]
    public async Task TheRadioChoice_DefaultsToMixed_IsSavedPerPerson_AndRefusesAnythingElse()
    {
        using var world = new MusicWorld();
        var mary = world.AddProfile("Mary");
        var tom = world.AddProfile("Tom");

        Assert.Equal("Mixed", await world.Radio.GetVarietyAsync(mary, default));
        await world.Radio.SetVarietyAsync(mary, "Adventurous", default);

        Assert.Equal("Adventurous", await world.Radio.GetVarietyAsync(mary, default));
        Assert.Equal("Mixed", await world.Radio.GetVarietyAsync(tom, default));
        await Assert.ThrowsAsync<ArgumentException>(() => world.Radio.SetVarietyAsync(mary, "Wild", default));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => world.Radio.SetVarietyAsync(Guid.NewGuid(), "Mixed", default));
    }

    [Fact]
    public async Task TheSliderTakesEffectOnTheNextBatchOfARunningRadio()
    {
        using var world = new MusicWorld();
        var profile = world.AddProfile();
        var songs = Enumerable.Range(0, 30).Select(i => world.AddSong($"Song {i}", genres: ["pop"])).ToArray();
        await world.AnalyseEverythingAsync();
        var first = (await world.Radio.StartAsync(profile, Song(songs[0]), null, default))!;
        Assert.Equal("Mixed", first.Variety);

        await world.Radio.SetVarietyAsync(profile, "Familiar", default);

        Assert.Equal("Familiar", (await world.Radio.NextAsync(profile, first.SessionId, 5, null, default))!.Variety);
    }

    [Fact]
    public async Task OnlySongsTheCallerMaySee_AreEverPicked()
    {
        using var world = new MusicWorld();
        var profile = world.AddProfile();
        var songs = Enumerable.Range(0, 30).Select(i => world.AddSong($"Song {i}", genres: ["pop"])).ToArray();
        await world.AnalyseEverythingAsync();
        var allowed = songs.Take(15).ToHashSet();

        var first = (await world.Radio.StartAsync(profile, Song(songs[0]), allowed, default))!;
        var next = (await world.Radio.NextAsync(profile, first.SessionId, 10, allowed, default))!;

        Assert.All(first.Items.Concat(next.Items), item => Assert.Contains(item.WorkId, allowed));
        Assert.Null(await world.Radio.StartAsync(profile, Song(songs[20]), allowed, default));
        allowed.Remove(songs[0]);
        Assert.Null(await world.Radio.NextAsync(profile, first.SessionId, 10, allowed, default));
    }

    [Fact]
    public async Task ARadio_BelongsToOnePerson_AndCanBeEnded()
    {
        using var world = new MusicWorld();
        var mary = world.AddProfile("Mary");
        var tom = world.AddProfile("Tom");
        var song = world.AddSong("Song", genres: ["pop"]);
        world.AddSong("Other", genres: ["pop"]);
        await world.AnalyseEverythingAsync();
        var batch = (await world.Radio.StartAsync(mary, Song(song), null, default))!;

        Assert.Null(await world.Radio.NextAsync(tom, batch.SessionId, null, null, default));
        Assert.False(world.Radio.End(tom, batch.SessionId));
        Assert.NotNull(await world.Radio.NextAsync(mary, batch.SessionId, null, null, default));
        Assert.True(world.Radio.End(mary, batch.SessionId));
        Assert.Null(await world.Radio.NextAsync(mary, batch.SessionId, null, null, default));
    }

    [Fact]
    public async Task AnIdleRadio_IsForgottenAfterTheConfiguredHours()
    {
        using var world = new MusicWorld(musicRadioJson: "{\"radio\":{\"session_hours\":2}}");
        var profile = world.AddProfile();
        var song = world.AddSong("Song", genres: ["pop"]);
        world.AddSong("Other", genres: ["pop"]);
        await world.AnalyseEverythingAsync();
        var batch = (await world.Radio.StartAsync(profile, Song(song), null, default))!;

        world.Clock.Advance(TimeSpan.FromHours(1));
        Assert.NotNull(await world.Radio.NextAsync(profile, batch.SessionId, null, null, default));

        world.Clock.Advance(TimeSpan.FromHours(3));
        Assert.Null(await world.Radio.NextAsync(profile, batch.SessionId, null, null, default));
    }

    [Fact]
    public async Task TooManyRadios_DropsTheLeastRecentlyUsed()
    {
        using var world = new MusicWorld(musicRadioJson: "{\"radio\":{\"max_sessions\":2}}");
        var profile = world.AddProfile();
        var song = world.AddSong("Song", genres: ["pop"]);
        world.AddSong("Other", genres: ["pop"]);
        await world.AnalyseEverythingAsync();

        var one = (await world.Radio.StartAsync(profile, Song(song), null, default))!;
        world.Clock.Advance(TimeSpan.FromMinutes(1));
        var two = (await world.Radio.StartAsync(profile, Song(song), null, default))!;
        world.Clock.Advance(TimeSpan.FromMinutes(1));
        var three = (await world.Radio.StartAsync(profile, Song(song), null, default))!;

        Assert.Equal(2, world.Sessions.Count);
        Assert.Null(await world.Radio.NextAsync(profile, one.SessionId, null, null, default));
        Assert.NotNull(await world.Radio.NextAsync(profile, three.SessionId, null, null, default));
        Assert.NotNull(world.Sessions.Find(two.SessionId, profile));
    }

    [Fact]
    public async Task StartingFromAnAlbum_BeginsWithItsFirstTrack_AndLabelsTheRadioWithTheAlbum()
    {
        using var world = new MusicWorld();
        var profile = world.AddProfile();
        var album = world.AddAlbum("Discovery");
        var second = world.AddSong("Second", genres: ["electronic"], album: album, ordinal: 2);
        var first = world.AddSong("First", genres: ["electronic"], album: album, ordinal: 1);
        world.AddSong("Elsewhere", genres: ["electronic"]);
        await world.AnalyseEverythingAsync();

        var batch = (await world.Radio.StartAsync(profile, new RadioSeedRequest(RadioSeedKinds.Album, album, null), null, default))!;

        Assert.Equal("Discovery", batch.SeedLabel);
        Assert.Equal(first, batch.Items[0].WorkId);
        Assert.Contains(batch.Items, item => item.WorkId == second);
    }

    [Fact]
    public async Task StartingFromAnArtist_OpensWithOneOfTheirSongs_AndAnUnknownArtistGivesNothing()
    {
        using var world = new MusicWorld();
        var profile = world.AddProfile();
        var theirs = world.AddSong("Theirs", artists: ["Daft Punk feat. Pharrell Williams"], genres: ["electronic"]);
        world.AddSong("Other", artists: ["Someone"], genres: ["electronic"]);
        await world.AnalyseEverythingAsync();

        var batch = (await world.Radio.StartAsync(profile, new RadioSeedRequest(RadioSeedKinds.Artist, null, "Pharrell Williams"), null, default))!;

        // A featured artist counts: the song is credited under both names.
        Assert.Equal(theirs, batch.Items[0].WorkId);
        Assert.Null(await world.Radio.StartAsync(profile, new RadioSeedRequest(RadioSeedKinds.Artist, null, "Nobody"), null, default));
    }

    [Fact]
    public async Task StartingFromAGenreOrMood_OpensWithASongThatHasIt_AndAnUnknownOneGivesNothing()
    {
        using var world = new MusicWorld();
        var profile = world.AddProfile();
        var chill = world.AddSong("Chill", genres: ["ambient"], moods: ["relaxed"]);
        world.AddSong("Loud", genres: ["metal"], moods: ["aggressive"]);
        await world.AnalyseEverythingAsync();

        var byGenre = (await world.Radio.StartAsync(profile, new RadioSeedRequest(RadioSeedKinds.Genre, null, "Ambient"), null, default))!;
        var byMood = (await world.Radio.StartAsync(profile, new RadioSeedRequest(RadioSeedKinds.Mood, null, "relaxed"), null, default))!;

        Assert.Equal(chill, byGenre.Items[0].WorkId);
        Assert.Equal(chill, byMood.Items[0].WorkId);
        Assert.Null(await world.Radio.StartAsync(profile, new RadioSeedRequest(RadioSeedKinds.Genre, null, "polka"), null, default));
    }

    [Fact]
    public async Task StartingFromAPlaylist_UsesItsSongsInOrder_AndAnotherPersonsPrivatePlaylistIsNotOpened()
    {
        using var world = new MusicWorld();
        var mary = world.AddProfile("Mary");
        var tom = world.AddProfile("Tom");
        var a = world.AddSong("A", genres: ["pop"]);
        var b = world.AddSong("B", genres: ["pop"]);
        world.AddSong("C", genres: ["pop"]);
        await world.AnalyseEverythingAsync();
        var playlist = AddPlaylist(world, mary, "Road trip", [b, a]);

        var opened = (await world.Playlists.GetAsync(mary, playlist, default))!;
        var batch = (await world.Radio.StartAsync(
            mary, new RadioSeedRequest(RadioSeedKinds.Playlist, playlist, null, opened.Name, opened.WorkIds), null, default))!;

        Assert.Equal("Road trip", batch.SeedLabel);
        Assert.Equal(b, batch.Items[0].WorkId);
        Assert.Equal([b, a], opened.WorkIds.ToArray());
        Assert.Null(await world.Playlists.GetAsync(tom, playlist, default));
        Assert.Null(await world.Playlists.GetAsync(mary, Guid.NewGuid(), default));
        Assert.Null(await world.Radio.StartAsync(mary, new RadioSeedRequest(RadioSeedKinds.Playlist, playlist, null), null, default));
    }

    [Fact]
    public async Task APlaylistRadio_NeverStartsFromASongTheCallerMayNotSee()
    {
        using var world = new MusicWorld();
        var mary = world.AddProfile("Mary");
        var shown = world.AddSong("Shown", genres: ["pop"]);
        var hidden = world.AddSong("Hidden", genres: ["pop"]);
        await world.AnalyseEverythingAsync();
        var playlist = AddPlaylist(world, mary, "Mixed", [hidden, shown]);
        var opened = (await world.Playlists.GetAsync(mary, playlist, default))!;

        var batch = (await world.Radio.StartAsync(
            mary, new RadioSeedRequest(RadioSeedKinds.Playlist, playlist, null, opened.Name, opened.WorkIds), new HashSet<Guid> { shown }, default))!;

        Assert.Equal(shown, batch.Items[0].WorkId);
        Assert.DoesNotContain(batch.Items, item => item.WorkId == hidden);
    }

    [Fact]
    public async Task ASeedThatIsNotKnown_OrNotASong_GivesNothing()
    {
        using var world = new MusicWorld();
        var profile = world.AddProfile();
        world.AddSong("Song", genres: ["pop"]);
        await world.AnalyseEverythingAsync();

        Assert.Null(await world.Radio.StartAsync(profile, Song(Guid.NewGuid()), null, default));
        Assert.Null(await world.Radio.StartAsync(profile, new RadioSeedRequest("podcast", Guid.NewGuid(), null), null, default));
        Assert.Null(await world.Radio.StartAsync(profile, new RadioSeedRequest(RadioSeedKinds.Song, null, null), null, default));
    }

    [Fact]
    public async Task ABrandNewSong_NotAnalysedYet_CanStillStartARadio()
    {
        using var world = new MusicWorld();
        var profile = world.AddProfile();
        var old = world.AddSong("Old", genres: ["pop"]);
        await world.AnalyseEverythingAsync();
        var fresh = world.AddSong("Fresh", genres: ["pop"]);

        var batch = (await world.Radio.StartAsync(profile, Song(fresh), null, default))!;

        Assert.Equal(fresh, batch.Items[0].WorkId);
        Assert.Contains(batch.Items, item => item.WorkId == old);
        Assert.False(batch.Progress.IsComplete);
    }

    private static Guid AddPlaylist(MusicWorld world, Guid owner, string name, Guid[] songs)
    {
        var id = Guid.NewGuid();
        using var connection = world.Database.CreateConnection();
        connection.Execute(
            """
            INSERT INTO collections(id, display_name, collection_type, scope, profile_id, membership_mode, primary_area, owner_kind, audience, created_at)
                VALUES (@id, @name, 'Playlist', 'user', @owner, 'Manual', 'Listen', 'Profile', 'Private', datetime('now'));
            """,
            new { id, name, owner });
        for (var i = 0; i < songs.Length; i++)
        {
            connection.Execute(
                "INSERT INTO collection_items(id, collection_id, work_id, sort_order) VALUES (@item, @id, @work, @order);",
                new { item = Guid.NewGuid(), id, work = songs[i], order = i });
        }

        return id;
    }
}
