using MediaEngine.Domain.Entities;

namespace MediaEngine.Domain.Contracts;

/// <summary>What <see cref="IAccountExternalLoginRepository.LinkToHouseholdAsync"/> did.</summary>
public enum HouseholdLoginLinkOutcome
{
    /// <summary>The household had no link of this kind; the identity is now linked, held by the linking account.</summary>
    Linked,

    /// <summary>The household already held this very identity under another account; the linking person took it over (they picked which profile they are).</summary>
    MovedToLinkingAccount,

    /// <summary>The linking account already held this identity. Nothing changed.</summary>
    AlreadyLinkedToThisAccount,

    /// <summary>The household already holds a different identity of this kind. Nothing changed.</summary>
    HouseholdHasAnotherLink,

    /// <summary>The identity belongs to another household. Nothing changed, and nothing says whose it is.</summary>
    IdentityInAnotherHousehold,

    /// <summary>The account has no household to link for.</summary>
    AccountHasNoHousehold,
}

public sealed record HouseholdLoginLinkResult(HouseholdLoginLinkOutcome Outcome, AccountExternalLogin? Login);

public interface IAccountExternalLoginRepository
{
    /// <summary>
    /// Links an outside identity that stands for a whole household (a Tuvima ID, spec sign-in-without-email D3): a household holds at most one
    /// link of the login's provider, kept on the account of the person who linked it (that account's profile is the one they are). The checks and
    /// the write happen in one transaction, so two people linking at once cannot both succeed.
    /// </summary>
    Task<HouseholdLoginLinkResult> LinkToHouseholdAsync(AccountExternalLogin login, CancellationToken ct = default);

    Task<IReadOnlyList<AccountExternalLogin>> GetByAccountAsync(Guid accountId, CancellationToken ct = default);

    Task<AccountExternalLogin?> GetByProviderSubjectAsync(
        string provider,
        string issuer,
        string subject,
        CancellationToken ct = default);

    Task InsertAsync(AccountExternalLogin login, CancellationToken ct = default);

    Task<bool> DeleteAsync(Guid id, CancellationToken ct = default);

    Task<bool> TouchLastLoginAsync(Guid id, DateTimeOffset lastLoginAt, CancellationToken ct = default);
}
