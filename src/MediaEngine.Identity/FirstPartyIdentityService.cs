using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Identity.Contracts;
using Microsoft.AspNetCore.Identity;

namespace MediaEngine.Identity;

public sealed class FirstPartyIdentityService(
    IIdentityRepository identities,
    IAccountRepository accounts,
    IProfileRepository profiles,
    IPasswordHasher<AccountCredential> accountPasswordHasher,
    IPasswordHasher<ProfileCredential> profileSecretHasher,
    TimeProvider timeProvider,
    IAuthenticationPolicyProvider authenticationPolicy,
    ITwoStepSecretProtector? twoStepSecrets = null,
    INsfwAccessRepository? nsfwAccess = null,
    IFirstRunSetupState? firstRunSetup = null,
    IOutsideAccessPolicy? outsideAccess = null) : IFirstPartyIdentityService, IHostAdministratorRecoveryService, IHostTwoStepRecoveryService, IProfilePinVerifier, IOutsideSessionEnder, IExternalInvitationAcceptance
{
    /// <summary>The name an authenticator app shows for this server.</summary>
    public const string TwoStepIssuer = "Tuvima Library";
    private const int MaxTwoStepChallengeAttempts = 5;
    private static readonly TimeSpan TwoStepChallengeLifetime = TimeSpan.FromMinutes(5);
    // At the sign-in limit, a session used within this window counts as in use and is the last to be ended.
    private static readonly TimeSpan RecentlyActiveSessionWindow = TimeSpan.FromMinutes(10);
    private const string ThisComputerMethod = "ThisComputer";
    private const string ThisComputerStamp = "this_computer";
    private const int MaxFailedAttempts = ProfileSecretFormat.MaxFailedAttempts;
    private const int MinimumPasswordLength = 12;
    private const int MaximumPasswordLength = 128;
    /// <summary>The refusal, in plain words, for switching to an administrator profile with no PIN from outside the home.</summary>
    public const string AdministratorNeedsPinAwayMessage = "This administrator profile has no PIN, so it can only be used at home. Set a PIN on it first.";
    private const string PasswordRuleMessage = "Use at least 12 characters, and avoid common passwords or your sign-in name.";
    private const string CommonPasswordsResourceName = "MediaEngine.Identity.common-passwords.txt";
    private static readonly FrozenSet<string> CommonPasswords = LoadCommonPasswords();
    private static readonly TimeSpan LockoutDuration = ProfileSecretFormat.LockoutDuration;
    private static readonly TimeSpan RecoveryLifetime = TimeSpan.FromDays(365);
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> sessionIssueLocks = new();
    private readonly SemaphoreSlim bootstrapGate = new(1, 1);
    // A made-up password the unknown-name path checks against, so it costs the same as a wrong password for a real name.
    private readonly Lazy<AccountCredential> decoyCredential = new(() =>
    {
        var decoy = new AccountCredential { Id = Guid.Empty, AccountId = Guid.Empty, Kind = AccountCredentialKind.Password, SecurityStamp = "decoy", CreatedAt = DateTimeOffset.UnixEpoch, UpdatedAt = DateTimeOffset.UnixEpoch };
        decoy.SecretHash = accountPasswordHasher.HashPassword(decoy, $"tuvima:{decoy.Kind}:v1\n{RandomToken(24)}");
        return decoy;
    }, LazyThreadSafetyMode.ExecutionAndPublication);
    private readonly ConcurrentDictionary<Guid, (int Count, DateTimeOffset BlockedUntil)> homeSecondFactorFailures = new();

    // Wrong tries for sign-in names that no enabled password account has, kept in memory only (a restart forgets them). They are
    // paused exactly as a real account's are, so a "paused" reply cannot be used to find out which names exist.
    private const string InvalidNameKey = "\0invalid-name";
    private readonly object unknownNameEvictionGate = new();
    private readonly ConcurrentDictionary<string, (int Failures, DateTimeOffset PausedUntil, DateTimeOffset LastFailureAt)> unknownNameFailures = new(StringComparer.Ordinal);

    /// <summary>
    /// How many unknown names are remembered at once (default 10,000). When the table is full the names whose last wrong try is oldest are forgotten
    /// first, so a flood of made-up names can neither grow memory nor stop a new name from being paused. Settable so tests can keep the table small.
    /// </summary>
    public int MaxTrackedUnknownNames { get; init; } = 10_000;

    private bool UnknownNameIsPaused(string nameKey, DateTimeOffset now) =>
        unknownNameFailures.TryGetValue(nameKey, out var entry) && entry.PausedUntil > now;

    /// <summary>Counts one wrong try for an unknown name; true when this try used up the allowance and paused the name.</summary>
    private bool RecordUnknownNameFailure(string nameKey, DateTimeOffset now)
    {
        if (unknownNameFailures.Count >= MaxTrackedUnknownNames && !unknownNameFailures.ContainsKey(nameKey))
        {
            // Full: forget the names that were tried longest ago (a batch, so a flood does not scan the table for every new name). The newest
            // names, the ones being guessed now, are always kept and so are always paused.
            lock (unknownNameEvictionGate)
            {
                if (unknownNameFailures.Count >= MaxTrackedUnknownNames)
                {
                    var batch = Math.Max(1, MaxTrackedUnknownNames / 100);
                    foreach (var oldest in unknownNameFailures.OrderBy(pair => pair.Value.LastFailureAt).Take(batch).Select(pair => pair.Key).ToArray())
                    {
                        unknownNameFailures.TryRemove(oldest, out _);
                    }
                }
            }
        }

        var paused = false;
        unknownNameFailures.AddOrUpdate(
            nameKey,
            _ => (1, DateTimeOffset.MinValue, now),
            (_, current) =>
            {
                // Like a real account, the count is not reset when a pause ends: the next wrong try pauses again.
                var failures = current.Failures + 1;
                paused = failures >= MaxFailedAttempts;
                return (failures, paused ? now.Add(LockoutDuration) : DateTimeOffset.MinValue, now);
            });
        return paused;
    }

    public Task<bool> IsAdministratorConfiguredAsync(CancellationToken ct = default) =>
        identities.IsAdministratorBootstrapCompletedAsync(ct);

    public Task<SessionIssueResult> BootstrapAdministratorAsync(string signInName, string password, string displayName, string deviceId, string deviceName, string client, CancellationToken ct = default, string? pin = null, string ingress = ClientIngress.Remote) =>
        BootstrapCoreAsync(signInName, password, displayName, deviceId, deviceName, client, pin, ingress, ct);

    /// <summary>
    /// Desktop "use on this computer" start: the administrator has a name but no password, so the account works only on
    /// this computer until it is secured. The session is issued from this computer.
    /// </summary>
    public Task<SessionIssueResult> BootstrapThisComputerAdministratorAsync(string signInName, string displayName, string deviceId, string deviceName, string client, CancellationToken ct = default, string? pin = null) =>
        BootstrapCoreAsync(signInName, null, displayName, deviceId, deviceName, client, pin, ClientIngress.ThisComputer, ct);

    public async Task<SessionIssueResult?> SignInThisComputerAccountAsync(string deviceId, string deviceName, string client, string? clientIngress = null, CancellationToken ct = default)
    {
        var account = await FindThisComputerAccountAsync(ct).ConfigureAwait(false);
        if (account is null)
        {
            return null;
        }

        // Signing in without a password works on the computer that runs Tuvima and on the home network (phones, TVs),
        // and never from outside it: anything not clearly local is refused.
        var requested = clientIngress ?? ClientIngress.ThisComputer;
        var profile = await OwnProfileAsync(account.Id, ct).ConfigureAwait(false);
        if (!ClientIngress.IsOnLocalNetwork(requested))
        {
            // Refused, and kept in the outside sign-in history so the administrator can see someone tried.
            await identities.WriteOutsideSignInAsync(account.Id, profile.Id, null, false, ClientIngress.ParseCurrent(requested), ThisComputerMethod, UtcNow, ct).ConfigureAwait(false);
            return null;
        }

        var ingress = ClientIngress.Parse(requested);

        var issued = await IssueSignInSessionAsync(account, profile, ThisComputerStamp, ThisComputerMethod, deviceId, deviceName, client, ingress, ct).ConfigureAwait(false);
        await AuditAsync(account.Id, profile.Id, issued.Session.Id, "login_this_computer", true, null, ct).ConfigureAwait(false);
        return issued;
    }

    public async Task<string?> GetThisComputerAccountNameAsync(CancellationToken ct = default)
    {
        var account = await FindThisComputerAccountAsync(ct).ConfigureAwait(false);
        return account is null ? null : (await OwnProfileAsync(account.Id, ct).ConfigureAwait(false)).DisplayName;
    }

    private async Task<Account?> FindThisComputerAccountAsync(CancellationToken ct) =>
        (await accounts.GetAllAsync(ct).ConfigureAwait(false))
            .Where(account => account.IsEnabled && account.IsThisComputerOnly)
            .OrderBy(account => account.CreatedAt)
            .FirstOrDefault();

    private async Task<SessionIssueResult> BootstrapCoreAsync(string signInName, string? password, string displayName, string deviceId, string deviceName, string client, string? pin, string ingress, CancellationToken ct)
    {
        var withPassword = password is not null;
        await bootstrapGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (await identities.IsAdministratorBootstrapCompletedAsync(ct).ConfigureAwait(false))
            {
                throw new InvalidOperationException("The administrator has already been configured.");
            }

            if (withPassword)
            {
                ValidatePassword(password!);
            }

            if (!string.IsNullOrEmpty(pin))
            {
                ValidatePin(pin);
            }

            // Every sign-in has a name (the one typed in setup); a this-computer account has no password until it is secured.
            var cleanName = SignInNameRules.Clean(signInName);
            var normalizedName = SignInNameRules.Normalize(cleanName);
            if (withPassword)
            {
                RejectPasswordMatchingIdentity(password!, cleanName, displayName);
            }

            var profile = await profiles.GetByIdAsync(Profile.SeedProfileId, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The seeded administrator profile is unavailable.");
            profile.DisplayName = string.IsNullOrWhiteSpace(displayName) ? "Administrator" : displayName.Trim();
            if (!await profiles.UpdateAsync(profile, ct).ConfigureAwait(false))
            {
                throw new InvalidOperationException("The administrator profile could not be updated.");
            }

            var now = UtcNow;
            var account = new Account { Id = Account.SeedAccountId, SignInName = cleanName, NormalizedSignInName = normalizedName, IsEnabled = true, AuthorizationVersion = 1, CreatedAt = now, UpdatedAt = now, ProfileId = profile.Id };
            if (!withPassword)
            {
                account.MarkThisComputerOnly();
            }

            // The first start: the Owner profile becomes the server administrator's (in a household made for it) and sees every area.
            await accounts.CreateUserAsync(account,
                new NewUserPlacement(SetUpProfile: true, IsServerAdministrator: true),
                ct: ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(pin))
            {
                await SetProfilePinAsync(profile.Id, pin, ct).ConfigureAwait(false);
            }

            if (!withPassword)
            {
                // No password and so no recovery codes: the account is reachable only from this computer.
                var local = await IssueSessionAsync(account, profile, ThisComputerStamp, ThisComputerMethod, deviceId, deviceName, client, ClientIngress.ThisComputer, ct).ConfigureAwait(false);
                await AuditAsync(account.Id, profile.Id, local.Session.Id, "administrator_bootstrap_this_computer", true, null, ct).ConfigureAwait(false);
                return local;
            }

            var credential = NewAccountCredential(account.Id, password!);
            await identities.UpsertAccountCredentialAsync(credential, ct).ConfigureAwait(false);
            var codes = await ReplaceRecoveryCodesAsync(account.Id, ct).ConfigureAwait(false);
            // First-run setup happens before anyone could have switched outside access on, so it is not held to that switch.
            var issued = await IssueSignInSessionAsync(account, profile, credential.SecurityStamp, "Password", deviceId, deviceName, client, ingress, ct, duringSetup: true).ConfigureAwait(false);
            await AuditAsync(account.Id, profile.Id, issued.Session.Id, "administrator_bootstrap", true, null, ct).ConfigureAwait(false);
            return issued with { RecoveryCodes = codes };
        }
        finally
        {
            bootstrapGate.Release();
        }
    }

    public async Task<AuthenticationAttemptResult> AuthenticatePasswordAsync(string signInName, string password, string deviceId, string deviceName, string client, CancellationToken ct = default, string ingress = ClientIngress.Remote)
    {
        Account? account;
        var nameKey = InvalidNameKey;
        try
        {
            nameKey = SignInNameRules.Normalize(signInName);
            account = await accounts.GetByNormalizedSignInNameAsync(nameKey, ct).ConfigureAwait(false);
        }
        catch (ArgumentException) { account = null; }
        var credential = account is null ? null : await identities.GetAccountCredentialAsync(account.Id, AccountCredentialKind.Password, ct).ConfigureAwait(false);
        return await AuthenticateAccountAsync(account, credential, nameKey, password, deviceId, deviceName, client, ingress, ct).ConfigureAwait(false);
    }

    public async Task<SessionIssueResult> CreateExternalSessionAsync(Guid accountId, string provider, string deviceId, string deviceName, string client, CancellationToken ct = default, string ingress = ClientIngress.Remote, bool securedByTuvimaId = false)
    {
        var account = await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false) ?? throw new KeyNotFoundException($"Account '{accountId}' was not found.");
        var profile = await OwnProfileAsync(account.Id, ct).ConfigureAwait(false);
        var issued = await IssueSignInSessionAsync(account, profile, $"external:{provider.Trim().ToLowerInvariant()}", "Oidc", deviceId, deviceName, client, ingress, ct, securedByTuvimaId: securedByTuvimaId).ConfigureAwait(false);
        await AuditAsync(account.Id, profile.Id, issued.Session.Id, "login_oidc", true, provider, ct).ConfigureAwait(false);
        return issued;
    }

    public async Task<SessionIssueResult> CreatePasskeySessionAsync(Guid accountId, string deviceId, string deviceName, string client, CancellationToken ct = default, string ingress = ClientIngress.Remote)
    {
        var account = await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false) ?? throw new KeyNotFoundException("Account was not found.");
        var profile = await OwnProfileAsync(accountId, ct).ConfigureAwait(false);
        var issued = await IssueSignInSessionAsync(account, profile, "passkey", "Passkey", deviceId, deviceName, client, ingress, ct).ConfigureAwait(false);
        await AuditAsync(account.Id, profile.Id, issued.Session.Id, "login_passkey", true, null, ct).ConfigureAwait(false); return issued;
    }

    public async Task<InvitationPreview?> PreviewInvitationAsync(string code, CancellationToken ct = default)
    {
        if (InvitationCode.Normalize(code) is not { } normalized)
        {
            return null;
        }

        var invitation = await accounts.GetActiveInvitationAsync(InvitationCode.Hash(normalized), UtcNow, ct).ConfigureAwait(false);
        var account = invitation is null ? null : await accounts.GetByIdAsync(invitation.AccountId, ct).ConfigureAwait(false);
        if (invitation is null || account is null || !account.IsEnabled || string.IsNullOrWhiteSpace(account.SignInName)
            || await identities.GetAccountCredentialAsync(account.Id, AccountCredentialKind.Password, ct).ConfigureAwait(false) is not null)
        {
            return null;
        }

        return new InvitationPreview(account.SignInName, invitation.ExpiresAt);
    }

    public async Task SetTemporaryPasswordAsync(Guid accountId, string password, DateTimeOffset expiresAt, bool mustChange = true, CancellationToken ct = default)
    {
        var account = await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false) ?? throw new KeyNotFoundException("Account not found.");
        if (account.IsThisComputerOnly)
        {
            throw new InvalidOperationException("This account works only on this computer. Add a password of its own first.");
        }

        ValidatePassword(password);
        await RejectPasswordMatchingAccountAsync(accountId, password, ct).ConfigureAwait(false);
        var credential = await identities.GetAccountCredentialAsync(accountId, AccountCredentialKind.Password, ct).ConfigureAwait(false);
        if (credential is null)
        {
            credential = NewAccountCredential(accountId, password);
        }
        else
        {
            credential.SecretHash = Hash(credential, password); credential.SecurityStamp = NewSecurityStamp(); credential.UpdatedAt = UtcNow; credential.FailedAttemptCount = 0; credential.LockedUntil = null;
        }

        await identities.UpsertAccountCredentialAsync(credential, ct).ConfigureAwait(false);
        await accounts.SetTemporaryPasswordStateAsync(accountId, mustChange, mustChange ? expiresAt : null, UtcNow, ct).ConfigureAwait(false);
        var eventType = mustChange ? "temporary_password_set" : "password_set_by_administrator";
        await identities.RevokeAccountSessionsAsync(accountId, UtcNow, eventType, null, ct).ConfigureAwait(false);
        await AuditAsync(accountId, null, null, eventType, true, null, ct).ConfigureAwait(false);
    }

    public async Task<SessionIssueResult> ChangeTemporaryPasswordAsync(Guid accountId, string currentPassword, string newPassword, string deviceId, string deviceName, string client, CancellationToken ct = default, string ingress = ClientIngress.Remote)
    {
        var account = await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false) ?? throw new UnauthorizedAccessException("The session is no longer valid.");
        if (!account.MustChangePassword)
        {
            throw new InvalidOperationException("This account does not have a temporary password.");
        }

        if (account.IsTemporaryPasswordExpired(UtcNow))
        {
            throw new UnauthorizedAccessException(TemporaryPasswordPolicy.ExpiredMessage);
        }

        ValidatePassword(newPassword);
        var credential = await identities.GetAccountCredentialAsync(accountId, AccountCredentialKind.Password, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("This account does not have a local password.");
        if (!Verify(credential, currentPassword, out _))
        {
            throw new UnauthorizedAccessException("The current password is incorrect.");
        }

        if (string.Equals(currentPassword, newPassword, StringComparison.Ordinal))
        {
            throw new ArgumentException("Choose a password that is different from the temporary one.");
        }

        await RejectPasswordMatchingAccountAsync(accountId, newPassword, ct).ConfigureAwait(false);
        credential.SecretHash = Hash(credential, newPassword); credential.SecurityStamp = NewSecurityStamp(); credential.UpdatedAt = UtcNow; credential.FailedAttemptCount = 0; credential.LockedUntil = null;
        await identities.UpsertAccountCredentialAsync(credential, ct).ConfigureAwait(false);
        await accounts.SetTemporaryPasswordStateAsync(accountId, false, null, UtcNow, ct).ConfigureAwait(false);
        await identities.RevokeAccountSessionsAsync(accountId, UtcNow, "password_changed", null, ct).ConfigureAwait(false);

        var refreshed = await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false) ?? account;
        var profile = await OwnProfileAsync(accountId, ct).ConfigureAwait(false);
        var issued = await IssueSignInSessionAsync(refreshed, profile, credential.SecurityStamp, "Password", deviceId, deviceName, client, ingress, ct).ConfigureAwait(false);
        await AuditAsync(accountId, profile.Id, issued.Session.Id, "temporary_password_changed", true, null, ct).ConfigureAwait(false);
        return issued;
    }

    public async Task<SessionIssueResult> AcceptInvitationAsync(string code, string password, string deviceId, string deviceName, string client, CancellationToken ct = default, string ingress = ClientIngress.Remote)
    {
        ValidatePassword(password);
        if (InvitationCode.Normalize(code) is not { } normalizedCode)
        {
            throw new UnauthorizedAccessException("The invitation is invalid or expired.");
        }

        var invitation = await accounts.GetActiveInvitationAsync(InvitationCode.Hash(normalizedCode), UtcNow, ct).ConfigureAwait(false) ?? throw new UnauthorizedAccessException("The invitation is invalid or expired.");
        var account = await accounts.GetByIdAsync(invitation.AccountId, ct).ConfigureAwait(false) ?? throw new UnauthorizedAccessException("The invitation is invalid or expired.");
        if (!account.IsEnabled || await identities.GetAccountCredentialAsync(account.Id, AccountCredentialKind.Password, ct).ConfigureAwait(false) is not null)
        {
            throw new UnauthorizedAccessException("The invitation is invalid or expired.");
        }

        // With away-from-home access off, an invitation opened from outside is turned away before its code is used up.
        RefuseOutsideWhileOff(ingress);

        // An invitation never hands out server administration from outside the home network: that sign-in is set up at home.
        // Refused before the code is used up, with the same words as any other bad code.
        if (ClientIngress.ParseCurrent(ingress) == ClientIngress.Remote
            && await OwnProfileAsync(account.Id, ct).ConfigureAwait(false) is { IsServerAdministrator: true })
        {
            throw new UnauthorizedAccessException("The invitation is invalid or expired.");
        }

        await RejectPasswordMatchingAccountAsync(account.Id, password, ct).ConfigureAwait(false);
        if (!await accounts.ConsumeInvitationAsync(invitation.Id, UtcNow, ct).ConfigureAwait(false))
        {
            throw new UnauthorizedAccessException("The invitation is invalid or expired.");
        }

        var credential = NewAccountCredential(account.Id, password); await identities.UpsertAccountCredentialAsync(credential, ct).ConfigureAwait(false);
        var profile = await OwnProfileAsync(account.Id, ct).ConfigureAwait(false); var issued = await IssueSignInSessionAsync(account, profile, credential.SecurityStamp, "Password", deviceId, deviceName, client, ingress, ct).ConfigureAwait(false);
        await AuditAsync(account.Id, profile.Id, issued.Session.Id, "invitation_accepted", true, null, ct).ConfigureAwait(false); return issued;
    }

    public async Task<InvitationTarget?> FindInvitationAsync(string code, CancellationToken ct = default)
    {
        if (InvitationCode.Normalize(code) is not { } normalized)
        {
            return null;
        }

        var invitation = await accounts.GetActiveInvitationAsync(InvitationCode.Hash(normalized), UtcNow, ct).ConfigureAwait(false);
        var account = invitation is null ? null : await accounts.GetByIdAsync(invitation.AccountId, ct).ConfigureAwait(false);
        if (invitation is null || account is null || !account.IsEnabled || string.IsNullOrWhiteSpace(account.SignInName)
            || await identities.GetAccountCredentialAsync(account.Id, AccountCredentialKind.Password, ct).ConfigureAwait(false) is not null)
        {
            return null;
        }

        return new InvitationTarget(account.Id, invitation.ExpiresAt);
    }

    public async Task<SessionIssueResult> AcceptInvitationExternallyAsync(
        string code,
        string provider,
        Func<Guid, CancellationToken, Task<Guid>> linkAsync,
        Func<Guid, CancellationToken, Task> unlinkAsync,
        string deviceId,
        string deviceName,
        string client,
        CancellationToken ct = default,
        string ingress = ClientIngress.Remote)
    {
        ArgumentNullException.ThrowIfNull(linkAsync);
        ArgumentNullException.ThrowIfNull(unlinkAsync);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        if (InvitationCode.Normalize(code) is not { } normalizedCode)
        {
            throw new UnauthorizedAccessException("The invitation is invalid or expired.");
        }

        var invitation = await accounts.GetActiveInvitationAsync(InvitationCode.Hash(normalizedCode), UtcNow, ct).ConfigureAwait(false) ?? throw new UnauthorizedAccessException("The invitation is invalid or expired.");
        var account = await accounts.GetByIdAsync(invitation.AccountId, ct).ConfigureAwait(false) ?? throw new UnauthorizedAccessException("The invitation is invalid or expired.");
        if (!account.IsEnabled || string.IsNullOrWhiteSpace(account.SignInName)
            || await identities.GetAccountCredentialAsync(account.Id, AccountCredentialKind.Password, ct).ConfigureAwait(false) is not null)
        {
            // The same test FindInvitationAsync makes, so a code the begin step turns away is turned away here too.
            throw new UnauthorizedAccessException("The invitation is invalid or expired.");
        }

        // The same refusals as accepting with a password, and the one the session door would make, all before anything changes: a refused
        // person must not leave a used-up invitation or a link behind.
        RefuseOutsideWhileOff(ingress);
        var outside = !ClientIngress.IsOnLocalNetwork(ingress);
        if (ClientIngress.ParseCurrent(ingress) == ClientIngress.Remote
            && await OwnProfileAsync(account.Id, ct).ConfigureAwait(false) is { IsServerAdministrator: true })
        {
            throw new UnauthorizedAccessException("The invitation is invalid or expired.");
        }

        var tuvimaId = string.Equals(provider.Trim(), TuvimaIdSignIn.Provider, StringComparison.OrdinalIgnoreCase);
        if (outside && (account.IsThisComputerOnly || !await IsSecuredForOutsideAsync(account.Id, tuvimaId, ct).ConfigureAwait(false)))
        {
            throw new OutsideSignInRefusedException();
        }

        // Link first, use the code up second: a link that fails (for example the household already has another Tuvima ID, or another request linked
        // the same one a moment ago) burns nothing.
        var linkId = await linkAsync(account.Id, ct).ConfigureAwait(false);

        // From here on the link exists, so using the code up and any undo run with CancellationToken.None: a request that is abandoned half way must
        // never leave a link behind that nobody was let in with.
        bool consumed;
        try
        {
            consumed = await accounts.ConsumeInvitationAsync(invitation.Id, UtcNow, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Any failure of using the code up takes the link back, then the failure goes on to the caller unchanged.
            await unlinkAsync(linkId, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        if (!consumed)
        {
            // Another request used this code up between the check and now: take the link back, so the code never gives two people the account.
            await unlinkAsync(linkId, CancellationToken.None).ConfigureAwait(false);
            throw new UnauthorizedAccessException("The invitation is invalid or expired.");
        }

        var issued = await CreateExternalSessionAsync(account.Id, provider, deviceId, deviceName, client, ct, ingress, securedByTuvimaId: tuvimaId).ConfigureAwait(false);
        await AuditAsync(account.Id, issued.Profile.Id, issued.Session.Id, "invitation_accepted", true, provider, ct).ConfigureAwait(false);
        return issued;
    }

    public async Task<SessionValidationResult?> ValidateSessionAsync(string plaintextToken, bool touch = true, CancellationToken ct = default, string? currentIngress = null)
    {
        if (string.IsNullOrWhiteSpace(plaintextToken))
        {
            return null;
        }

        var now = UtcNow;
        var session = await identities.GetSessionByTokenHashAsync(HashToken(plaintextToken), ct).ConfigureAwait(false);
        if (session is null || !session.IsActive(now))
        {
            return null;
        }

        // A session made at home only works from home. The session stays valid (it works again back at home).
        // A null currentIngress means an internal, already-admitted caller that does not carry a request origin.
        if (currentIngress is not null && !ClientIngress.SessionMayContinue(session.IssuedIngress, currentIngress))
        {
            return null;
        }

        // While away-from-home access is off, nothing is served to a request that is clearly from outside (not merely "not known
        // to be home": a Docker bridge or Tailscale address can be someone at home), and a session that was signed in from
        // outside is ended the moment it is seen (the config is only read for those two cases, never on a home request).
        var clearlyOutside = ClientIngress.IsClearlyOutside(currentIngress);
        if ((clearlyOutside || session.IssuedIngress == ClientIngress.Remote) && !IsOutsideAccessOn())
        {
            if (session.IssuedIngress == ClientIngress.Remote)
            {
                await RevokeSessionAsync(session.Id, OutsideAccessOffReason, ct).ConfigureAwait(false);
            }

            return null;
        }

        var account = await accounts.GetByIdAsync(session.AccountId, ct).ConfigureAwait(false);
        var active = await profiles.GetByIdAsync(session.ActiveProfileId, ct).ConfigureAwait(false);
        if (account is null || !account.IsEnabled || active is null || !await accounts.HasProfileAccessAsync(account.Id, active.Id, ct).ConfigureAwait(false))
        {
            return null;
        }

        // An account that has no password yet works only on this computer, never from the home network.
        // Callers that do not say where the request came from count as outside for this kind of account.
        var effectiveIngress = currentIngress ?? (account.IsThisComputerOnly ? ClientIngress.Remote : null);
        if (effectiveIngress is not null && !ClientIngress.SessionMayContinue(session.IssuedIngress, effectiveIngress, account.IsThisComputerOnly))
        {
            return null;
        }

        // One shared list (SessionIntegrity): a temporary password that has run out, a retired sign-in method, or a password
        // changed since the session started takes the session with it. Signed-in cast grants use the same check.
        if (!await SessionIntegrity.HoldsAsync(identities, session, account, now, ct).ConfigureAwait(false))
        {
            return null;
        }

        if (touch && session.FirstUsedAt is null)
        {
            // The first use is recorded at once (past the one-minute throttle) so the sign-in limit can tell a session in use from a fresh one.
            await identities.MarkSessionFirstUsedAsync(session.Id, now, ct).ConfigureAwait(false);
            session.FirstUsedAt = now;
            session.LastSeenAt = now;
        }
        else if (touch && now - session.LastSeenAt >= TimeSpan.FromMinutes(1))
        {
            await identities.TouchSessionAsync(session.Id, now, ct).ConfigureAwait(false);
            session.LastSeenAt = now;
        }
        return new SessionValidationResult(session, account, active, active);
    }

    public Task<IReadOnlyList<AuthSession>> GetSessionsAsync(Guid accountId, CancellationToken ct = default) => identities.GetSessionsAsync(accountId, ct);

    public async Task<bool> RevokeSessionAsync(Guid sessionId, string reason, CancellationToken ct = default)
    {
        var session = await identities.GetSessionByIdAsync(sessionId, ct).ConfigureAwait(false);
        var revoked = await identities.RevokeSessionAsync(sessionId, UtcNow, SanitizeReason(reason), ct).ConfigureAwait(false);
        if (revoked)
        {
            await accounts.ClearAdminUnlockAsync(sessionId, ct).ConfigureAwait(false);
            await AuditAsync(session?.AccountId, session?.ActiveProfileId, sessionId,
                "session_revoked", true, reason, ct).ConfigureAwait(false);
        }
        return revoked;
    }

    public async Task<int> RevokeOtherSessionsAsync(Guid accountId, Guid currentSessionId, string reason, CancellationToken ct = default)
    {
        var now = UtcNow;
        var otherSessions = (await identities.GetSessionsAsync(accountId, ct).ConfigureAwait(false))
            .Where(session => session.Id != currentSessionId && session.RevokedAt is null)
            .ToArray();
        var activeRevoked = otherSessions.Count(session => session.IsActive(now));
        await identities.RevokeAccountSessionsAsync(
            accountId, now, SanitizeReason(reason), currentSessionId, ct).ConfigureAwait(false);
        foreach (var sessionId in otherSessions.Select(session => session.Id))
        {
            await accounts.ClearAdminUnlockAsync(sessionId, ct).ConfigureAwait(false);
        }
        await AuditAsync(accountId, null, currentSessionId, "other_sessions_revoked", true,
            activeRevoked.ToString(System.Globalization.CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
        return activeRevoked;
    }

    public async Task ChangePasswordAsync(Guid accountId, string newPassword, Guid? currentSessionId = null, CancellationToken ct = default)
    {
        ValidatePassword(newPassword);
        var credential = await identities.GetAccountCredentialAsync(accountId, AccountCredentialKind.Password, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("This account does not have a local password.");

        await RejectPasswordMatchingAccountAsync(accountId, newPassword, ct).ConfigureAwait(false);

        // Other sessions are explicitly revoked below. Retaining this stamp keeps the deliberately
        // preserved current password session valid on its next validation.
        credential.SecretHash = Hash(credential, newPassword); credential.UpdatedAt = UtcNow; credential.FailedAttemptCount = 0; credential.LockedUntil = null;
        await identities.UpsertAccountCredentialAsync(credential, ct).ConfigureAwait(false);
        // The stamp is kept for the current session, so end any half-finished two-step sign-in explicitly.
        await identities.InvalidateTwoStepChallengesAsync(accountId, ct).ConfigureAwait(false);
        await ClearTemporaryPasswordAsync(accountId, ct).ConfigureAwait(false);
        await identities.RevokeAccountSessionsAsync(accountId, UtcNow, "password_changed", currentSessionId, ct).ConfigureAwait(false);
        await AuditAsync(accountId, null, currentSessionId, "password_changed", true, null, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> ResetPasswordWithRecoveryCodeAsync(string signInName, string recoveryCode, string newPassword, CancellationToken ct = default)
    {
        ValidatePassword(newPassword);
        // A blank or unknown name gets the same answer as a wrong recovery code.
        if (string.IsNullOrWhiteSpace(signInName))
        {
            throw InvalidRecovery();
        }

        var account = await accounts.GetByNormalizedSignInNameAsync(SignInNameRules.Normalize(signInName), ct).ConfigureAwait(false) ?? throw InvalidRecovery();
        var credential = await identities.GetAccountCredentialAsync(account.Id, AccountCredentialKind.Password, ct).ConfigureAwait(false) ?? throw InvalidRecovery();
        await RejectPasswordMatchingAccountAsync(account.Id, newPassword, ct).ConfigureAwait(false);
        var code = await identities.GetActiveRecoveryCodeAsync(account.Id, HashToken(NormalizeRecoveryCode(recoveryCode)), UtcNow, ct).ConfigureAwait(false) ?? throw InvalidRecovery();
        if (!await identities.ConsumeRecoveryCodeAsync(code.Id, UtcNow, ct).ConfigureAwait(false))
        {
            throw InvalidRecovery();
        }

        await ReplacePasswordAsync(account.Id, credential, newPassword, "password_recovered", ct).ConfigureAwait(false);
        return await ReplaceRecoveryCodesAsync(account.Id, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> ResetAdministratorPasswordFromHostAsync(string signInName, string newPassword, CancellationToken ct = default)
    {
        ValidatePassword(newPassword);
        Account? account;
        try { account = await accounts.GetByNormalizedSignInNameAsync(SignInNameRules.Normalize(signInName), ct).ConfigureAwait(false); }
        catch (ArgumentException) { account = null; }
        // The caller holds administrator access to the computer that hosts Library, so the reason a reset is refused can be said plainly.
        if (account is null)
        {
            throw new UnauthorizedAccessException("No account has that sign-in name. Check the spelling; capital letters and extra spaces do not matter.");
        }

        if (await profiles.GetByIdAsync(account.ProfileId, ct).ConfigureAwait(false) is not { IsServerAdministrator: true })
        {
            throw new UnauthorizedAccessException("That account is not a server administrator. Reset its password from Settings > Security as an administrator.");
        }

        if (account.IsThisComputerOnly)
        {
            throw new UnauthorizedAccessException("That administrator works only on this computer and has no password to reset. Add a password from Settings > Security.");
        }

        // An administrator who signs in with a passkey only and lost it has no password yet; this gives the account one.
        var credential = await identities.GetAccountCredentialAsync(account.Id, AccountCredentialKind.Password, ct).ConfigureAwait(false)
            ?? NewAccountCredential(account.Id, newPassword);
        await RejectPasswordMatchingAccountAsync(account.Id, newPassword, ct).ConfigureAwait(false);
        await ReplacePasswordAsync(account.Id, credential, newPassword, "host_administrator_password_reset", ct).ConfigureAwait(false);
        return await ReplaceRecoveryCodesAsync(account.Id, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> RegenerateRecoveryCodesAsync(Guid accountId, CancellationToken ct = default)
    {
        _ = await identities.GetAccountCredentialAsync(accountId, AccountCredentialKind.Password, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("This account does not have a local password.");

        var codes = await ReplaceRecoveryCodesAsync(accountId, ct).ConfigureAwait(false);
        await AuditAsync(accountId, null, null, "recovery_codes_regenerated", true, null, ct).ConfigureAwait(false);
        return codes;
    }

    public async Task ValidateSecureThisComputerAccountAsync(Guid accountId, string? password, CancellationToken ct = default)
    {
        var account = await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false) ?? throw new KeyNotFoundException("Account was not found.");
        if (!account.IsThisComputerOnly)
        {
            throw new InvalidOperationException("This account is already secured.");
        }

        if (!string.IsNullOrEmpty(password))
        {
            ValidatePassword(password);
            await RejectPasswordMatchingAccountAsync(accountId, password, ct).ConfigureAwait(false);
        }
    }

    public async Task<SessionIssueResult> SecureThisComputerAccountAsync(Guid accountId, string? password, bool hasPasskey, string deviceId, string deviceName, string client, CancellationToken ct = default)
    {
        var withPassword = !string.IsNullOrEmpty(password);
        if (!withPassword && !hasPasskey)
        {
            throw new InvalidOperationException("Add a password or a passkey to secure this account.");
        }

        // Everything that can be refused is checked before anything is changed.
        await ValidateSecureThisComputerAccountAsync(accountId, password, ct).ConfigureAwait(false);
        var account = await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false) ?? throw new KeyNotFoundException("Account was not found.");

        var profile = await OwnProfileAsync(accountId, ct).ConfigureAwait(false);
        AccountCredential? credential = null;
        if (withPassword)
        {
            credential = NewAccountCredential(accountId, password!);
            await identities.UpsertAccountCredentialAsync(credential, ct).ConfigureAwait(false);
        }

        // Recovery codes are returned once, whichever sign-in method was added.
        var codes = await ReplaceRecoveryCodesAsync(accountId, ct).ConfigureAwait(false);

        // The account keeps its id, profiles, history, favourites and library access; only the limit is lifted.
        account.ClearThisComputerOnly();
        account.UpdatedAt = UtcNow;
        if (!await accounts.UpdateAsync(account, ct).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The account could not be updated.");
        }

        // The session that carried the no-password sign-in ends; the person continues on a normal one.
        await identities.RevokeAccountSessionsAsync(accountId, UtcNow, "account_secured", null, ct).ConfigureAwait(false);
        var issued = await IssueSessionAsync(account, profile,
            credential?.SecurityStamp ?? "passkey", withPassword ? "Password" : "Passkey",
            deviceId, deviceName, client, ClientIngress.ThisComputer, ct).ConfigureAwait(false);
        await AuditAsync(accountId, profile.Id, issued.Session.Id, "account_secured", true, withPassword ? "password" : "passkey", ct).ConfigureAwait(false);
        return issued with { RecoveryCodes = codes };
    }

    public async Task<bool> IsRecentlyAuthenticatedAsync(Guid sessionId, CancellationToken ct = default)
    {
        var now = UtcNow;
        var session = await identities.GetSessionByIdAsync(sessionId, ct).ConfigureAwait(false);
        if (session is null || !session.IsActive(now))
        {
            return false;
        }

        // A this-computer sign-in has no password to ask for. Session validation already refuses it from anywhere else.
        return session.AuthenticationMethod.Equals(ThisComputerMethod, StringComparison.OrdinalIgnoreCase)
            || RecentSignIn.IsRecent(session.AuthenticatedAt, now);
    }

    public async Task<bool> ConfirmWithPasswordAsync(Guid accountId, Guid sessionId, string password, CancellationToken ct = default, string? twoStepCode = null)
    {
        var credential = await identities.GetAccountCredentialAsync(accountId, AccountCredentialKind.Password, ct).ConfigureAwait(false);
        var session = await identities.GetSessionByIdAsync(sessionId, ct).ConfigureAwait(false);
        if (credential is null || session is null || session.AccountId != accountId || string.IsNullOrEmpty(password))
        {
            return false;
        }

        // Same rule as sign-in: only a session made from outside counts toward, or is blocked by, the lockout.
        var countsTowardLockout = true; // Account lockout applies wherever the attempt comes from.
        var now = UtcNow;
        if (countsTowardLockout && credential.LockedUntil is { } until && until > now)
        {
            return false;
        }

        if (!Verify(credential, password, out _))
        {
            if (countsTowardLockout)
            {
                var failures = credential.FailedAttemptCount + 1;
                DateTimeOffset? locked = failures >= MaxFailedAttempts ? now.Add(LockoutDuration) : null;
                await identities.UpdateAccountCredentialAttemptAsync(credential.Id, failures, locked, null, ct).ConfigureAwait(false);
            }

            await AuditAsync(accountId, null, sessionId, "confirm_its_you_failed", false, "Password", ct).ConfigureAwait(false);
            return false;
        }

        // With two-step codes on, the password alone is not enough to prove it is them.
        if (await identities.GetAccountTwoStepAsync(accountId, ct).ConfigureAwait(false) is { IsEnabled: true } twoStep)
        {
            if (SecondFactorBackedOff(accountId, countsTowardLockout) || !await VerifySecondFactorAsync(accountId, twoStep, twoStepCode, ct).ConfigureAwait(false))
            {
                await RecordSecondFactorFailureAsync(credential, countsTowardLockout, sessionId, ct).ConfigureAwait(false);
                return false;
            }
        }

        if (countsTowardLockout && credential.FailedAttemptCount > 0)
        {
            await identities.UpdateAccountCredentialAttemptAsync(credential.Id, 0, null, now, ct).ConfigureAwait(false);
        }

        return await ConfirmSessionAsync(accountId, sessionId, "Password", ct).ConfigureAwait(false);
    }

    public async Task<bool> ConfirmSessionAsync(Guid accountId, Guid sessionId, string method, CancellationToken ct = default)
    {
        var session = await identities.GetSessionByIdAsync(sessionId, ct).ConfigureAwait(false);
        if (session is null || session.AccountId != accountId || !session.IsActive(UtcNow))
        {
            return false;
        }

        var marked = await identities.MarkSessionAuthenticatedAsync(sessionId, UtcNow, ct).ConfigureAwait(false);
        if (marked)
        {
            await AuditAsync(accountId, null, sessionId, "confirm_its_you", true, method, ct).ConfigureAwait(false);
        }

        return marked;
    }

    public async Task<bool> IsTwoStepEnabledAsync(Guid accountId, CancellationToken ct = default) =>
        await identities.GetAccountTwoStepAsync(accountId, ct).ConfigureAwait(false) is { IsEnabled: true };

    public async Task<TwoStepEnrollment> BeginTwoStepSetupAsync(Guid accountId, CancellationToken ct = default)
    {
        var protector = twoStepSecrets ?? throw new InvalidOperationException("Two-step codes are not available on this server.");
        var account = await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false) ?? throw new KeyNotFoundException("Account was not found.");
        if (await identities.GetAccountCredentialAsync(accountId, AccountCredentialKind.Password, ct).ConfigureAwait(false) is null)
        {
            // Passkey and linked-account sign-ins never ask for a code, so there would be nothing to protect.
            throw new InvalidOperationException("Add a password before turning on two-step codes.");
        }

        if (await identities.GetAccountTwoStepAsync(accountId, ct).ConfigureAwait(false) is { IsEnabled: true })
        {
            throw new InvalidOperationException("Two-step codes are already on.");
        }

        var secret = TotpGenerator.ToBase32(TotpGenerator.NewSecret());
        if (!await identities.SavePendingAccountTwoStepAsync(accountId, protector.Protect(secret), UtcNow, ct).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Two-step codes are already on.");
        }

        return new TwoStepEnrollment(secret, TotpGenerator.BuildUri(TwoStepIssuer, account.SignInName, secret));
    }

    public async Task<IReadOnlyList<string>> EnableTwoStepAsync(Guid accountId, string code, CancellationToken ct = default)
    {
        var pending = await identities.GetAccountTwoStepAsync(accountId, ct).ConfigureAwait(false);
        if (pending is null || pending.IsEnabled)
        {
            throw new InvalidOperationException("Start setting up two-step codes first.");
        }

        var secret = ReadTwoStepSecret(pending) ?? throw new InvalidOperationException("Start setting up two-step codes again.");
        // lastUsedStep 0: the confirming code is the first code ever used for this key.
        var step = TotpGenerator.Match(secret, code, UtcNow, 0)
            ?? throw new UnauthorizedAccessException("That code didn't match. Check the code in your app and try again.");
        if (!await identities.EnableAccountTwoStepAsync(accountId, step, UtcNow, ct).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Two-step codes are already on.");
        }

        var codes = await ReplaceRecoveryCodesAsync(accountId, ct).ConfigureAwait(false);
        await AuditAsync(accountId, null, null, "two_step_enabled", true, null, ct).ConfigureAwait(false);
        return codes;
    }

    public async Task<bool> DisableTwoStepAsync(Guid accountId, Guid sessionId, string codeOrRecoveryCode, CancellationToken ct = default)
    {
        var twoStep = await identities.GetAccountTwoStepAsync(accountId, ct).ConfigureAwait(false);
        var session = await identities.GetSessionByIdAsync(sessionId, ct).ConfigureAwait(false);
        if (twoStep is not { IsEnabled: true } || session is null || session.AccountId != accountId)
        {
            return false;
        }

        // Same rule as sign-in: only a session made from outside counts toward, or is blocked by, the lockout.
        var credential = await identities.GetAccountCredentialAsync(accountId, AccountCredentialKind.Password, ct).ConfigureAwait(false);
        var countsTowardLockout = true; // Account lockout applies wherever the attempt comes from.
        if (countsTowardLockout && credential?.LockedUntil is { } until && until > UtcNow)
        {
            return false;
        }

        if (SecondFactorBackedOff(accountId, countsTowardLockout) || !await VerifySecondFactorAsync(accountId, twoStep, codeOrRecoveryCode, ct).ConfigureAwait(false))
        {
            await RecordSecondFactorFailureAsync(credential, countsTowardLockout, sessionId, ct).ConfigureAwait(false);
            return false;
        }

        await identities.DeleteAccountTwoStepAsync(accountId, ct).ConfigureAwait(false);
        await identities.InvalidateTwoStepChallengesAsync(accountId, ct).ConfigureAwait(false);
        await AuditAsync(accountId, null, sessionId, "two_step_disabled", true, null, ct).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> ResetTwoStepAsync(Guid accountId, string reason, CancellationToken ct = default)
    {
        var had = await identities.DeleteAccountTwoStepAsync(accountId, ct).ConfigureAwait(false);
        await identities.InvalidateTwoStepChallengesAsync(accountId, ct).ConfigureAwait(false);
        if (had)
        {
            await AuditAsync(accountId, null, null, "two_step_reset", true, SanitizeReason(reason), ct).ConfigureAwait(false);
        }

        return had;
    }

    public async Task<bool> ResetTwoStepFromHostAsync(string signInName, CancellationToken ct = default)
    {
        Account? account;
        try { account = await accounts.GetByNormalizedSignInNameAsync(SignInNameRules.Normalize(signInName), ct).ConfigureAwait(false); }
        catch (ArgumentException) { account = null; }
        return account is null
            ? throw new UnauthorizedAccessException("No account has that sign-in name.")
            : await ResetTwoStepAsync(account.Id, "host_two_step_reset", ct).ConfigureAwait(false);
    }

    public async Task<AuthenticationAttemptResult> CompleteTwoStepSignInAsync(string pendingToken, string codeOrRecoveryCode, CancellationToken ct = default, string ingress = ClientIngress.Remote)
    {
        // One answer for every way this can fail, so a guesser learns nothing from it.
        var invalid = new AuthenticationAttemptResult(false, false, "The code or sign-in session is not valid. Start signing in again.", null);
        if (string.IsNullOrWhiteSpace(pendingToken))
        {
            return invalid;
        }

        var now = UtcNow;
        var challenge = await identities.GetActiveTwoStepChallengeAsync(HashToken(pendingToken), now, ct).ConfigureAwait(false);
        if (challenge is null)
        {
            return invalid;
        }

        if (OutsideAccessIsOffFor(ingress))
        {
            return new AuthenticationAttemptResult(false, false, OutsideSignInRefusedException.AccessOffMessage, null);
        }

        if (TuvimaIdOnlyFor(ingress))
        {
            return new AuthenticationAttemptResult(false, false, OutsideSignInRefusedException.TuvimaIdOnlyMessage, null);
        }

        // Compare the place as it really is (this computer, home network or not home), not the folded one that treats
        // every non-local place as home: a code started at home must not finish from outside, or the other way round.
        var currentIngress = ClientIngress.ParseCurrent(ingress);
        if (!string.Equals(challenge.Ingress, currentIngress, StringComparison.Ordinal))
        {
            // The token turned up somewhere other than where the password was entered: it is dead.
            await identities.ConsumeTwoStepChallengeAsync(challenge.Id, now, ct).ConfigureAwait(false);
            await AuditAsync(challenge.AccountId, null, null, "login_two_step_failed", false, "ingress_mismatch", ct).ConfigureAwait(false);
            return invalid;
        }

        var account = await accounts.GetByIdAsync(challenge.AccountId, ct).ConfigureAwait(false);
        var credential = await identities.GetAccountCredentialAsync(challenge.AccountId, AccountCredentialKind.Password, ct).ConfigureAwait(false);
        var twoStep = await identities.GetAccountTwoStepAsync(challenge.AccountId, ct).ConfigureAwait(false);
        // A changed password rotates the stamp, which ends any sign-in that was waiting for its code.
        if (account is null || !account.IsEnabled || credential is null || twoStep is not { IsEnabled: true }
            || !StampMatches(credential.SecurityStamp, challenge.SecurityStamp))
        {
            await identities.ConsumeTwoStepChallengeAsync(challenge.Id, now, ct).ConfigureAwait(false);
            return invalid;
        }

        var countsTowardLockout = true; // Account lockout applies wherever the attempt comes from.
        if (countsTowardLockout && credential.LockedUntil is { } until && until > now)
        {
            return new AuthenticationAttemptResult(false, true, "Too many attempts. Try again later.", null);
        }

        if (SecondFactorBackedOff(challenge.AccountId, countsTowardLockout) || !await VerifySecondFactorAsync(challenge.AccountId, twoStep, codeOrRecoveryCode, ct).ConfigureAwait(false))
        {
            await RecordSecondFactorFailureAsync(credential, countsTowardLockout, null, ct).ConfigureAwait(false);
            if (await identities.RecordTwoStepChallengeFailureAsync(challenge.Id, MaxTwoStepChallengeAttempts, ct).ConfigureAwait(false) >= MaxTwoStepChallengeAttempts)
            {
                await identities.ConsumeTwoStepChallengeAsync(challenge.Id, now, ct).ConfigureAwait(false);
            }

            var locked = countsTowardLockout && credential.LockedUntil is { } lockedUntil && lockedUntil > UtcNow;
            return new AuthenticationAttemptResult(false, locked, "That code didn't work.", null);
        }

        if (!await identities.ConsumeTwoStepChallengeAsync(challenge.Id, now, ct).ConfigureAwait(false))
        {
            return invalid;
        }

        await identities.UpdateAccountCredentialAttemptAsync(credential.Id, countsTowardLockout ? 0 : credential.FailedAttemptCount, countsTowardLockout ? null : credential.LockedUntil, now, ct).ConfigureAwait(false);
        var profile = await OwnProfileAsync(account.Id, ct).ConfigureAwait(false);
        SessionIssueResult issued;
        try { issued = await IssueSignInSessionAsync(account, profile, credential.SecurityStamp, "Password", challenge.DeviceId, challenge.DeviceName, challenge.Client, ClientIngress.ParseCurrent(ingress), ct).ConfigureAwait(false); }
        catch (OutsideSignInRefusedException refused) { return new AuthenticationAttemptResult(false, false, refused.Message, null); }
        await AuditAsync(account.Id, profile.Id, issued.Session.Id, "login_local", true, "Password+TwoStep", ct).ConfigureAwait(false);
        return new AuthenticationAttemptResult(true, false, null, issued);
    }

    public Task<IReadOnlySet<Guid>> GetProfileIdsWithPinAsync(IReadOnlyCollection<Guid> profileIds, CancellationToken ct = default) =>
        identities.GetProfileIdsWithPinAsync(profileIds, ct);

    public Task SetProfilePinAsync(Guid profileId, string? pin, CancellationToken ct = default) => SetProfileSecretAsync(profileId, ProfileCredentialKind.ProfilePin, pin, ct);

    public async Task<SessionValidationResult> SwitchActiveProfileAsync(string sessionToken, Guid targetProfileId, string? pin, CancellationToken ct = default, string? currentIngress = null)
    {
        // The caller says where the request came from, so a session of an account with no password (this computer only)
        // is re-checked from the same place as every other request.
        var current = await ValidateSessionAsync(sessionToken, false, ct, currentIngress).ConfigureAwait(false) ?? throw new UnauthorizedAccessException("The session is no longer valid.");
        if (!await accounts.HasProfileAccessAsync(current.Account.Id, targetProfileId, ct).ConfigureAwait(false))
        {
            throw new UnauthorizedAccessException("This account cannot use that profile.");
        }

        // Everyone, a server administrator included, switches only inside their own household (checked above by the data store).
        var target = await profiles.GetByIdAsync(targetProfileId, ct).ConfigureAwait(false) ?? throw new KeyNotFoundException($"Profile '{targetProfileId}' was not found.");

        // Away from home (spec sign-in-without-email D5), an administrator's profile other than the person's own asks for its PIN: the
        // password they signed in with proves who they are, not that they may act as someone else. An administrator profile with no PIN
        // therefore stays at home until a PIN is set on it, instead of being open to anyone else in the household who signs in from outside.
        // Where the request is comes from the caller (the Dashboard says it for every request); a caller that does not say counts as outside.
        if (!ClientIngress.IsOnLocalNetwork(currentIngress)
            && target.Id != current.Account.ProfileId
            && await accounts.GetActiveProfileAccessAsync(current.Account.Id, target.Id, ct).ConfigureAwait(false) is { IsServerAdministrator: true } or { IsHouseholdAdministrator: true }
            && !await HasProfilePinAsync(target.Id, ct).ConfigureAwait(false))
        {
            throw new UnauthorizedAccessException(AdministratorNeedsPinAwayMessage);
        }

        // Same rule as profile sign-in: only sessions made from outside the home count toward, or are
        // blocked by, the PIN lockout. A session's issuing place is checked on every request by the Dashboard.
        await VerifyProfilePinAsync(target.Id, pin, true, ct).ConfigureAwait(false);

        if (!await identities.UpdateActiveProfileAsync(current.Session.Id, target.Id, ct).ConfigureAwait(false))
        {
            throw new UnauthorizedAccessException("The session is no longer valid.");
        }

        await accounts.ClearAdminUnlockAsync(current.Session.Id, ct).ConfigureAwait(false);
        current.Session.ActiveProfileId = target.Id;
        current.Session.ProfilePending = false;
        await AuditAsync(current.Account.Id, target.Id, current.Session.Id, "active_profile_changed", true, target.Id.ToString("D"), ct).ConfigureAwait(false);
        return new SessionValidationResult(current.Session, current.Account, target, target);
    }

    /// <inheritdoc />
    public async Task<bool> HasProfilePinAsync(Guid profileId, CancellationToken ct = default) =>
        await identities.GetCredentialAsync(profileId, ProfileCredentialKind.ProfilePin, ct).ConfigureAwait(false) is not null;

    /// <inheritdoc />
    public async Task VerifyProfilePinAsync(Guid profileId, string? pin, bool countsTowardLockout, CancellationToken ct = default)
    {
        var credential = await identities.GetCredentialAsync(profileId, ProfileCredentialKind.ProfilePin, ct).ConfigureAwait(false);
        if (credential is not null)
        {
            var now = UtcNow;
            if (countsTowardLockout && credential.LockedUntil is { } until && until > now)
            {
                throw new ProfilePinLockedException();
            }

            if (string.IsNullOrEmpty(pin))
            {
                throw new ProfilePinRequiredException();
            }

            // The attempt is reserved before the guess is checked, in one conditional statement in the data store, so a
            // burst of parallel guesses cannot all see "unlocked": once the limit's worth of attempts is out (or the
            // credential is locked) no row is reserved and the guess is refused without being checked at all.
            int? attempt = null;
            if (countsTowardLockout)
            {
                attempt = await identities.ReserveCredentialAttemptAsync(credential.Id, MaxFailedAttempts, now, ct).ConfigureAwait(false);
                if (attempt is null)
                {
                    // Also turns "limit used up but the lock was never written" (a guess that never finished) into a real, expiring lock.
                    // Not tied to the request: a dropped connection must not leave the limit used up with no lock.
                    await identities.LockExhaustedCredentialAsync(credential.Id, MaxFailedAttempts, now.Add(LockoutDuration), CancellationToken.None).ConfigureAwait(false);
                    throw new ProfilePinLockedException();
                }
            }

            if (!Verify(credential, pin, out _))
            {
                if (attempt is { } counted && counted >= MaxFailedAttempts)
                {
                    // From here on the attempt is already counted, so finishing it (the lock, or the reset below) is
                    // not tied to the request: cancelling the call must not leave a counted guess half done.
                    await identities.LockExhaustedCredentialAsync(credential.Id, MaxFailedAttempts, now.Add(LockoutDuration), CancellationToken.None).ConfigureAwait(false);
                    throw new ProfilePinLockedException();
                }

                throw new ProfilePinRequiredException();
            }

            // A right guess clears the count only while no lock is running; a lock a parallel burst just set is never undone by it.
            if (countsTowardLockout && !await identities.ResetCredentialAttemptsIfUnlockedAsync(credential.Id, now, CancellationToken.None).ConfigureAwait(false))
            {
                throw new ProfilePinLockedException();
            }
        }
    }

    public async Task<bool> ValidateServiceCredentialAsync(string plaintextToken, CancellationToken ct = default) =>
        !string.IsNullOrWhiteSpace(plaintextToken) && await identities.GetServiceCredentialByHashAsync(HashToken(plaintextToken), ct).ConfigureAwait(false) is not null;

    private async Task<AuthenticationAttemptResult> AuthenticateAccountAsync(Account? account, AccountCredential? credential, string nameKey, string secret, string deviceId, string deviceName, string client, string ingress, CancellationToken ct)
    {
        var now = UtcNow;
        // With away-from-home access off, an outside attempt is turned away before the password is looked at, so it tells a guesser nothing.
        if (OutsideAccessIsOffFor(ingress)) { return new(false, false, OutsideSignInRefusedException.AccessOffMessage, null); }
        if (TuvimaIdOnlyFor(ingress)) { return new(false, false, OutsideSignInRefusedException.TuvimaIdOnlyMessage, null); }
        if (account is null || !account.IsEnabled || credential is null)
        {
            // A name nobody has is paused after the same number of wrong tries as a real one, with the same words, and a wrong password
            // for it takes as long to refuse: neither the reply nor its time says whether the name exists.
            if (UnknownNameIsPaused(nameKey, now))
            {
                return new(false, true, "Too many attempts. Try again later.", null);
            }

            Verify(decoyCredential.Value, secret, out _);
            var pausedNow = RecordUnknownNameFailure(nameKey, now);
            await AuditAsync(account?.Id, null, null, "login_failed", false, "unknown_credential", ct).ConfigureAwait(false);
            // The try that uses up the allowance is answered like a real account's: wrong, and now paused.
            return new(false, pausedNow, "Invalid credentials.", null);
        }

        // Only internet attempts count toward, or are blocked by, the lockout; home and
        // this-computer attempts are throttled per client address by the Dashboard instead.
        var countsTowardLockout = true; // Account lockout applies wherever the attempt comes from.
        if (countsTowardLockout && credential.LockedUntil is { } until && until > now)
        {
            return new(false, true, "Too many attempts. Try again later.", null);
        }

        if (!Verify(credential, secret, out var rehash)) { if (!countsTowardLockout) { return new(false, false, "Invalid credentials.", null); } var failures = credential.FailedAttemptCount + 1; DateTimeOffset? locked = failures >= MaxFailedAttempts ? now.Add(LockoutDuration) : null; await identities.UpdateAccountCredentialAttemptAsync(credential.Id, failures, locked, null, ct).ConfigureAwait(false); return new(false, locked is not null, "Invalid credentials.", null); }
        if (!countsTowardLockout)
        {
            // A home success must not write back an out-of-date failure count or lock: re-read so an internet lock
            // recorded since this attempt began is kept.
            var fresh = await identities.GetAccountCredentialAsync(account.Id, AccountCredentialKind.Password, ct).ConfigureAwait(false);
            if (fresh is not null) { credential.FailedAttemptCount = fresh.FailedAttemptCount; credential.LockedUntil = fresh.LockedUntil; }
        }

        if (account.IsTemporaryPasswordExpired(now))
        {
            // Said only after the password itself was right, so a guesser learns nothing from it.
            await AuditAsync(account.Id, null, null, "login_failed", false, "temporary_password_expired", ct).ConfigureAwait(false);
            return new(false, false, TemporaryPasswordPolicy.ExpiredMessage, null);
        }

        if (rehash) { credential.SecretHash = Hash(credential, secret); credential.UpdatedAt = now; await identities.UpsertAccountCredentialAsync(credential, ct).ConfigureAwait(false); }
        if (await identities.GetAccountTwoStepAsync(account.Id, ct).ConfigureAwait(false) is { IsEnabled: true })
        {
            // A right password is only the first step. The failure count is deliberately not cleared here: it is
            // cleared when the code is right too, so guessing codes cannot be restarted by re-entering the password.
            var token = await BeginTwoStepChallengeAsync(account, credential.SecurityStamp, deviceId, deviceName, client, ingress, ct).ConfigureAwait(false);
            await AuditAsync(account.Id, null, null, "login_two_step_required", true, null, ct).ConfigureAwait(false);
            return new(false, false, null, null, token);
        }

        await identities.UpdateAccountCredentialAttemptAsync(credential.Id, countsTowardLockout ? 0 : credential.FailedAttemptCount, countsTowardLockout ? null : credential.LockedUntil, now, ct).ConfigureAwait(false);
        var profile = await OwnProfileAsync(account.Id, ct).ConfigureAwait(false);
        SessionIssueResult issued;
        try { issued = await IssueSignInSessionAsync(account, profile, credential.SecurityStamp, "Password", deviceId, deviceName, client, ingress, ct).ConfigureAwait(false); }
        catch (OutsideSignInRefusedException refused) { return new(false, false, refused.Message, null); }
        await AuditAsync(account.Id, profile.Id, issued.Session.Id, "login_local", true, "Password", ct).ConfigureAwait(false); return new(true, false, null, issued);
    }

    private async Task<string> BeginTwoStepChallengeAsync(Account account, string securityStamp, string deviceId, string deviceName, string client, string ingress, CancellationToken ct)
    {
        var token = RandomToken(32);
        var now = UtcNow;
        // One half-finished sign-in per account at a time keeps stale ones from piling up.
        await identities.InvalidateTwoStepChallengesAsync(account.Id, ct).ConfigureAwait(false);
        await identities.InsertTwoStepChallengeAsync(new TwoStepChallenge
        {
            Id = Guid.NewGuid(),
            AccountId = account.Id,
            TokenHash = HashToken(token),
            Ingress = ClientIngress.ParseCurrent(ingress),
            DeviceId = Sanitize(deviceId, 100, "unknown"),
            DeviceName = Sanitize(deviceName, 100, "Unknown device"),
            Client = Sanitize(client, 200, "Dashboard"),
            SecurityStamp = securityStamp,
            CreatedAt = now,
            ExpiresAt = now.Add(TwoStepChallengeLifetime),
        }, ct).ConfigureAwait(false);
        return token;
    }

    private byte[]? ReadTwoStepSecret(AccountTwoStep twoStep)
    {
        var base32 = twoStepSecrets?.Unprotect(twoStep.SecretProtected);
        if (string.IsNullOrEmpty(base32))
        {
            return null;
        }

        try { return TotpGenerator.FromBase32(base32); }
        catch (FormatException) { return null; }
    }

    /// <summary>
    /// True when <paramref name="input"/> is the current authenticator code (each code works once) or an unused recovery
    /// code (which is used up). Anything else, including a missing code, is a no.
    /// </summary>
    private async Task<bool> VerifySecondFactorAsync(Guid accountId, AccountTwoStep twoStep, string? input, CancellationToken ct)
    {
        var accepted = await IsSecondFactorAcceptedAsync(accountId, twoStep, input, ct).ConfigureAwait(false);
        if (accepted)
        {
            homeSecondFactorFailures.TryRemove(accountId, out _);
        }

        return accepted;
    }

    private async Task<bool> IsSecondFactorAcceptedAsync(Guid accountId, AccountTwoStep twoStep, string? input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        if (TotpGenerator.Normalize(input) is not null)
        {
            var secret = ReadTwoStepSecret(twoStep);
            if (secret is null)
            {
                return false;
            }

            return TotpGenerator.Match(secret, input, UtcNow, twoStep.LastUsedStep) is { } step
                // Two requests with the same code race here; only the first moves the step forward.
                && await identities.AdvanceAccountTwoStepAsync(accountId, step, ct).ConfigureAwait(false);
        }

        var recovery = await identities.GetActiveRecoveryCodeAsync(accountId, HashToken(NormalizeRecoveryCode(input)), UtcNow, ct).ConfigureAwait(false);
        return recovery is not null && await identities.ConsumeRecoveryCodeAsync(recovery.Id, UtcNow, ct).ConfigureAwait(false);
    }

    private async Task RecordSecondFactorFailureAsync(AccountCredential? credential, bool countsTowardLockout, Guid? sessionId, CancellationToken ct)
    {
        if (credential is not null)
        {
            await AuditAsync(credential.AccountId, null, sessionId, "two_step_failed", false, null, ct).ConfigureAwait(false);
        }

        if (credential is null)
        {
            return;
        }

        if (!countsTowardLockout)
        {
            NoteHomeSecondFactorFailure(credential.AccountId);
            return;
        }

        // Counted in the data store in one step so parallel wrong codes cannot slip under the limit.
        var lockedUntil = UtcNow.Add(LockoutDuration);
        var failures = await identities.IncrementAccountCredentialFailureAsync(credential.Id, MaxFailedAttempts, lockedUntil, ct).ConfigureAwait(false);
        credential.FailedAttemptCount = failures;
        credential.LockedUntil = failures >= MaxFailedAttempts ? lockedUntil : credential.LockedUntil;
    }

    /// <summary>
    /// Home and this-computer mistakes never lock the account, but repeated wrong codes slow down: from the third in a
    /// row, new attempts are refused for a few seconds (5, 10, 20, up to 60), the same shape as the PIN back-off.
    /// </summary>
    private bool SecondFactorBackedOff(Guid accountId, bool countsTowardLockout) =>
        !countsTowardLockout
        && homeSecondFactorFailures.TryGetValue(accountId, out var state)
        && state.BlockedUntil > UtcNow;

    private void NoteHomeSecondFactorFailure(Guid accountId)
    {
        var now = UtcNow;
        homeSecondFactorFailures.AddOrUpdate(
            accountId,
            _ => (1, now),
            (_, state) =>
            {
                var count = state.Count + 1;
                var wait = count < 3 ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Min(60, 5 * Math.Pow(2, count - 3)));
                return (count, now.Add(wait));
            });
    }

    /// <summary>
    /// The profile a user signs in as: the one it is attached to (users, profiles and households spec D3). Every sign-in (password,
    /// two-step, passkey, outside sign-in, this computer, invitation) opens it, with no picker; from there the person switches to
    /// other profiles of their own household.
    /// </summary>
    private async Task<Profile> OwnProfileAsync(Guid accountId, CancellationToken ct)
    {
        if (await accounts.GetDefaultProfileIdAsync(accountId, ct).ConfigureAwait(false) is { } profileId &&
            await profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false) is { } profile)
        {
            return profile;
        }

        throw new InvalidOperationException("The account has no available profile.");
    }

    /// <summary>
    /// An interactive sign-in (password, two-step, passkey, outside sign-in, invitation, this computer): the session opens on the person's
    /// own profile but no profile is in use yet. It stays "choose a profile" (<see cref="AuthSession.ProfilePending"/>) until the person
    /// picks one of their household's profiles, with its PIN when set (users, profiles and households spec D3). A session that must first
    /// replace a temporary password is not marked: it can do nothing but change the password, and the session that follows is.
    /// </summary>
    private async Task<SessionIssueResult> IssueSignInSessionAsync(Account account, Profile profile, string stamp, string method, string deviceId, string deviceName, string client, string ingress, CancellationToken ct, bool duringSetup = false, bool securedByTuvimaId = false)
    {
        // The one door every interactive sign-in goes through (password, two-step, passkey, linked sign-in, invitation, this
        // computer): from anywhere that is not this computer or the home network (a forwarded, proxied or tunnelled visitor
        // included), a person with no password or passkey is refused, whatever the way in. Missing or unknown places count as outside.
        var outside = !ClientIngress.IsOnLocalNetwork(ingress);
        var clearlyOutside = ClientIngress.IsClearlyOutside(ingress);

        // Away-from-home access switched off (remote-access spec D6): nobody signs in from clearly outside, whatever the way in.
        // A request that is only "not known to be home" (a Docker bridge address, say) is not refused for the switch alone; the
        // password rule below still applies to it. Not written to the outside history, so turned-away attempts cannot crowd out
        // the record of who got in.
        if (clearlyOutside && !duringSetup && !IsOutsideAccessOn())
        {
            throw OutsideSignInRefusedException.AccessOff();
        }

        // The Tuvima address is brokered by Tuvima ID: from clearly outside only a Tuvima ID sign-in opens a session. First-run setup is exempt.
        if (clearlyOutside && !duringSetup && method != "Oidc" && outsideAccess?.RequiresTuvimaIdFromOutside() == true)
        {
            throw OutsideSignInRefusedException.TuvimaIdOnly();
        }

        if (outside && (account.IsThisComputerOnly || !await IsSecuredForOutsideAsync(account.Id, securedByTuvimaId, ct).ConfigureAwait(false)))
        {
            await identities.WriteOutsideSignInAsync(account.Id, profile.Id, null, false, ClientIngress.ParseCurrent(ingress), method, UtcNow, ct).ConfigureAwait(false);
            throw new OutsideSignInRefusedException();
        }

        var issued = await IssueSessionAsync(account, profile, stamp, method, deviceId, deviceName, client, ingress, ct, fromOutside: clearlyOutside && !duringSetup).ConfigureAwait(false);
        if (outside)
        {
            await identities.WriteOutsideSignInAsync(account.Id, profile.Id, issued.Session.Id, true, ClientIngress.ParseCurrent(ingress), method, UtcNow, ct).ConfigureAwait(false);
        }

        if (account.MustChangePassword)
        {
            return issued;
        }

        // First-run setup has just created the only profile, so asking who is using Library would show a list of one. Only for the server administrator, while setup
        // is still running and the household has a single profile; every later sign-in is asked as usual.
        if (firstRunSetup is { IsInProgress: true } && profile.IsServerAdministrator
            && (await accounts.GetProfileIdsAsync(account.Id, ct).ConfigureAwait(false)).Count == 1)
        {
            return issued;
        }

        // A household with one profile that has no PIN has nobody to choose between and nothing to unlock, so the picker would only flash by.
        if ((await accounts.GetProfileIdsAsync(account.Id, ct).ConfigureAwait(false)).Count == 1
            && !await HasProfilePinAsync(profile.Id, ct).ConfigureAwait(false))
        {
            return issued;
        }

        await identities.MarkSessionProfilePendingAsync(issued.Session.Id, ct).ConfigureAwait(false);
        issued.Session.ProfilePending = true;
        return issued with { ChooseProfile = true };
    }

    private async Task<SessionIssueResult> IssueSessionAsync(Account account, Profile profile, string stamp, string method, string deviceId, string deviceName, string client, string ingress, CancellationToken ct, bool fromOutside = false)
    {
        var gate = sessionIssueLocks.GetOrAdd(account.Id, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = UtcNow;
            var policy = authenticationPolicy.GetCurrent();
            var lifetime = TimeSpan.FromHours(Math.Clamp(policy.SessionLifetimeHours, 1, 8760));
            var maximumActiveSessions = Math.Clamp(policy.MaximumActiveSessions, 1, 100);
            var active = (await identities.GetSessionsAsync(account.Id, ct).ConfigureAwait(false))
                .Where(session => session.IsActive(now))
                .OrderBy(session => session.FirstUsedAt is null ? 0 : now - session.LastSeenAt >= RecentlyActiveSessionWindow ? 1 : 2)
                .ThenBy(session => session.FirstUsedAt is null ? session.CreatedAt : session.LastSeenAt)
                .ThenBy(session => session.CreatedAt)
                .ToArray();
            foreach (var oldest in active.Take(Math.Max(0, active.Length - maximumActiveSessions + 1)))
            {
                await RevokeSessionAsync(oldest.Id, "session_limit", ct).ConfigureAwait(false);
            }

            var token = RandomToken(32);
            var session = new AuthSession
            {
                Id = Guid.NewGuid(),
                AccountId = account.Id,
                ActiveProfileId = profile.Id,
                TokenHash = HashToken(token),
                DeviceId = Sanitize(deviceId, 100, "unknown"),
                DeviceName = Sanitize(deviceName, 100, "Unknown device"),
                Client = Sanitize(client, 200, "Dashboard"),
                AuthenticationMethod = method,
                // A session signed in from clearly outside carries that place, so switching outside access off can end exactly those;
                // a session from a place that is only "not known to be home" keeps the home place and survives the switch.
                IssuedIngress = fromOutside ? ClientIngress.Remote : ClientIngress.Parse(ingress),
                SecurityStamp = stamp,
                CreatedAt = now,
                LastSeenAt = now,
                ExpiresAt = now.Add(lifetime),
                AuthenticatedAt = now,
            };
            await identities.InsertSessionAsync(session, ct).ConfigureAwait(false);
            return new(session, account, profile, profile, token, []);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The reason recorded on a session that ended because away-from-home access was switched off.</summary>
    public const string OutsideAccessOffReason = "outside_access_off";

    // No policy wired (a host that never configures remote access) means outside access is on: the rules that always apply
    // (a password or passkey is needed) still hold. The Engine always wires the configuration-backed policy.
    /// <summary>
    /// Whether this person may sign in from outside the home network: a password or passkey of their own, as always. One owner decision (Shy, 2026-12-03)
    /// adds a second way: a person the Engine verified through Tuvima ID (<paramref name="securedByTuvimaId"/>) counts as secured too, because Tuvima ID did
    /// the sign-in. It never applies to an administrator (who keeps the rule above, and needs two-step on Tuvima ID's side besides), nor to a
    /// this-computer-only account (the callers refuse that first), nor to any other outside sign-in method.
    /// </summary>
    private async Task<bool> IsSecuredForOutsideAsync(Guid accountId, bool securedByTuvimaId, CancellationToken ct)
    {
        if (await accounts.IsUserSecuredAsync(accountId, ct).ConfigureAwait(false))
        {
            return true;
        }

        // Same test the Tuvima ID sign-in uses for "an administrator's account": the profile the person signs in as holds an administrator role.
        // When that profile cannot be found the answer is no (the safe side).
        if (!securedByTuvimaId || await accounts.GetDefaultProfileIdAsync(accountId, ct).ConfigureAwait(false) is not { } profileId)
        {
            return false;
        }

        var access = await accounts.GetActiveProfileAccessAsync(accountId, profileId, ct).ConfigureAwait(false);
        return access is not null && !access.IsServerAdministrator && !access.IsHouseholdAdministrator;
    }

    private bool IsOutsideAccessOn() => outsideAccess?.IsOutsideAccessOn() ?? true;

    // The off switch turns away only a request that is clearly from outside (ClientIngress.IsClearlyOutside); the password rule for
    // outside sign-ins is separate and still applies to every place that is not this computer or the home network.
    private bool OutsideAccessIsOffFor(string ingress) => ClientIngress.IsClearlyOutside(ingress) && !IsOutsideAccessOn();

    // While the Tuvima address is in use, a password attempt from clearly outside is turned away before the password is looked at.
    private bool TuvimaIdOnlyFor(string ingress) => ClientIngress.IsClearlyOutside(ingress) && outsideAccess?.RequiresTuvimaIdFromOutside() == true;

    private void RefuseOutsideWhileOff(string ingress)
    {
        if (OutsideAccessIsOffFor(ingress))
        {
            throw OutsideSignInRefusedException.AccessOff();
        }
    }

    /// <inheritdoc />
    public async Task<int> EndOutsideSessionsAsync(string reason, CancellationToken ct = default)
    {
        var ended = await identities.RevokeSessionsIssuedFromOutsideAsync(UtcNow, SanitizeReason(reason), ct).ConfigureAwait(false);
        if (ended > 0)
        {
            await AuditAsync(null, null, null, "outside_sessions_ended", true, ended.ToString(System.Globalization.CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
        }

        return ended;
    }

    private async Task SetProfileSecretAsync(Guid profileId, ProfileCredentialKind kind, string? secret, CancellationToken ct)
    {
        _ = await profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false) ?? throw new KeyNotFoundException($"Profile '{profileId}' was not found.");
        if (string.IsNullOrWhiteSpace(secret))
        {
            await RefuseRemovingPinThatProtectsAsync(profileId, ct).ConfigureAwait(false);
            await identities.DeleteCredentialAsync(profileId, kind, ct).ConfigureAwait(false);
            return;
        }

        ValidatePin(secret);
        var credential = await identities.GetCredentialAsync(profileId, kind, ct).ConfigureAwait(false) ?? NewProfileCredential(profileId, kind, secret);
        credential.SecretHash = Hash(credential, secret); credential.SecurityStamp = NewSecurityStamp(); credential.UpdatedAt = UtcNow; credential.FailedAttemptCount = 0; credential.LockedUntil = null;
        await identities.UpsertCredentialAsync(credential, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// One PIN protects the profile: switching to it, its administrator pages (when "Ask for my PIN on admin pages" is on) and
    /// Vault mode (when "Ask for my PIN to open Vault mode" is on). Removing it while either switch is on would leave a door
    /// that cannot be opened, so the person turns the switch off first.
    /// </summary>
    private async Task RefuseRemovingPinThatProtectsAsync(Guid profileId, CancellationToken ct)
    {
        if (await identities.GetCredentialAsync(profileId, ProfileCredentialKind.ProfilePin, ct).ConfigureAwait(false) is null)
        {
            return;
        }

        if (nsfwAccess is not null && (await nsfwAccess.GetAsync(profileId, ct).ConfigureAwait(false)).ConfiguredMode == NsfwAccessMode.Pin)
        {
            throw new InvalidOperationException("Turn off \"Ask for my PIN to open Vault mode\" before removing the PIN.");
        }

        if (await accounts.HasEnabledAdminProtectionAsync(profileId, ct).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Turn off \"Ask for my PIN on admin pages\" before removing the PIN.");
        }
    }

    private async Task ReplacePasswordAsync(Guid accountId, AccountCredential credential, string password, string reason, CancellationToken ct)
    { credential.SecretHash = Hash(credential, password); credential.SecurityStamp = NewSecurityStamp(); credential.UpdatedAt = UtcNow; credential.FailedAttemptCount = 0; credential.LockedUntil = null; await identities.UpsertAccountCredentialAsync(credential, ct).ConfigureAwait(false); await ClearTemporaryPasswordAsync(accountId, ct).ConfigureAwait(false); await identities.RevokeAccountSessionsAsync(accountId, UtcNow, reason, null, ct).ConfigureAwait(false); await AuditAsync(accountId, null, null, reason, true, null, ct).ConfigureAwait(false); }

    /// <summary>A password the person chose (or recovered) replaces any temporary one.</summary>
    private async Task ClearTemporaryPasswordAsync(Guid accountId, CancellationToken ct)
    {
        if (await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false) is { MustChangePassword: true })
        {
            await accounts.SetTemporaryPasswordStateAsync(accountId, false, null, UtcNow, ct).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<string>> ReplaceRecoveryCodesAsync(Guid accountId, CancellationToken ct)
    { var now = UtcNow; var plaintext = Enumerable.Range(0, 10).Select(_ => RecoveryCode()).ToArray(); var rows = plaintext.Select(code => new PasswordRecoveryCode { Id = Guid.NewGuid(), AccountId = accountId, CodeHash = HashToken(NormalizeRecoveryCode(code)), CreatedAt = now, ExpiresAt = now.Add(RecoveryLifetime) }).ToArray(); await identities.DeleteRecoveryCodesAsync(accountId, ct).ConfigureAwait(false); await identities.InsertRecoveryCodesAsync(rows, ct).ConfigureAwait(false); return plaintext; }

    private AccountCredential NewAccountCredential(Guid accountId, string secret) { var now = UtcNow; var c = new AccountCredential { Id = Guid.NewGuid(), AccountId = accountId, Kind = AccountCredentialKind.Password, SecurityStamp = NewSecurityStamp(), CreatedAt = now, UpdatedAt = now }; c.SecretHash = Hash(c, secret); return c; }
    private ProfileCredential NewProfileCredential(Guid profileId, ProfileCredentialKind kind, string secret) { var now = UtcNow; var c = new ProfileCredential { Id = Guid.NewGuid(), ProfileId = profileId, Kind = kind, SecurityStamp = NewSecurityStamp(), CreatedAt = now, UpdatedAt = now }; c.SecretHash = Hash(c, secret); return c; }
    private string Hash(AccountCredential c, string secret) => accountPasswordHasher.HashPassword(c, $"tuvima:{c.Kind}:v1\n{secret}");
    private bool Verify(AccountCredential c, string secret, out bool rehash) { var r = accountPasswordHasher.VerifyHashedPassword(c, c.SecretHash, $"tuvima:{c.Kind}:v1\n{secret}"); rehash = r == PasswordVerificationResult.SuccessRehashNeeded; return r is PasswordVerificationResult.Success or PasswordVerificationResult.SuccessRehashNeeded; }
    private string Hash(ProfileCredential c, string secret) => profileSecretHasher.HashPassword(c, ProfileSecretFormat.Format(c.Kind, secret));
    private bool Verify(ProfileCredential c, string secret, out bool rehash) { var r = profileSecretHasher.VerifyHashedPassword(c, c.SecretHash, ProfileSecretFormat.Format(c.Kind, secret)); rehash = r == PasswordVerificationResult.SuccessRehashNeeded; return r is PasswordVerificationResult.Success or PasswordVerificationResult.SuccessRehashNeeded; }
    private Task AuditAsync(Guid? accountId, Guid? profileId, Guid? sessionId, string type, bool ok, string? detail, CancellationToken ct) => identities.WriteAuditEventAsync(accountId, profileId, sessionId, type, ok, detail, UtcNow, ct);
    private DateTimeOffset UtcNow => timeProvider.GetUtcNow();
    private static bool StampMatches(string? actual, string expected) => actual is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(actual), Encoding.UTF8.GetBytes(expected));
    private static string NewSecurityStamp() => RandomToken(24);
    private static string RandomToken(int bytes) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    private static string HashToken(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string RecoveryCode() { var raw = Convert.ToHexString(RandomNumberGenerator.GetBytes(10)); return string.Join('-', Enumerable.Range(0, 4).Select(i => raw.Substring(i * 5, 5))); }
    private static string NormalizeRecoveryCode(string code) => code.Replace("-", string.Empty, StringComparison.Ordinal).Trim().ToUpperInvariant();
    private static UnauthorizedAccessException InvalidRecovery() => new("The recovery information is invalid.");
    private static void ValidatePassword(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length > MaximumPasswordLength)
        {
            throw new ArgumentException($"Use {MaximumPasswordLength} characters or fewer.");
        }

        if (value.Length < MinimumPasswordLength || CommonPasswords.Contains(value.ToLowerInvariant()))
        {
            throw new ArgumentException(PasswordRuleMessage);
        }
    }
    private static void RejectPasswordMatchingIdentity(string password, string? signInName, string? displayName)
    {
        if ((!string.IsNullOrWhiteSpace(signInName) && string.Equals(password, signInName.Trim(), StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(displayName) && string.Equals(password, displayName.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException(PasswordRuleMessage);
        }
    }
    private async Task RejectPasswordMatchingAccountAsync(Guid accountId, string password, CancellationToken ct)
    {
        var account = await accounts.GetByIdAsync(accountId, ct).ConfigureAwait(false) ?? throw new KeyNotFoundException("Account was not found.");
        var profile = await OwnProfileAsync(accountId, ct).ConfigureAwait(false);
        RejectPasswordMatchingIdentity(password, account.SignInName, profile.DisplayName);
    }
    private static FrozenSet<string> LoadCommonPasswords()
    {
        using var stream = typeof(FirstPartyIdentityService).Assembly.GetManifestResourceStream(CommonPasswordsResourceName)
            ?? throw new InvalidOperationException("The common password list is missing from this build.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var entries = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            var entry = line.Trim().ToLowerInvariant();
            if (entry.Length > 0)
            {
                entries.Add(entry);
            }
        }

        return entries.ToFrozenSet(StringComparer.Ordinal);
    }
    private static void ValidatePin(string value) => ProfileSecretFormat.ValidatePin(value);
    private static string Sanitize(string? value, int max, string fallback) { var result = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim(); return result.Length <= max ? result : result[..max]; }
    private static string SanitizeReason(string value) => Sanitize(value, 100, "revoked");
}
