using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Api.Security;

public sealed record VerifiedExternalIdentity(
    string Purpose,
    string Provider,
    string Issuer,
    string Subject,
    string? Email,
    string? DisplayName,
    Guid? AccountId,
    Guid? SessionId,
    DateTimeOffset ExpiresAt,
    bool? TuvimaEmailMatch = null,
    bool TuvimaMfa = false,
    bool EngineVerified = false,
    string? InvitationCode = null);

public sealed class ExternalIdentityTransactionService(TimeProvider clock)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    private readonly ConcurrentDictionary<string, VerifiedExternalIdentity> transactions = new(StringComparer.Ordinal);

    public ExternalIdentityTransactionResponse Begin(
        BeginExternalIdentityTransactionRequest request,
        Guid? accountId,
        Guid? sessionId)
    {
        var purpose = request.Purpose.Trim();
        if (purpose is not (ExternalIdentityTransactionPurposes.SignIn or ExternalIdentityTransactionPurposes.Link))
        {
            throw new ArgumentException("External identity transaction purpose is invalid.");
        }

        if (purpose == ExternalIdentityTransactionPurposes.Link && (accountId is null || sessionId is null))
        {
            throw new UnauthorizedAccessException("A live account session is required to link an external identity.");
        }

        ValidateIdentity(request.Provider, request.Issuer, request.Subject);
        // Tuvima ID is vouched for only by the Engine's own check of its token (BeginVerified); a caller-supplied identity can never carry its name.
        if (string.Equals(request.Provider.Trim(), TuvimaIdSignInRoutes.Provider, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("External identity is invalid.");
        }

        return Store(purpose, request.Provider, request.Issuer, request.Subject, request.Email, request.DisplayName, accountId, sessionId, null, false, engineVerified: false, null);
    }

    /// <summary>
    /// Records an identity the Engine itself verified (a Tuvima ID sign-in), with the two extra facts Tuvima ID states: whether the email the
    /// server offered matched (null = no answer, ask locally) and whether this sign-in used two-step. The same purpose, expiry and single-use
    /// rules as <see cref="Begin"/> apply, and the ticket is consumed by the same <see cref="Consume"/>. The ticket is marked
    /// <see cref="VerifiedExternalIdentity.EngineVerified"/>, which no other way of making a ticket can do: that mark is what lets the Tuvima ID
    /// provider name through (a plain external provider can never carry it).
    /// </summary>
    public ExternalIdentityTransactionResponse BeginVerified(
        string purpose,
        string provider,
        string issuer,
        string subject,
        string? displayName,
        bool? tuvimaEmailMatch,
        bool tuvimaMfa,
        Guid? accountId,
        Guid? sessionId,
        string? invitationCode = null)
    {
        if (purpose is not (ExternalIdentityTransactionPurposes.SignIn or ExternalIdentityTransactionPurposes.Link or ExternalIdentityTransactionPurposes.Invitation))
        {
            throw new ArgumentException("External identity transaction purpose is invalid.");
        }

        if (purpose == ExternalIdentityTransactionPurposes.Link && (accountId is null || sessionId is null))
        {
            throw new UnauthorizedAccessException("A live account session is required to link an external identity.");
        }

        if (purpose == ExternalIdentityTransactionPurposes.Invitation && string.IsNullOrWhiteSpace(invitationCode))
        {
            throw new ArgumentException("An invitation sign-in needs its invitation.");
        }

        ValidateIdentity(provider, issuer, subject);
        return Store(purpose, provider, issuer, subject, null, displayName, accountId, sessionId, tuvimaEmailMatch, tuvimaMfa, engineVerified: true, purpose == ExternalIdentityTransactionPurposes.Invitation ? invitationCode!.Trim() : null);
    }

    private ExternalIdentityTransactionResponse Store(
        string purpose,
        string provider,
        string issuer,
        string subject,
        string? email,
        string? displayName,
        Guid? accountId,
        Guid? sessionId,
        bool? tuvimaEmailMatch,
        bool tuvimaMfa,
        bool engineVerified,
        string? invitationCode)
    {
        var now = clock.GetUtcNow();
        foreach (var expired in transactions.Where(pair => pair.Value.ExpiresAt <= now).Select(pair => pair.Key))
        {
            transactions.TryRemove(expired, out _);
        }

        var ticket = RandomToken();
        var expiresAt = now.Add(Lifetime);
        transactions[Hash(ticket)] = new VerifiedExternalIdentity(
            purpose,
            provider.Trim(),
            issuer.Trim(),
            subject.Trim(),
            Clean(email),
            Clean(displayName),
            purpose == ExternalIdentityTransactionPurposes.Link ? accountId : null,
            purpose == ExternalIdentityTransactionPurposes.Link ? sessionId : null,
            expiresAt,
            tuvimaEmailMatch,
            tuvimaMfa,
            engineVerified,
            invitationCode);
        return new ExternalIdentityTransactionResponse(ticket, expiresAt);
    }

    public VerifiedExternalIdentity? Consume(
        string ticket,
        string expectedPurpose,
        Guid? accountId = null,
        Guid? sessionId = null)
    {
        if (string.IsNullOrWhiteSpace(ticket) ||
            !transactions.TryRemove(Hash(ticket.Trim()), out var transaction))
        {
            return null;
        }

        if (transaction.ExpiresAt <= clock.GetUtcNow() ||
            !transaction.Purpose.Equals(expectedPurpose, StringComparison.Ordinal) ||
            transaction.AccountId != accountId ||
            transaction.SessionId != sessionId)
        {
            return null;
        }

        return transaction;
    }

    private static void ValidateIdentity(string provider, string issuer, string subject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(issuer);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        if (provider.Trim().Length > 100 || subject.Trim().Length > 300 ||
            issuer.Trim().Length > 300 ||
            !Uri.TryCreate(issuer.Trim(), UriKind.Absolute, out var issuerUri) ||
            issuerUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("External identity is invalid.");
        }
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static string RandomToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .Replace('+', '-').Replace('/', '_').TrimEnd('=');
    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
