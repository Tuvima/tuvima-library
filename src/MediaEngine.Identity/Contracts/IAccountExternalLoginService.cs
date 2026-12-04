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
    /// words that are safe to show and never say whose identity it is.
    /// </summary>
    Task<AccountExternalLogin> LinkAsync(
        Guid accountId,
        string provider,
        string issuer,
        string subject,
        string? email,
        string? displayName,
        CancellationToken ct = default);

    Task<bool> UnlinkAsync(Guid id, CancellationToken ct = default);

    Task<bool> RecordLoginAsync(Guid id, CancellationToken ct = default);
}
