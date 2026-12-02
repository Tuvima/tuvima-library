using MediaEngine.Application.Music;

namespace MediaEngine.Application.Tests.Music;

/// <summary>"Similar songs" for one song (spec music-similar-songs-and-radio WP3), over a real temp data store.</summary>
public sealed class SimilarSongsTests
{
    [Fact]
    public async Task TheMostFittingSongsComeFirst_WithReasons_AndNeverTheSeedItself()
    {
        using var world = new MusicWorld();
        var seed = world.AddSong("Seed", artists: ["Band"], genres: ["rock"], moods: ["dark"], year: 1999);
        var twin = world.AddSong("Twin", artists: ["Band"], genres: ["rock"], moods: ["dark"], year: 2000);
        var cousin = world.AddSong("Cousin", artists: ["Other"], genres: ["rock"], year: 1995);
        world.AddSong("Stranger", artists: ["Else"], genres: ["jazz"], moods: ["calm"], year: 1960);
        await world.AnalyseEverythingAsync();

        var result = (await world.Similar.GetAsync(seed, null, null, default))!;

        Assert.Equal([twin, cousin], result.Items.Select(item => item.WorkId).ToArray());
        Assert.Equal(
            new[] { SimilarityReasons.SameArtist, SimilarityReasons.SameEra, SimilarityReasons.SameGenre, SimilarityReasons.SameMood },
            result.Items[0].Reasons.Order().ToArray());
        Assert.DoesNotContain(result.Items, item => item.WorkId == seed);
        Assert.True(result.Items[0].Score > result.Items[1].Score);
    }

    [Fact]
    public async Task Songs_NotAllowedForTheCaller_AreNeverReturned_AndASeedTheyMaySeeNotIsNotFound()
    {
        using var world = new MusicWorld();
        var seed = world.AddSong("Seed", genres: ["rock"]);
        var hidden = world.AddSong("Hidden", genres: ["rock"]);
        var shown = world.AddSong("Shown", genres: ["rock"]);
        await world.AnalyseEverythingAsync();

        var result = (await world.Similar.GetAsync(seed, null, new HashSet<Guid> { seed, shown }, default))!;

        Assert.Equal([shown], result.Items.Select(item => item.WorkId).ToArray());
        Assert.DoesNotContain(result.Items, item => item.WorkId == hidden);
        Assert.Null(await world.Similar.GetAsync(hidden, null, new HashSet<Guid> { seed, shown }, default));
    }

    [Fact]
    public async Task ASongNotAnalysedYet_StillGetsSimilarSongs_FromItsTags()
    {
        using var world = new MusicWorld();
        var analysed = world.AddSong("Old", genres: ["rock"]);
        await world.AnalyseEverythingAsync();
        var fresh = world.AddSong("Fresh", genres: ["rock"]);

        var result = (await world.Similar.GetAsync(fresh, null, null, default))!;

        Assert.Equal([analysed], result.Items.Select(item => item.WorkId).ToArray());
        Assert.Equal(1, result.Progress.Analysed);
        Assert.Equal(2, result.Progress.TotalSongs);
        Assert.False(result.Progress.IsComplete);
    }

    [Fact]
    public async Task WithoutASoundAnalyser_TheListSaysItUsedTagsOnly_AndWithOneItDoesNot()
    {
        using var noSound = new MusicWorld();
        var a = noSound.AddSong("A", genres: ["rock"]);
        noSound.AddSong("B", genres: ["rock"]);
        await noSound.AnalyseEverythingAsync();
        Assert.True((await noSound.Similar.GetAsync(a, null, null, default))!.TagsOnly);

        var analyser = new FakeSoundAnalyser();
        using var withSound = new MusicWorld(analyser);
        var c = withSound.AddSong("C", genres: ["rock"]);
        var d = withSound.AddSong("D", genres: ["rock"]);
        analyser.Vectors[withSound.AssetOf(c)] = [1, 0];
        analyser.Vectors[withSound.AssetOf(d)] = [1, 0.1f];
        await withSound.AnalyseEverythingAsync();

        var result = (await withSound.Similar.GetAsync(c, null, null, default))!;

        Assert.False(result.TagsOnly);
        Assert.Contains(SimilarityReasons.SimilarSound, result.Items.Single().Reasons);
    }

    [Fact]
    public async Task TheListHoldsTwentySongsByDefault_AndAtMostFifty()
    {
        using var world = new MusicWorld();
        var seed = world.AddSong("Seed", genres: ["rock"]);
        for (var i = 0; i < 70; i++)
        {
            world.AddSong($"Song {i}", genres: ["rock"]);
        }

        await world.AnalyseEverythingAsync();

        Assert.Equal(20, (await world.Similar.GetAsync(seed, null, null, default))!.Items.Count);
        Assert.Equal(50, (await world.Similar.GetAsync(seed, 500, null, default))!.Items.Count);
        Assert.Single((await world.Similar.GetAsync(seed, 0, null, default))!.Items);
    }

    [Fact]
    public async Task AFeaturedArtist_IsShownAsFeat_InTheList()
    {
        using var world = new MusicWorld();
        var seed = world.AddSong("Seed", genres: ["pop"]);
        world.AddSong("Duet", artists: ["Main feat. Guest"], genres: ["pop"]);
        await world.AnalyseEverythingAsync();

        var item = (await world.Similar.GetAsync(seed, null, null, default))!.Items.Single();

        Assert.Equal("Main feat. Guest", item.Artist);
        Assert.Equal("Duet", item.Title);
    }

    [Fact]
    public async Task ASongWithNoTagsInCommon_IsLeftOut_SoTheListIsNotPaddedWithStrangers()
    {
        using var world = new MusicWorld();
        var seed = world.AddSong("Seed", genres: ["rock"]);
        world.AddSong("Unrelated", genres: ["opera"]);
        await world.AnalyseEverythingAsync();

        Assert.Empty((await world.Similar.GetAsync(seed, null, null, default))!.Items);
    }

    [Fact]
    public async Task AnUnknownSong_IsNotFound()
    {
        using var world = new MusicWorld();

        Assert.Null(await world.Similar.GetAsync(Guid.NewGuid(), null, null, default));
    }
}
