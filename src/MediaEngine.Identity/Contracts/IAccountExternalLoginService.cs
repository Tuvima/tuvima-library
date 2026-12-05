using MediaEngine.Domain.Entities;

namespace MediaEngine.Identity.Contracts;

public interface IAccountExternalLoginService
{
    Task<IReadOnlyList<AccountExternalLogin>> GetByAccountAsync(Guid accountId, CancellationToken ct = default);

    Task<AccountExternalLogin?> ResolveAsync(string provider, string issuer, string subject, CancellationToken ct = default);

    /// <summary>
    /// Links an outside sign-in to the account. The provider's email, when given, is kept with the link only; it is never the account's sign-in.
    /// A Tuvima ID is different: it stands for the account's whole household, a household holds at most one, and the account that links it is the
    /// profile the person is (spec sign-in-without-email D3). A Kids profile cannot link one. Refusals are <see cref="InvalidOperationException"/> with
    /// words that are safe to show and never say whose identity it is. With <paramref name="requireNewLink"/> true (an invitation) the identity must
    /// not be linked in the household yet: one the household already holds, under this or another account, is refused with
    /// <see cref="InvalidOperationException"/> and nothing is moved, ended or changed, so the caller can never mistake an existing link for the one it made.
    /// </summary>
    Task<AccountExternalLogin> LinkAsync(
        Guid accountId,
        string provider,
        string issuer,
        string subject,
        string? email,
        string? displayName,
        CancellationToken ct = default,
        bool requireNewLink = false);

    Task<AccountExternalLogin?> GetByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Removes a household's Tuvima ID link held by any member and ends the Tuvima ID sign-ins its holder had open. Who may do this is decided by the
    /// caller (an administrator in scope); false when there is no such Tuvima ID link.
    /// </summary>
    Task<bool> RemoveHouseholdLinkAsync(Guid id, CancellationToken ct = default);

    Task<bool> UnlinkAsync(Guid id, CancellationToken ct = default);

    Task<bool> RecordLoginAsync(Guid id, CancellationToken ct = default);
}
