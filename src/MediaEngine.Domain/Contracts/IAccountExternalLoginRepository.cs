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

    /// <summary>
    /// The household already held this very identity under another account, and moving it would leave that person with no other way to sign in
    /// away (no password, passkey or other outside sign-in). Nothing changed.
    /// </summary>
    PreviousHolderWouldHaveNoSignIn,

    /// <summary>
    /// The household already held this very identity under another account and the caller did not allow it to move
    /// (<c>allowMove: false</c>, used by invitations). Nothing changed: the existing link and its sign-ins are untouched.
    /// </summary>
    HeldByAnotherAccount,
}

public sealed record HouseholdLoginLinkResult(HouseholdLoginLinkOutcome Outcome, AccountExternalLogin? Login);

public interface IAccountExternalLoginRepository
{
    /// <summary>
    /// Links an outside identity that stands for a whole household (a Tuvima ID, spec sign-in-without-email D3): a household holds at most one
    /// link of the login's provider, kept on the account of the person who linked it, with that person's profile recorded as the login's
    /// <see cref="AccountExternalLogin.LinkedProfileId"/> (a move to another person changes it). The checks and
    /// the write happen in one transaction, so two people linking at once cannot both succeed. Moving the link from one person to another also
    /// ends, in that transaction, the Tuvima ID sign-ins the previous holder had open. With <paramref name="allowMove"/> false the link is only ever
    /// created new: an identity the household already holds is answered <see cref="HouseholdLoginLinkOutcome.HeldByAnotherAccount"/> or
    /// <see cref="HouseholdLoginLinkOutcome.AlreadyLinkedToThisAccount"/> and nothing is moved or ended.
    /// </summary>
    Task<HouseholdLoginLinkResult> LinkToHouseholdAsync(AccountExternalLogin login, bool allowMove = true, CancellationToken ct = default);

    /// <summary>
    /// Removes a household's Tuvima ID link wherever it is held and ends the Tuvima ID sign-ins its holder had open, in one transaction. False when
    /// there is no such link or it is not a Tuvima ID one.
    /// </summary>
    Task<bool> RemoveHouseholdLinkAsync(Guid id, CancellationToken ct = default);

    Task<AccountExternalLogin?> GetByIdAsync(Guid id, CancellationToken ct = default);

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
