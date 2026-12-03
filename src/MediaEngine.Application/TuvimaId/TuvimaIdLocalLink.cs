using System.Security.Cryptography;
using MediaEngine.Domain.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// What this computer holds about its Tuvima ID link: the stored record and the private key. <see cref="Key"/> is set only when the server is
/// linked, the key opens, and it is the key the record says is current; <see cref="PendingKey"/> is the key of a key rotation that has not
/// finished, when there is one. Dispose this to release them.
/// </summary>
public sealed class TuvimaIdLocalSnapshot : IDisposable
{
    internal TuvimaIdLocalSnapshot(TuvimaIdLinkRecord? record, TuvimaIdKeyState keyState, bool keyMatchesRecord, ECDsa? key, ECDsa? pendingKey = null)
    {
        Record = record;
        KeyState = keyState;
        KeyMatchesRecord = keyMatchesRecord;
        Key = key;
        PendingKey = pendingKey;
    }

    public TuvimaIdLinkRecord? Record { get; }

    public TuvimaIdKeyState KeyState { get; }

    /// <summary>True when the key opens and its public half is the one the record names.</summary>
    public bool KeyMatchesRecord { get; }

    /// <summary>The usable private key, or null. Never given to anything but the code that signs for the server.</summary>
    internal ECDsa? Key { get; }

    /// <summary>The key of an unfinished rotation: Tuvima ID may already hold it instead of <see cref="Key"/>. Null when there is none.</summary>
    internal ECDsa? PendingKey { get; }

    /// <summary>The record says linked, but this computer cannot sign for it (a restore without keys, or an unreadable key file).</summary>
    public bool NeedsLinkAgain => Record is { IsLinked: true } && Key is null;

    public void Dispose()
    {
        Key?.Dispose();
        PendingKey?.Dispose();
    }
}

/// <summary>
/// The one place that reads and changes this server's Tuvima ID link and key together, so the record and the key can never be dropped apart.
/// Reading makes no call to Tuvima.
/// </summary>
public sealed class TuvimaIdLocalLink(
    ITuvimaIdLinkRepository links,
    ITuvimaIdServerKeys keys,
    TimeProvider clock,
    ILogger<TuvimaIdLocalLink> logger)
{
    // Reads and key changes take turns, so a read never sees a key half way through a rotation.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _clockOffTicks;

    /// <summary>How far this computer's clock is from Tuvima ID's, when Tuvima ID last refused the server and the difference was the likely reason. Null otherwise. Kept in memory: it is found again on the next call.</summary>
    public TimeSpan? ClockOffBy => Interlocked.Read(ref _clockOffTicks) is var ticks and not 0 ? TimeSpan.FromTicks(ticks) : null;

    public void NoteClockOff(TimeSpan difference) => Interlocked.Exchange(ref _clockOffTicks, difference.Ticks == 0 ? 1 : difference.Ticks);

    public void ClearClockNotice() => Interlocked.Exchange(ref _clockOffTicks, 0);

    public async Task<TuvimaIdLocalSnapshot> ReadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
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

            var pending = await keys.LoadPendingAsync(ct).ConfigureAwait(false);
            if (string.Equals(TuvimaIdJose.Thumbprint(key), record.KeyThumbprint, StringComparison.Ordinal))
            {
                return new TuvimaIdLocalSnapshot(record, state, keyMatchesRecord: true, key: key, pendingKey: pending);
            }

            if (pending is not null && string.Equals(TuvimaIdJose.Thumbprint(pending), record.KeyThumbprint, StringComparison.Ordinal))
            {
                // A rotation was cut short between noting the new key in the record and moving it into place: finish it now.
                key.Dispose();
                await keys.PromotePendingAsync(ct).ConfigureAwait(false);
                logger.LogInformation("An unfinished Tuvima ID key rotation was completed.");
                return new TuvimaIdLocalSnapshot(record, state, keyMatchesRecord: true, key: pending);
            }

            key.Dispose();
            pending?.Dispose();
            return new TuvimaIdLocalSnapshot(record, state, keyMatchesRecord: false, key: null);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Saves the key of a rotation before Tuvima ID is asked to accept it.</summary>
    public async Task SavePendingKeyAsync(ECDsa key, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await keys.SavePendingAsync(key, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Makes the pending key the current key once Tuvima ID holds it. The record is told first and the key file second, so a crash in between
    /// is finished by the next read (see <see cref="ReadAsync"/>) and never leaves a link that looks lost.
    /// </summary>
    public async Task PromotePendingKeyAsync(ECDsa pendingKey, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await links.SaveKeyThumbprintAsync(TuvimaIdJose.Thumbprint(pendingKey), ct).ConfigureAwait(false);
            await keys.PromotePendingAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Forgets the pending key: Tuvima ID did not take it, or never will.</summary>
    public async Task DiscardPendingKeyAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await keys.DiscardPendingAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Notes that Tuvima ID let go of this server (<c>invalid_client</c>). The record and the key stay until the owner unlinks here or links again,
    /// so the card can say "Unlinked from Tuvima ID". Nothing is sent to Tuvima.
    /// </summary>
    public async Task MarkDroppedByTuvimaIdAsync(CancellationToken ct = default)
    {
        await links.MarkDroppedByTuvimaIdAsync(clock.GetUtcNow(), ct).ConfigureAwait(false);
        ClearClockNotice();
        logger.LogInformation("Tuvima ID let go of this server; the key is kept until the owner unlinks or links again.");
    }

    /// <summary>
    /// Forgets the link and the keys on this computer only (no call to Tuvima). The keys go first, so a failure part-way never leaves a
    /// link that looks usable.
    /// </summary>
    public async Task ClearAsync(CancellationToken ct = default)
    {
        await keys.DeleteAsync(ct).ConfigureAwait(false);
        await links.ClearAsync(ct).ConfigureAwait(false);
        ClearClockNotice();
        logger.LogInformation("The Tuvima ID link and key were removed from this computer.");
    }
}
