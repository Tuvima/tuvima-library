using System.Security.Cryptography;
using MediaEngine.Domain.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// What this computer holds about its Tuvima ID link: the stored record and the private key. <see cref="Key"/> is set only when the server is
/// linked, the key opens, and it is the key the record says is current; dispose this to release it.
/// </summary>
public sealed class TuvimaIdLocalSnapshot : IDisposable
{
    internal TuvimaIdLocalSnapshot(TuvimaIdLinkRecord? record, TuvimaIdKeyState keyState, bool keyMatchesRecord, ECDsa? key)
    {
        Record = record;
        KeyState = keyState;
        KeyMatchesRecord = keyMatchesRecord;
        Key = key;
    }

    public TuvimaIdLinkRecord? Record { get; }

    public TuvimaIdKeyState KeyState { get; }

    /// <summary>True when the key opens and its public half is the one the record names.</summary>
    public bool KeyMatchesRecord { get; }

    /// <summary>The usable private key, or null. Never given to anything but the code that signs for the server.</summary>
    internal ECDsa? Key { get; }

    /// <summary>The record says linked, but this computer cannot sign for it (a restore without keys, or an unreadable key file).</summary>
    public bool NeedsLinkAgain => Record is { IsLinked: true } && Key is null;

    public void Dispose() => Key?.Dispose();
}

/// <summary>
/// The one place that reads and clears this server's Tuvima ID link and key together, so the record and the key can never be dropped apart.
/// Reading makes no call to Tuvima.
/// </summary>
public sealed class TuvimaIdLocalLink(
    ITuvimaIdLinkRepository links,
    ITuvimaIdServerKeys keys,
    ILogger<TuvimaIdLocalLink> logger)
{
    private long _unlinkedByTuvimaIdAtTicks;

    /// <summary>When Tuvima ID last told this run that it let go of the server (an <c>invalid_client</c> answer), or null. Kept in memory so the card can say so once.</summary>
    public DateTimeOffset? UnlinkedByTuvimaIdAt
    {
        get
        {
            var ticks = Interlocked.Read(ref _unlinkedByTuvimaIdAtTicks);
            return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }

    public void ClearUnlinkedNotice() => Interlocked.Exchange(ref _unlinkedByTuvimaIdAtTicks, 0);

    public async Task<TuvimaIdLocalSnapshot> ReadAsync(CancellationToken ct = default)
    {
        var record = await links.GetAsync(ct).ConfigureAwait(false);
        var state = await keys.GetStateAsync(ct).ConfigureAwait(false);
        if (state != TuvimaIdKeyState.Present || record is not { IsLinked: true })
        {
            return new TuvimaIdLocalSnapshot(record, state, keyMatchesRecord: false, key: null);
        }

        var key = await keys.LoadAsync(ct).ConfigureAwait(false);
        if (key is null)
        {
            return new TuvimaIdLocalSnapshot(record, TuvimaIdKeyState.CannotBeRead, keyMatchesRecord: false, key: null);
        }

        if (!string.Equals(TuvimaIdJose.Thumbprint(key), record.KeyThumbprint, StringComparison.Ordinal))
        {
            key.Dispose();
            return new TuvimaIdLocalSnapshot(record, state, keyMatchesRecord: false, key: null);
        }

        return new TuvimaIdLocalSnapshot(record, state, keyMatchesRecord: true, key: key);
    }

    /// <summary>
    /// Forgets the link and the key on this computer only (no call to Tuvima). The key goes first, so a failure part-way never leaves a
    /// link that looks usable.
    /// </summary>
    public async Task ClearAsync(bool unlinkedByTuvimaId, CancellationToken ct = default)
    {
        await keys.DeleteAsync(ct).ConfigureAwait(false);
        await links.ClearAsync(ct).ConfigureAwait(false);
        if (unlinkedByTuvimaId)
        {
            Interlocked.Exchange(ref _unlinkedByTuvimaIdAtTicks, DateTimeOffset.UtcNow.UtcTicks);
            logger.LogInformation("Tuvima ID let go of this server; the local link and key were removed.");
        }
        else
        {
            logger.LogInformation("The Tuvima ID link and key were removed from this computer.");
        }
    }
}
