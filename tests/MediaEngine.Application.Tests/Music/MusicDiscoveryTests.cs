using System.Diagnostics;
using Dapper;
using MediaEngine.Application.Display;
using MediaEngine.Application.Music;
using MediaEngine.Domain.Configuration;
using MediaEngine.Storage.Playback;
using Xunit.Abstractions;

namespace MediaEngine.Application.Tests.Music;

public sealed class MusicDiscoveryTests(ITestOutputHelper output)
{
    private sealed class InterruptibleAnalyser : ISongSoundAnalyser
    {
        public string Name => "slow";
        public bool IsAvailable => true;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<float[]?> AnalyseAsync(Guid assetId, CancellationToken ct)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return null;
        }
    }

    [Fact]
    public async Task PlaybackStopsAnInFlightAnalysisWithoutCachingFailure()
    {
        var analyser = new InterruptibleAnalyser();
        using var world = new MusicWorld(analyser);
        var profile = world.AddProfile();
        var song = world.AddSong("Pending");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var batch = world.Analysis.RunBatchAsync(1, timeout.Token);
        await analyser.Started.Task.WaitAsync(timeout.Token);
        using (var connection = world.Database.CreateConnection())
        {
            connection.Execute(
                "INSERT INTO player_sessions(profile_id, session_id, device_id, client, playback_state, last_heartbeat_at) VALUES (@profile, @session, 'd', 'web', 'playing', @at);",
                new { profile, session = Guid.NewGuid(), at = MusicWorld.Start.UtcDateTime.ToString("O") });
        }

        Assert.Equal(0, await batch);
        Assert.Equal(0, await world.Analysis.RunBatchAsync(1, timeout.Token));
        Assert.Null(await world.Index.FindAsync(song, default));
    }

    [Fact]
    public async Task SameSeedComparisonExcludesRestrictedWorksAndRevertsToTagsOnReplacement()
    {
        var analyser = new FakeSoundAnalyser();
        using var world = new MusicWorld(analyser);
        var seed = world.AddSong("Seed", genres: ["rock"]);
        var hidden = world.AddSong("Hidden", genres: ["rock"]);
        var visible = world.AddSong("Visible", genres: ["rock"]);
        foreach (var song in new[] { seed, hidden, visible })
        {
            analyser.Vectors[world.AssetOf(song)] = [1, 0];
        }
        await world.AnalyseEverythingAsync();
        var allowed = new HashSet<Guid> { seed, visible };
        foreach (var sound in new[] { false, true })
        {
            Assert.Null(await world.Similar.GetAsync(hidden, 5, allowed, default, sound));
            var result = Assert.IsType<SimilarSongsResult>(await world.Similar.GetAsync(seed, 5, allowed, default, sound));
            Assert.Equal(!sound, result.TagsOnly);
            Assert.Equal(visible, Assert.Single(result.Items).WorkId);
        }
        using (var connection = world.Database.CreateConnection())
        {
            connection.Execute("UPDATE media_assets SET content_hash='changed' WHERE id=@id;", new { id = world.AssetOf(visible) });
        }
        var changed = Assert.IsType<SimilarSongsResult>(await world.Similar.GetAsync(seed, 5, allowed, default, true));
        Assert.True(changed.TagsOnly);
        Assert.DoesNotContain(SimilarityReasons.SimilarSound, Assert.Single(changed.Items).Reasons);
    }

    [Fact]
    public async Task ChangedAnalyserRecipeInvalidatesTheCachedVector()
    {
        using var world = new MusicWorld(new FakeSoundAnalyser("old"));
        var seed = world.AddSong("Seed");
        ((FakeSoundAnalyser)world.Sound).Vectors[world.AssetOf(seed)] = [1, 0];
        await world.AnalyseEverythingAsync();
        Assert.Empty(await world.Fingerprints.ListNeedingFingerprintAsync(2, 10, null, default, "old"));
        Assert.Equal(seed, Assert.Single(await world.Fingerprints.ListNeedingFingerprintAsync(2, 10, null, default, "new")));
    }

    [Fact]
    public void ForgottenFavoritesUseOnlyPlayedFavoritesOutsideTheRecentWindow()
    {
        var now = DateTimeOffset.UtcNow;
        var older = Guid.NewGuid();
        var ranked = Guid.NewGuid();
        var recent = Guid.NewGuid();
        var stats = new Dictionary<Guid, MusicPlayStat>
        {
            [older] = new(2, now.AddDays(-90)),
            [ranked] = new(3, now.AddDays(-45)),
            [recent] = new(1, now.AddDays(-3)),
            [Guid.NewGuid()] = new(9, now.AddDays(-100)),
        };
        var ids = DisplayComposerService.ForgottenFavorites(new HashSet<Guid> { older, ranked, recent }, stats, now, [ranked]);
        Assert.Equal([ranked, older], ids.ToArray());
    }

    [Fact]
    public void CompareTagAndSoundScoringCostsOnTheSameTenThousandCandidates()
    {
        var random = new Random(11);
        var tags = new SongTags(["rock"], [], ["artist"], [], null, 2005);
        PreparedFingerprint Print() => new(new SongFingerprint(Guid.NewGuid(), tags,
            Enumerable.Range(0, 48).Select(_ => random.NextSingle() - 0.5f).ToArray(), LocalSongSoundAnalyser.Recipe));
        var seed = Print();
        var candidates = Enumerable.Range(0, 10000).Select(_ => Print()).ToArray();
        foreach (var sound in new[] { false, true })
        {
            var scorer = new SongSimilarityScorer(new SongSimilarityConfiguration(), sound);
            var started = Stopwatch.StartNew();
            var before = GC.GetAllocatedBytesForCurrentThread();
            var scores = candidates.Select(item => scorer.Compare(seed, item).Score).OrderDescending().Take(20).ToArray();
            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            started.Stop();
            Assert.Equal(20, scores.Length);
            Assert.All(scores, score => Assert.InRange(score, 0d, 1d));
            output.WriteLine($"sound={sound} candidates={candidates.Length} elapsed_ms={started.Elapsed.TotalMilliseconds:F2} allocated={bytes}");
        }
    }
}
