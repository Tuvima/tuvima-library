using System.Globalization;
using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

/// <summary>
/// What the Tuvima ID changes feed does to local people (see <see cref="ITuvimaIdPeopleRepository"/>). The person's Tuvima ID identifier is only
/// ever a lookup value here: it is never logged or returned. Accounts, profiles and their data are never deleted.
/// </summary>
public sealed class TuvimaIdPeopleRepository(IDatabaseConnection db) : ITuvimaIdPeopleRepository
{
    /// <summary>The reason written on a session that ended because the person removed this server (shown nowhere with a name).</summary>
    public const string SessionEndReason = "tuvima_id_person_removed";

    private const string SelectPeople =
        """
        SELECT l.id AS ExternalLoginId, l.account_id AS AccountId,
               CASE WHEN EXISTS (SELECT 1 FROM account_credentials c WHERE c.account_id = l.account_id)
                      OR EXISTS (SELECT 1 FROM account_passkeys k WHERE k.account_id = l.account_id) THEN 0 ELSE 1 END AS NeedsLocalPassword,
               s.email_check_needed_at AS EmailCheckNeededAt, s.lapse_notice_shown_at AS LapseNoticeShownAt
          FROM account_external_logins l
          LEFT JOIN tuvima_id_person_state s ON s.external_login_id = l.id
         WHERE l.provider = @provider
        """;

