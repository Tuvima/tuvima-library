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
    public async Task<SongAnalysisProgress> GetProgressAsync(CancellationToken ct)
    {
        var progress = await fingerprints.GetProgressAsync(SongFingerprintBuilder.CurrentVersion, ct).ConfigureAwait(false);
        return new SongAnalysisProgress(progress.TotalSongs, progress.Analysed, sound.IsAvailable);
    }

    /// <summary>Fingerprints up to <paramref name="batchSize"/> songs that have none (or an old one). Returns how many were saved.</summary>
    public async Task<int> RunBatchAsync(int batchSize, CancellationToken ct)
    {
        var pending = await fingerprints.ListNeedingFingerprintAsync(SongFingerprintBuilder.CurrentVersion, Math.Max(1, batchSize), ct).ConfigureAwait(false);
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
            if (sound.IsAvailable && song.AssetId is { } assetId)
            {
                vector = await sound.AnalyseAsync(assetId, ct).ConfigureAwait(false);
            }

            var fingerprint = SongFingerprintBuilder.Build(song, vector, sound.Name);
            await fingerprints.SaveAsync(SongFingerprintBuilder.ToRow(fingerprint, clock.GetUtcNow()), ct).ConfigureAwait(false);
            saved++;
        }

        // A pending song whose facts could not be read (no file any more) would be picked again for ever; leave a tags-less fingerprint so it
        // does not hold the job back, and so the song still has a row when its file comes back.
        foreach (var missing in pending.Except(songs.Select(song => song.WorkId)))
        {
            var empty = new SongFingerprint(missing, new SongTags([], [], [], [], null, null), null, null);
            await fingerprints.SaveAsync(SongFingerprintBuilder.ToRow(empty, clock.GetUtcNow()), ct).ConfigureAwait(false);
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
