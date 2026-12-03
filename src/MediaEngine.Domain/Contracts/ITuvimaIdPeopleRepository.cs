namespace MediaEngine.Domain.Contracts;

/// <summary>The names shared by everything that stores a Tuvima ID sign-in as an external login (spec tuvima-id-sign-in).</summary>
public static class TuvimaIdSignIn
{
    /// <summary>
    /// The <c>provider</c> of an external login made by a Tuvima ID sign-in. A session such a login opens carries the security stamp
    /// <c>external:tuvima_id</c> (the lower-cased provider after <c>external:</c>), which is how the sessions of one provider are told apart.
    /// </summary>
    public const string Provider = "tuvima_id";
}

/// <summary>What ending a person's Tuvima ID sign-in did.</summary>
public sealed record TuvimaIdPersonEndResult(bool Found, int SessionsEnded);

/// <summary>One person's Tuvima ID sign-in, as the lapse and email rules need it. Never carries the person's Tuvima ID identifier.</summary>
public sealed record TuvimaIdLinkedPerson(
    Guid ExternalLoginId,
    Guid AccountId,
    bool NeedsLocalPassword,
    DateTimeOffset? EmailCheckNeededAt,
    DateTimeOffset? LapseNoticeShownAt);

/// <summary>
/// What the Tuvima ID changes feed does to local people (spec tuvima-id-sign-in, ID-WP5). Every change keeps the local account and its data.
/// </summary>
public interface ITuvimaIdPeopleRepository
{
    /// <summary>
    /// The person removed this server, or closed their Tuvima ID account: ends the sessions that came from their Tuvima ID sign-in and removes
    /// that external login. The account, its profiles and its data stay. <paramref name="subject"/> is the person's identifier for this server, and
    /// is only ever looked up under <paramref name="issuer"/> (the address of the Tuvima ID the login was made with). A session carries no mark of which
    /// login opened it, so sessions end only when this was the account's last Tuvima ID login; while the account has another, its sessions are left alone.
    /// </summary>
    Task<TuvimaIdPersonEndResult> EndPersonAsync(string subject, string issuer, DateTimeOffset at, CancellationToken ct = default);

    /// <summary>Tuvima ID said the verified email changed: the email link of that login is not trusted until it is checked again. False when no such login exists.</summary>
    Task<bool> MarkEmailCheckNeededAsync(string subject, string issuer, DateTimeOffset at, CancellationToken ct = default);

    /// <summary>The login was checked again (or confirmed locally): the email link is trusted once more.</summary>
    Task ClearEmailCheckNeededAsync(Guid externalLoginId, CancellationToken ct = default);

    /// <summary>Every Tuvima ID sign-in held on this server.</summary>
    Task<IReadOnlyList<TuvimaIdLinkedPerson>> GetLinkedPeopleAsync(CancellationToken ct = default);

    /// <summary>The Tuvima ID sign-ins of one account (usually one, or none).</summary>
    Task<IReadOnlyList<TuvimaIdLinkedPerson>> GetForAccountAsync(Guid accountId, CancellationToken ct = default);

    /// <summary>Notes that the person was told once about the plan ending or pausing.</summary>
    Task MarkLapseNoticeShownAsync(Guid accountId, DateTimeOffset at, CancellationToken ct = default);

    /// <summary>The plan is active again: forgets who was told, so the next lapse is told once more.</summary>
    Task ClearLapseNoticesAsync(CancellationToken ct = default);
}
