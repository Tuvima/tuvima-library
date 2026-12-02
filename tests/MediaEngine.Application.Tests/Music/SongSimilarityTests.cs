using MediaEngine.Application.Music;
using MediaEngine.Domain.Configuration;
using MediaEngine.Storage.Music;

namespace MediaEngine.Application.Tests.Music;

/// <summary>How two songs are compared (spec music-similar-songs-and-radio D1): tags first, the sound as well once an analyser has run.</summary>
public sealed class SongSimilarityTests
{
    private static readonly SongSimilarityScorer Scorer = new(new SongSimilarityConfiguration());

    private static PreparedFingerprint Print(
        string[]? genres = null, string[]? moods = null, string[]? artists = null, int? year = null, string? album = null,
        float[]? sound = null, string? analyser = null) =>
        new(new SongFingerprint(Guid.NewGuid(), new SongTags(genres ?? [], moods ?? [], artists ?? [], [], album, year), sound, analyser));

    [Fact]
    public void SongsWithTheSameGenreAndMood_ScoreHigherThanUnrelatedSongs()
    {
        var seed = Print(genres: ["rock"], moods: ["energetic"], year: 1999);

        var alike = Scorer.Compare(seed, Print(genres: ["rock"], moods: ["energetic"], year: 2001));
        var unrelated = Scorer.Compare(seed, Print(genres: ["jazz"], moods: ["calm"], year: 1960));

        Assert.True(alike.Score > 0.6, $"alike scored {alike.Score}");
        Assert.Equal(0, unrelated.Score);
        Assert.Empty(unrelated.Reasons);
    }

    [Fact]
    public void TheReasons_NameWhatMatched_StrongestFirst()
    {
        var seed = Print(genres: ["rock"], moods: ["dark"], artists: ["Band"], year: 1999, album: "Album");

        var result = Scorer.Compare(seed, Print(genres: ["rock"], moods: ["dark"], artists: ["Band"], year: 1999, album: "Album"));

        Assert.Equal(
            [SimilarityReasons.SameGenre, SimilarityReasons.SameMood, SimilarityReasons.SameArtist, SimilarityReasons.SameEra, SimilarityReasons.SameAlbum],
            result.Reasons);
        Assert.Equal(1d, result.Score, 3);
    }

    [Fact]
    public void ASharedArtist_CountsEvenWhenOneSongCreditsManyArtists()
    {
        var seed = Print(artists: ["Solo"]);

        var result = Scorer.Compare(seed, Print(artists: ["Solo", "Guest One", "Guest Two"]));

        Assert.Contains(SimilarityReasons.SameArtist, result.Reasons);
        Assert.Equal(0.20 / 1.0, result.Score, 3);
    }

    [Fact]
    public void TheEra_FadesOverTenYears()
    {
        var seed = Print(year: 2000);

        Assert.True(Scorer.Compare(seed, Print(year: 2002)).Score > Scorer.Compare(seed, Print(year: 2008)).Score);
        Assert.Equal(0, Scorer.Compare(seed, Print(year: 2010)).Score);
        Assert.Equal(0, Scorer.Compare(seed, Print()).Score);
    }

    [Fact]
    public void TheSoundOfTwoSongs_TakesItsShareOfTheScore_AndEarnsASimilarSoundReason()
    {
        var seed = Print(genres: ["rock"], sound: [1, 0, 0], analyser: "fake");

        var close = Scorer.Compare(seed, Print(genres: ["rock"], sound: [0.9f, 0.1f, 0], analyser: "fake"));
        var far = Scorer.Compare(seed, Print(genres: ["rock"], sound: [-1, 0, 0], analyser: "fake"));

        Assert.Contains(SimilarityReasons.SimilarSound, close.Reasons);
        Assert.DoesNotContain(SimilarityReasons.SimilarSound, far.Reasons);
        Assert.True(close.Score > far.Score);
    }

    [Fact]
    public void VectorsFromDifferentAnalysers_OrOfDifferentLengths_AreNeverCompared()
    {
        var seed = Print(genres: ["rock"], sound: [1, 0, 0], analyser: "one");
        var tagsOnly = Scorer.Compare(seed, Print(genres: ["rock"])).Score;

        Assert.Equal(tagsOnly, Scorer.Compare(seed, Print(genres: ["rock"], sound: [1, 0, 0], analyser: "two")).Score);
        Assert.Equal(tagsOnly, Scorer.Compare(seed, Print(genres: ["rock"], sound: [1, 0], analyser: "one")).Score);
    }

    [Fact]
    public void ATagCaseDifference_DoesNotMatter() =>
        Assert.True(Scorer.Compare(Print(genres: ["Rock"]), Print(genres: ["rock "])).Score > 0);

    [Fact]
    public void AFingerprint_RoundTripsThroughItsStoredForm_IncludingTheSoundVector()
    {
        var original = new SongFingerprint(
            Guid.NewGuid(), new SongTags(["rock"], ["dark"], ["Band"], ["Band"], "Album", 1999), [0.25f, -1.5f, 3f], "fake");

        var row = SongFingerprintBuilder.ToRow(original, MusicWorld.Start);
        var back = SongFingerprintBuilder.FromRow(row)!;

        Assert.Equal(SongFingerprintBuilder.CurrentVersion, row.FingerprintVersion);
        Assert.Equal(original.Tags.Genres, back.Tags.Genres);
        Assert.Equal(original.Tags.Year, back.Tags.Year);
        Assert.Equal(original.Sound, back.Sound);
        Assert.Equal("fake", back.SoundAnalyser);
    }

    [Fact]
    public void AStoredFingerprintThatCannotBeRead_IsTreatedAsMissing() =>
        Assert.Null(SongFingerprintBuilder.FromRow(new SongFingerprintRow(Guid.NewGuid(), 1, "{not json", null, null, MusicWorld.Start)));

    [Fact]
    public void TheBuilder_ReadsCreditedNamesOutOfTheArtistField_AndKeepsAlbumArtistSeparate()
    {
        var facts = new SongFacts(Guid.NewGuid(), Guid.NewGuid(), null, "Song", ["Main feat. Guest"], ["Various"], "Album", ["Pop", "pop"], [], 2020, null);

        var print = SongFingerprintBuilder.Build(facts);

        Assert.Equal(["Main", "Guest"], print.Tags.Artists);
        Assert.Equal(["Various"], print.Tags.AlbumArtists);
        Assert.Equal(["Pop"], print.Tags.Genres);
    }
}
