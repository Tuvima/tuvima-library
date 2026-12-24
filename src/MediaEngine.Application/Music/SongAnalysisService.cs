using MediaEngine.Storage.Music;

namespace MediaEngine.Application.Music;

/// <summary>How far the background fingerprinting has got: "Analysing your music: 4,210 of 12,800".</summary>
public sealed record SongAnalysisProgress(int TotalSongs, int Analysed, bool SoundAnalysisAvailable)
{
    public bool IsComplete => Analysed >= TotalSongs;
}

/// <summary>
/// Makes the fingerprints (spec music-similar-songs-and-radio WP2): a few songs at a time, tags first and, once a local sound analyser
/// exists, the sound as well. The hosted job calls <see cref="RunBatchAsync"/>; nothing here runs during playback (the job checks that).
/// </summary>
public sealed class SongAnalysisService(
    SongFingerprintRepository fingerprints,
    SongFactsReadRepository facts,
    ISongSoundAnalyser sound,
    SongFingerprintIndex index,
    TimeProvider clock)
{
    internal bool SoundAvailable => sound.IsAvailable;
    internal bool SoundEnabled => sound.IsAvailable && sound is not LocalSongSoundAnalyser { Promoted: false };

    private int RecipeVersion => sound.IsAvailable ? 2 : SongFingerprintBuilder.CurrentVersion;

    // The playable songs and their state, kept for a short while so a busy radio does not read them for every batch.
    private static readonly TimeSpan StatesFreshFor = TimeSpan.FromSeconds(30);
    private (DateTimeOffset At, IReadOnlyList<SongFingerprintState> States)? _states;

    /// <summary>The whole Library's progress (the background job's own view).</summary>
    public async Task<SongAnalysisProgress> GetProgressAsync(CancellationToken ct)
    {
        var progress = await fingerprints.GetProgressAsync(RecipeVersion, ct).ConfigureAwait(false);
        return new SongAnalysisProgress(progress.TotalSongs, progress.Analysed, sound.IsAvailable);
    }

    /// <summary>Progress over only the songs a person may see, so a hidden library never shows up in a count.</summary>
    public async Task<SongAnalysisProgress> GetProgressAsync(IReadOnlySet<Guid> allowedWorkIds, CancellationToken ct)
    {
        var states = await StatesAsync(ct).ConfigureAwait(false);
        var visible = states.Where(state => allowedWorkIds.Contains(state.WorkId)).ToList();
        return new SongAnalysisProgress(visible.Count, visible.Count(state => state.Analysed), sound.IsAvailable);
    }

    private async Task<IReadOnlyList<SongFingerprintState>> StatesAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (_states is { } cached && now - cached.At < StatesFreshFor)
        {
            return cached.States;
        }

        var states = await fingerprints.ListStatesAsync(RecipeVersion, ct).ConfigureAwait(false);
        _states = (now, states);
        return states;
    }

    /// <summary>Fingerprints up to <paramref name="batchSize"/> songs that have none (or an old one). Returns how many were saved.</summary>
    public async Task<int> RunBatchAsync(int batchSize, CancellationToken ct)
    {
        var version = RecipeVersion;
        var pending = await fingerprints.ListNeedingFingerprintAsync(
            version, Math.Max(1, batchSize), clock.GetUtcNow().AddDays(-1), ct, sound.Name).ConfigureAwait(false);
        if (pending.Count == 0)
        {
            return 0;
        }

        var songs = await facts.GetAsync(pending, ct).ConfigureAwait(false);
        var saved = 0;
        foreach (var song in songs)
        {
            ct.ThrowIfCancellationRequested();
            float[]? vector = null;
            if (sound.IsAvailable &&
                await fingerprints.IsAnyoneListeningAsync(clock.GetUtcNow(), TimeSpan.FromSeconds(90), ct).ConfigureAwait(false))
            {
                return saved;
            }

            if (sound.IsAvailable && song.AssetId is { } assetId)
            {
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var work = sound.AnalyseAsync(assetId, budget.Token);
                while (!work.IsCompleted)
                {
                    var delay = Task.Delay(TimeSpan.FromSeconds(1), ct);
                    if (await Task.WhenAny(work, delay).ConfigureAwait(false) == work)
                    {
                        break;
                    }
                    if (!sound.IsAvailable || await fingerprints.IsAnyoneListeningAsync(
                        clock.GetUtcNow(), TimeSpan.FromSeconds(90), ct).ConfigureAwait(false))
                    {
                        await budget.CancelAsync().ConfigureAwait(false);
                        try
                        {
                            await work.ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                        {
                            // Playback started. Leave this work pending, without recording a failed attempt.
                        }
                        return saved;
                    }
                }
                vector = await work.ConfigureAwait(false);
                var current = (await facts.GetAsync([song.WorkId], ct).ConfigureAwait(false)).SingleOrDefault();
                if (current?.AssetId != assetId || current.ContentHash != song.ContentHash)
                {
                    continue;
                }
            }

            var fingerprint = SongFingerprintBuilder.Build(song, vector, sound.Name);
            await fingerprints.SaveAsync(SongFingerprintBuilder.ToRow(fingerprint, clock.GetUtcNow()) with { FingerprintVersion = version }, ct).ConfigureAwait(false);
            index.Invalidate();
            saved++;
        }

        // A pending song whose facts could not be read (no file any more) would be picked again for ever; leave a tags-less fingerprint so it
        // does not hold the job back, and so the song still has a row when its file comes back.
        foreach (var missing in pending.Except(songs.Select(song => song.WorkId)))
        {
            var empty = new SongFingerprint(missing, new SongTags([], [], [], [], null, null), null, null);
            await fingerprints.SaveAsync(SongFingerprintBuilder.ToRow(empty, clock.GetUtcNow()) with { FingerprintVersion = version }, ct).ConfigureAwait(false);
        }

        return saved;
    }

    /// <summary>Forgets every fingerprint so the job makes them all again ("rebuilt on request"). Returns how many were forgotten.</summary>
    public async Task<int> RebuildAsync(CancellationToken ct)
    {
        var cleared = await fingerprints.ClearAsync(ct).ConfigureAwait(false);
        index.Invalidate();
        return cleared;
    }
}
