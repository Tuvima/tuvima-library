using MediaEngine.Storage.Music;

namespace MediaEngine.Application.Music;

/// <summary>
/// Every stored fingerprint, prepared for comparing, kept in memory and reloaded when the stored set changes (spec
/// music-similar-songs-and-radio WP1). A song that has no fingerprint yet is simply not in the index: similar songs and radio never wait for
/// the whole library to be analysed.
/// </summary>
public sealed class SongFingerprintIndex(SongFingerprintRepository repository)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (int Count, string? Newest)? _stamp;
    private Snapshot _snapshot = new([], new Dictionary<Guid, PreparedFingerprint>());

    public async Task<IReadOnlyList<PreparedFingerprint>> GetAllAsync(CancellationToken ct)
    {
        await RefreshAsync(ct).ConfigureAwait(false);
        return _snapshot.All;
    }

    public async Task<PreparedFingerprint?> FindAsync(Guid workId, CancellationToken ct)
    {
        await RefreshAsync(ct).ConfigureAwait(false);
        return _snapshot.ByWork.GetValueOrDefault(workId);
    }

    /// <summary>Forgets what is held, so the next read loads from the data store (after fingerprints were cleared).</summary>
    public void Invalidate() => _stamp = null;

    private async Task RefreshAsync(CancellationToken ct)
    {
        var stamp = await repository.GetStampAsync(ct).ConfigureAwait(false);
        if (_stamp == stamp)
        {
            return;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            stamp = await repository.GetStampAsync(ct).ConfigureAwait(false);
            if (_stamp == stamp)
            {
                return;
            }

            var rows = await repository.ListAllAsync(ct).ConfigureAwait(false);
            var all = rows.Select(SongFingerprintBuilder.FromRow).OfType<SongFingerprint>().Select(fp => new PreparedFingerprint(fp)).ToList();
            _snapshot = new Snapshot(all, all.ToDictionary(fp => fp.WorkId));
            _stamp = stamp;
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed record Snapshot(IReadOnlyList<PreparedFingerprint> All, IReadOnlyDictionary<Guid, PreparedFingerprint> ByWork);
}