    public Task<TuvimaIdPersonEndResult> EndPersonAsync(string subject, string issuer, DateTimeOffset at, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(issuer);
        return db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            var login = connection.QueryFirstOrDefault<LoginRow>(new CommandDefinition(
                "SELECT id AS Id, account_id AS AccountId FROM account_external_logins WHERE provider = @provider AND issuer = @issuer AND subject = @subject LIMIT 1;",
                new { provider = TuvimaIdSignIn.Provider, issuer, subject }, transaction, cancellationToken: token));
            if (login is null)
            {
                return new TuvimaIdPersonEndResult(false, 0);
            }

            // A session records the provider that opened it, not the login. While the account still has another Tuvima ID login the sessions cannot be
            // told apart, so none are ended (the other person's sign-in must not be cut); the last login to go takes them all.
            var otherLogins = connection.ExecuteScalar<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM account_external_logins WHERE provider = @provider AND account_id = @accountId AND id <> @id;",
                new { provider = TuvimaIdSignIn.Provider, accountId = login.AccountId, id = login.Id }, transaction, cancellationToken: token));
            var stamp = "external:" + TuvimaIdSignIn.Provider.ToLowerInvariant();
            var sessions = otherLogins > 0
                ? []
                : connection.Query<Guid>(new CommandDefinition(
                    "SELECT id FROM auth_sessions WHERE account_id = @accountId AND revoked_at IS NULL AND security_stamp = @stamp;",
                    new { accountId = login.AccountId, stamp }, transaction, cancellationToken: token)).ToArray();
            if (sessions.Length > 0)
            {
                connection.Execute(new CommandDefinition(
                    "UPDATE auth_sessions SET revoked_at = @at, revoked_reason = @reason WHERE account_id = @accountId AND revoked_at IS NULL AND security_stamp = @stamp;",
                    new { at = Text(at), reason = SessionEndReason, accountId = login.AccountId, stamp }, transaction, cancellationToken: token));
                connection.Execute(new CommandDefinition(
                    "DELETE FROM profile_admin_unlocks WHERE session_id IN @ids;",
                    new { ids = sessions.Select(GuidSql.ToBlob).ToArray() }, transaction, cancellationToken: token));
            }

            // The external login goes; its person-state row goes with it (cascade). The account stays exactly as it is.
            connection.Execute(new CommandDefinition("DELETE FROM account_external_logins WHERE id = @id;", new { id = login.Id }, transaction, cancellationToken: token));
            return new TuvimaIdPersonEndResult(true, sessions.Length);
        }, ct);
    }

    public Task<bool> MarkEmailCheckNeededAsync(string subject, string issuer, DateTimeOffset at, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(issuer);
        return db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            var id = connection.QueryFirstOrDefault<Guid?>(new CommandDefinition(
                "SELECT id FROM account_external_logins WHERE provider = @provider AND issuer = @issuer AND subject = @subject LIMIT 1;",
                new { provider = TuvimaIdSignIn.Provider, issuer, subject }, transaction, cancellationToken: token));
            if (id is null)
            {
                return false;
            }

            connection.Execute(new CommandDefinition(
                """
                INSERT INTO tuvima_id_person_state (external_login_id, email_check_needed_at) VALUES (@id, @at)
                ON CONFLICT(external_login_id) DO UPDATE SET email_check_needed_at = excluded.email_check_needed_at;
                """,
                new { id, at = Text(at) }, transaction, cancellationToken: token));
            return true;
        }, ct);
    }

    public Task ClearEmailCheckNeededAsync(Guid externalLoginId, CancellationToken ct = default) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            connection.Execute(new CommandDefinition(
                "UPDATE tuvima_id_person_state SET email_check_needed_at = NULL WHERE external_login_id = @externalLoginId;",
                new { externalLoginId }, transaction, cancellationToken: token));
        }, ct);

    public Task<IReadOnlyList<TuvimaIdLinkedPerson>> GetLinkedPeopleAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        var rows = connection.Query<PersonRow>(SelectPeople + " ORDER BY l.linked_at;", new { provider = TuvimaIdSignIn.Provider }).ToList();
        return Task.FromResult<IReadOnlyList<TuvimaIdLinkedPerson>>(rows.Select(Map).ToList());
    }

    public Task<IReadOnlyList<TuvimaIdLinkedPerson>> GetForAccountAsync(Guid accountId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        var rows = connection.Query<PersonRow>(SelectPeople + " AND l.account_id = @accountId ORDER BY l.linked_at;", new { provider = TuvimaIdSignIn.Provider, accountId }).ToList();
        return Task.FromResult<IReadOnlyList<TuvimaIdLinkedPerson>>(rows.Select(Map).ToList());
    }

    public Task MarkLapseNoticeShownAsync(Guid accountId, DateTimeOffset at, CancellationToken ct = default) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            connection.Execute(new CommandDefinition(
                """
                INSERT INTO tuvima_id_person_state (external_login_id, lapse_notice_shown_at)
                SELECT id, @at FROM account_external_logins WHERE provider = @provider AND account_id = @accountId
                ON CONFLICT(external_login_id) DO UPDATE SET lapse_notice_shown_at = COALESCE(tuvima_id_person_state.lapse_notice_shown_at, excluded.lapse_notice_shown_at);
                """,
                new { at = Text(at), provider = TuvimaIdSignIn.Provider, accountId }, transaction, cancellationToken: token));
        }, ct);

    public Task ClearLapseNoticesAsync(CancellationToken ct = default) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            connection.Execute(new CommandDefinition(
                "UPDATE tuvima_id_person_state SET lapse_notice_shown_at = NULL WHERE lapse_notice_shown_at IS NOT NULL;",
                transaction: transaction, cancellationToken: token));
        }, ct);

    private static TuvimaIdLinkedPerson Map(PersonRow row) =>
        new(row.ExternalLoginId, row.AccountId, row.NeedsLocalPassword != 0, Parse(row.EmailCheckNeededAt), Parse(row.LapseNoticeShownAt));

    private static string Text(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset? Parse(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value) ? value : null;

    private sealed class LoginRow
    {
        public Guid Id { get; set; }
        public Guid AccountId { get; set; }
    }

    private sealed class PersonRow
    {
        public Guid ExternalLoginId { get; set; }
        public Guid AccountId { get; set; }
        public long NeedsLocalPassword { get; set; }
        public string? EmailCheckNeededAt { get; set; }
        public string? LapseNoticeShownAt { get; set; }
    }
}
