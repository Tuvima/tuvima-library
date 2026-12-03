using System.Collections.Concurrent;
using System.Security.Cryptography;
using MediaEngine.Contracts.Setup;
using MediaEngine.Storage;

namespace MediaEngine.Application.Backups;

/// <summary>
/// Restore from Tuvima Cloud at setup (spec tuvima-cloud-backup D7, D8, D9; CB-WP3). The person signs in with their own Tuvima ID
/// (<see cref="ITuvimaCloudRestoreSignIn"/>), the account's backups are listed (date and size only), and one is opened with the passphrase: downloaded,
/// opened on this computer by <see cref="ICloudBackupSealer"/> (a wrong passphrase changes nothing and is slowed by <see cref="CloudRestoreAttemptThrottle"/>),
/// then checked and staged by <see cref="DatabaseBackupService"/> exactly like an uploaded backup, so confirming it is the ordinary restore. Every failure
/// is a plain answer for the screen, never an exception, and nothing else about the Library is touched.
/// </summary>
public sealed class TuvimaCloudRestoreService(
    ITuvimaCloudRestoreSignIn signIn,
    ICloudBackupSealer sealer,
    CloudRestoreAttemptThrottle throttle,
    DatabaseBackupService backups,
    TuvimaCloudBackupConfigurationProvider configuration,
    TimeProvider clock)
{
    public const string WrongPassphraseMessage = "That passphrase didn't open this backup. Try again.";
    public const string NoPlanMessage = "Tuvima Cloud backup is part of a Trove plan, and this account doesn't have one.";
    public const string NoBackupsMessage = "This account has no backups in Tuvima Cloud yet.";
    public const string LapsedMessage = "This account's Trove plan has paused, so its backups can't be restored right now. Renew the plan, or use a local backup.";
    public const string SignInNeededMessage = "Sign in with Tuvima ID again to carry on.";
    public const string NotFoundMessage = "That backup is no longer in Tuvima Cloud.";
    public const string DamagedMessage = "This backup is damaged and can't be restored.";
    public const string UnsupportedMessage = "This backup was sealed by a different version of the Library and can't be opened here.";

    private static readonly TimeSpan SessionLife = TimeSpan.FromMinutes(30);
    private const int MaxSessions = 20;

    /// <summary>The one client key setup uses: there is no signed-in person yet, so the count of wrong passphrases belongs to this Library's setup.</summary>
    public const string SetupClient = "setup";

    private readonly ConcurrentDictionary<string, Session> _sessions = new(StringComparer.Ordinal);

    // One try at a time per client, from the check of the wait to the record of the result: parallel tries cannot all pass the wait before the first one fails.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);

    private sealed record Session(ITuvimaCloudBackupStore Store, DateTimeOffset ExpiresAt);

    public async Task<SetupCloudSignInDto> BeginSignInAsync(CancellationToken ct)
    {
        try
        {
            var prompt = await signIn.BeginAsync(ct).ConfigureAwait(false);
            return new SetupCloudSignInDto(prompt.SignInId, prompt.Address, prompt.Code, prompt.ExpiresAt);
        }
        catch (TuvimaCloudException ex)
        {
            throw new CloudBackupException(ex.Message, ex);
        }
    }

    public async Task<SetupCloudSignInStatusDto> CheckSignInAsync(string signInId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(signInId))
        {
            return new SetupCloudSignInStatusDto(SetupCloudSignInStatuses.Expired, SignInNeededMessage);
        }

        if (Find(signInId) is not null)
        {
            return new SetupCloudSignInStatusDto(SetupCloudSignInStatuses.SignedIn, null);
        }

        try
        {
            var result = await signIn.PollAsync(signInId, ct).ConfigureAwait(false);
            switch (result.Status)
            {
                case CloudRestoreSignInStatus.SignedIn when result.Store is not null:
                    Remember(signInId, result.Store);
                    return new SetupCloudSignInStatusDto(SetupCloudSignInStatuses.SignedIn, null);
                case CloudRestoreSignInStatus.Declined:
                    return new SetupCloudSignInStatusDto(SetupCloudSignInStatuses.Declined, "The sign-in was turned down.");
                case CloudRestoreSignInStatus.Expired:
                    return new SetupCloudSignInStatusDto(SetupCloudSignInStatuses.Expired, "The sign-in ran out of time. Sign in again.");
                default:
                    return new SetupCloudSignInStatusDto(SetupCloudSignInStatuses.Pending, null);
            }
        }
        catch (TuvimaCloudException ex)
        {
            return new SetupCloudSignInStatusDto(SetupCloudSignInStatuses.Unreachable, ex.Message);
        }
    }

    public async Task<SetupCloudBackupListDto> ListBackupsAsync(string signInId, CancellationToken ct)
    {
        if (Find(signInId) is not { } session)
        {
            return new SetupCloudBackupListDto(SetupCloudBackupListStates.SignInNeeded, SignInNeededMessage, []);
        }

        try
        {
            var held = await session.Store.ListAsync(ct).ConfigureAwait(false);
            var shown = held
                .OrderByDescending(item => item.CreatedAt)
                .ThenByDescending(item => item.Name, StringComparer.Ordinal)
                .Take(configuration.Current.KeepLast)
                .Select(item => new SetupCloudBackupDto(item.Name, item.CreatedAt, item.SizeBytes))
                .ToList();
            return shown.Count == 0
                ? new SetupCloudBackupListDto(SetupCloudBackupListStates.NoBackups, NoBackupsMessage, [])
                : new SetupCloudBackupListDto(SetupCloudBackupListStates.Ready, null, shown);
        }
        catch (TuvimaCloudException ex)
        {
            return ex.Failure switch
            {
                TuvimaCloudFailure.PlanRequired => new SetupCloudBackupListDto(SetupCloudBackupListStates.NoPlan, NoPlanMessage, []),
                TuvimaCloudFailure.Lapsed => new SetupCloudBackupListDto(SetupCloudBackupListStates.Lapsed, LapsedMessage, []),
                _ => new SetupCloudBackupListDto(SetupCloudBackupListStates.Unreachable, TuvimaCloudException.UnreachableMessage, []),
            };
        }
    }

    public async Task<SetupCloudOpenResultDto> OpenAsync(
        string signInId,
        string name,
        string passphrase,
        string client,
        OnboardingRepository onboarding,
        CancellationToken ct)
    {
        if (Find(signInId) is not { } session)
        {
            return Failed(SetupCloudOpenOutcomes.SignInNeeded, SignInNeededMessage);
        }

        var gate = _gates.GetOrAdd(client, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await OpenOneAtATimeAsync(session, name, passphrase, client, onboarding, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<SetupCloudOpenResultDto> OpenOneAtATimeAsync(
        Session session,
        string name,
        string passphrase,
        string client,
        OnboardingRepository onboarding,
        CancellationToken ct)
    {
        // Too soon after a wrong passphrase: nothing is downloaded or tried, and this does not count as another wrong try.
        if (throttle.WaitFor(client) is { } wait)
        {
            return Failed(SetupCloudOpenOutcomes.TooSoon, TooSoonMessage(wait), Seconds(wait));
        }

        byte[] sealedBytes;
        try
        {
            sealedBytes = await session.Store.GetAsync(name, ct).ConfigureAwait(false);
        }
        catch (TuvimaCloudException ex)
        {
            return ex.Failure switch
            {
                TuvimaCloudFailure.PlanRequired => Failed(SetupCloudOpenOutcomes.NoPlan, NoPlanMessage),
                TuvimaCloudFailure.Lapsed => Failed(SetupCloudOpenOutcomes.Lapsed, LapsedMessage),
                TuvimaCloudFailure.NotFound => Failed(SetupCloudOpenOutcomes.NotFound, NotFoundMessage),
                _ => Failed(SetupCloudOpenOutcomes.Unreachable, TuvimaCloudException.UnreachableMessage),
            };
        }

        // The slow key derivation runs off the request's thread.
        var opened = await Task.Run(() => sealer.Open(new MemoryStream(sealedBytes, writable: false), passphrase), ct).ConfigureAwait(false);
        switch (opened.Status)
        {
            case CloudBackupOpenStatus.WrongPassphrase:
                {
                    var waitNow = throttle.RecordFailure(client);
                    return Failed(SetupCloudOpenOutcomes.WrongPassphrase, WrongPassphraseMessage, Seconds(waitNow));
                }

            case CloudBackupOpenStatus.UnsupportedVersion:
                return Failed(SetupCloudOpenOutcomes.Refused, UnsupportedMessage);
            case CloudBackupOpenStatus.Opened:
                break;
            default:
                return Failed(SetupCloudOpenOutcomes.Refused, DamagedMessage);
        }

        var plain = opened.Plain!;
        try
        {
            throttle.Reset(client);
            using var stream = new MemoryStream(plain, writable: false);
            try
            {
                var inspection = await backups.InspectOpenedCloudBackupAsync(stream, onboarding, ct).ConfigureAwait(false);
                return new SetupCloudOpenResultDto(SetupCloudOpenOutcomes.Opened, null, 0, inspection);
            }
            catch (InvalidDataException ex)
            {
                // The Engine's own one sentence: an older layout, a different version, a damaged file.
                return Failed(SetupCloudOpenOutcomes.Refused, ex.Message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Failed(SetupCloudOpenOutcomes.Refused, "The backup could not be staged on this computer. Check that there is room and that Library may write to its backup folder, then try again.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static string TooSoonMessage(TimeSpan wait) => $"Wait {Seconds(wait)} {(Seconds(wait) == 1 ? "second" : "seconds")} before trying again.";

    private static int Seconds(TimeSpan wait) => (int)Math.Max(1, Math.Ceiling(wait.TotalSeconds));

    private static SetupCloudOpenResultDto Failed(string outcome, string message, int retryAfterSeconds = 0) =>
        new(outcome, message, retryAfterSeconds, null);

    private Session? Find(string signInId)
    {
        if (string.IsNullOrWhiteSpace(signInId) || !_sessions.TryGetValue(signInId, out var session))
        {
            return null;
        }

        if (session.ExpiresAt <= clock.GetUtcNow())
        {
            _sessions.TryRemove(signInId, out _);

            // The sign-in is over, so a backup it opened (plain, and possibly holding the server's key) is not kept for it.
            backups.DiscardCloudCopies();
            return null;
        }

        return session;
    }

    private void Remember(string signInId, ITuvimaCloudBackupStore store)
    {
        var now = clock.GetUtcNow();
        foreach (var stale in _sessions.Where(pair => pair.Value.ExpiresAt <= now).Select(pair => pair.Key).ToList())
        {
            _sessions.TryRemove(stale, out _);
            backups.DiscardCloudCopies();
        }

        if (_sessions.Count >= MaxSessions)
        {
            foreach (var oldest in _sessions.OrderBy(pair => pair.Value.ExpiresAt).Take(_sessions.Count - MaxSessions + 1).Select(pair => pair.Key).ToList())
            {
                _sessions.TryRemove(oldest, out _);
            }
        }

        _sessions[signInId] = new Session(store, now + SessionLife);
    }
}
