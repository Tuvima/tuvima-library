using MediaEngine.Application.Music;

namespace MediaEngine.Application.Tests.Music;

public sealed class LocalSongSoundAnalyserTests
{
    private static string Frames(int frequency) => string.Concat(Enumerable.Repeat($"""
        frame:0
        lavfi.aspectralstats.1.mean=0.0002
        lavfi.aspectralstats.1.centroid={frequency}
        lavfi.aspectralstats.1.spread={frequency}
        lavfi.aspectralstats.1.flatness=0.04
        lavfi.aspectralstats.1.rolloff={frequency * 2}

        """, 12));

    [Fact]
    public void SilentOrIncompleteFramesDoNotSupplyEvidence()
    {
        Assert.Null(LocalSongSoundAnalyser.FromStatistics(""));
        Assert.Null(LocalSongSoundAnalyser.FromStatistics(Frames(400).Replace("0.0002", "0")));
        Assert.Null(LocalSongSoundAnalyser.FromStatistics(Frames(400).Replace("0.04", "nan")));
    }

    [Fact]
    public void SpectralDistributionAffectsRankingOnlyWhenEnabled()
    {
        static PreparedFingerprint Song(int frequency) => new(new SongFingerprint(
            Guid.NewGuid(), new SongTags([], [], [], [], null, null),
            LocalSongSoundAnalyser.FromStatistics(Frames(frequency)), LocalSongSoundAnalyser.Recipe));
        var first = Song(400);
        var close = Song(410);
        var far = Song(2600);
        var scorer = new SongSimilarityScorer(new());
        Assert.True(scorer.Compare(first, close).Score > scorer.Compare(first, far).Score);
        Assert.Contains(SimilarityReasons.SimilarSound, scorer.Compare(first, close).Reasons);
        Assert.DoesNotContain(SimilarityReasons.SimilarSound, scorer.Compare(first, far).Reasons);
        Assert.Equal(0, new SongSimilarityScorer(new(), false).Compare(first, close).Score);
    }
}
