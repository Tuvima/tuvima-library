using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Identity.Contracts;

namespace MediaEngine.Identity;

public sealed class AccountExternalLoginService : IAccountExternalLoginService
{
    /// <summary>Said when the identity is already linked somewhere else, without saying where.</summary>
    public const string AlreadyLinkedMessage = "That external sign-in account is already linked.";

    public const string HouseholdAlreadyLinkedMessage = "This household already has a Tuvima ID linked. Remove it before linking another. The person who linked it, or an administrator, can do that.";

    /// <summary>Said when moving the household's Tuvima ID to another person would leave the person who holds it with no way to sign in away.</summary>
    public const string HolderNeedsAnotherSignInMessage = "The person who linked this Tuvima ID has no password or passkey of their own, so it can't be moved to another person yet. Ask them to add one, or ask an administrator to remove the link first.";

    public const string KidsCannotLinkMessage = "A Kids profile can't link Tuvima ID for the household. Ask an adult in the household to do it.";

    private readonly IAccountExternalLoginRepository _loginRepository;
    private readonly IAccountRepository _accountRepository;

    public AccountExternalLoginService(
        IAccountExternalLoginRepository loginRepository,
        IAccountRepository accountRepository)
    {
        ArgumentNullException.ThrowIfNull(loginRepository);
        ArgumentNullException.ThrowIfNull(accountRepository);

        _loginRepository = loginRepository;
        _accountRepository = accountRepository;
    }

    public Task<IReadOnlyList<AccountExternalLogin>> GetByAccountAsync(Guid accountId, CancellationToken ct = default) =>
        _loginRepository.GetByAccountAsync(accountId, ct);

    public Task<AccountExternalLogin?> ResolveAsync(string provider, string issuer, string subject, CancellationToken ct = default)
    {
        ValidateIdentity(provider, issuer, subject);
        return _loginRepository.GetByProviderSubjectAsync(provider.Trim(), NormalizeIssuer(issuer), subject.Trim(), ct);
    }

    public async Task<AccountExternalLogin> LinkAsync(
        Guid accountId,
        string provider,
        string issuer,
        string subject,
        string? email,
        string? displayName,
        CancellationToken ct = default,
        bool requireNewLink = false)
    {
        ValidateIdentity(provider, issuer, subject);

        var account = await _accountRepository.GetByIdAsync(accountId, ct).ConfigureAwait(false);
        if (account is null)
        {
            throw new InvalidOperationException($"Account '{accountId}' was not found.");
        }

        var normalizedProvider = provider.Trim();
        var normalizedIssuer = NormalizeIssuer(issuer);
        var normalizedSubject = subject.Trim();
        var login = new AccountExternalLogin
        {
            Id = Guid.NewGuid(),
            AccountId = accountId,
            Provider = normalizedProvider,
            Issuer = normalizedIssuer,
            Subject = normalizedSubject,
            Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim(),
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim(),
            LinkedAt = DateTimeOffset.UtcNow,
        };

        if (normalizedProvider == TuvimaIdSignIn.Provider)
        {
            return await LinkHouseholdAsync(login, requireNewLink, ct).ConfigureAwait(false);
        }

        var existing = await _loginRepository
            .GetByProviderSubjectAsync(normalizedProvider, normalizedIssuer, normalizedSubject, ct)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            throw new InvalidOperationException(AlreadyLinkedMessage);
        }

        await _loginRepository.InsertAsync(login, ct).ConfigureAwait(false);
        return login;
    }

    // A Tuvima ID stands for the whole household. The profile of whoever links is the one a sign-in with it starts on; everyone else in the
    // household reaches theirs from the household's profile choice. Only the household's own people can reach this: the account is the live
    // session's, and the household is that account's profile's.
    private async Task<AccountExternalLogin> LinkHouseholdAsync(AccountExternalLogin login, bool requireNewLink, CancellationToken ct)
    {
        var profileId = await _accountRepository.GetDefaultProfileIdAsync(login.AccountId, ct).ConfigureAwait(false);
        var access = profileId is { } id
            ? await _accountRepository.GetActiveProfileAccessAsync(login.AccountId, id, ct).ConfigureAwait(false)
            : null;
        if (access is null)
        {
            throw new InvalidOperationException($"Account '{login.AccountId}' has no household.");
        }

        if (access.Role == ProfileRole.RestrictedProfile)
        {
            throw new InvalidOperationException(KidsCannotLinkMessage);
        }

        var result = await _loginRepository.LinkToHouseholdAsync(login, allowMove: !requireNewLink, ct).ConfigureAwait(false);
        return result.Outcome switch
        {
            HouseholdLoginLinkOutcome.Linked => result.Login ?? login,
            HouseholdLoginLinkOutcome.MovedToLinkingAccount or HouseholdLoginLinkOutcome.AlreadyLinkedToThisAccount when !requireNewLink
                => result.Login ?? login,
            HouseholdLoginLinkOutcome.MovedToLinkingAccount or HouseholdLoginLinkOutcome.AlreadyLinkedToThisAccount or HouseholdLoginLinkOutcome.HeldByAnotherAccount
                => throw new InvalidOperationException(AlreadyLinkedMessage),
            HouseholdLoginLinkOutcome.HouseholdHasAnotherLink => throw new InvalidOperationException(HouseholdAlreadyLinkedMessage),
            HouseholdLoginLinkOutcome.IdentityInAnotherHousehold => throw new InvalidOperationException(AlreadyLinkedMessage),
            HouseholdLoginLinkOutcome.PreviousHolderWouldHaveNoSignIn => throw new InvalidOperationException(HolderNeedsAnotherSignInMessage),
            _ => throw new InvalidOperationException($"Account '{login.AccountId}' has no household."),
        };
    }

    public Task<bool> UnlinkAsync(Guid id, CancellationToken ct = default) =>
        _loginRepository.DeleteAsync(id, ct);

    public Task<AccountExternalLogin?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        _loginRepository.GetByIdAsync(id, ct);

    public Task<bool> RemoveHouseholdLinkAsync(Guid id, CancellationToken ct = default) =>
        _loginRepository.RemoveHouseholdLinkAsync(id, ct);

    public Task<bool> RecordLoginAsync(Guid id, CancellationToken ct = default) =>
        _loginRepository.TouchLastLoginAsync(id, DateTimeOffset.UtcNow, ct);

    private static void ValidateIdentity(string provider, string issuer, string subject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(issuer);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);

        if (provider.Length > 100)
        {
            throw new ArgumentException("Provider must be 100 characters or fewer.", nameof(provider));
        }

        if (issuer.Length > 300 || !Uri.TryCreate(issuer, UriKind.Absolute, out var issuerUri) || issuerUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Issuer must be an absolute HTTPS URL of 300 characters or fewer.", nameof(issuer));
        }

        if (subject.Length > 300)
        {
            throw new ArgumentException("Subject must be 300 characters or fewer.", nameof(subject));
        }
    }

    // OIDC issuer identifiers are exact values. Do not remove a trailing slash or
    // otherwise rewrite the validated issuer; doing so can merge distinct issuers.
    private static string NormalizeIssuer(string issuer) => issuer.Trim();
}
