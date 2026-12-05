namespace MediaEngine.Domain.Entities;

/// <summary>
/// External sign-in identity bound to a Tuvima account.
/// </summary>
public sealed class AccountExternalLogin
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    public string Provider { get; set; } = string.Empty;

    /// <summary>Canonical identity issuer. Combined with subject to form the immutable external identity key.</summary>
    public string Issuer { get; set; } = string.Empty;

    public string Subject { get; set; } = string.Empty;

    public string? Email { get; set; }

    public string? DisplayName { get; set; }

    public DateTimeOffset LinkedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? LastLoginAt { get; set; }

    /// <summary>
    /// For a Tuvima ID, which profile of the household belongs to the person who linked it (the profile that did the one-time local sign-in; spec
    /// sign-in-without-email D3 and the self-hosted apps contract 4.5). A Tuvima ID stands for one person, so only that profile may get administrator
    /// powers from a Tuvima ID sign-in. Moving the link to another person changes it. Null for any other kind of external login.
    /// </summary>
    public Guid? LinkedProfileId { get; set; }
}
