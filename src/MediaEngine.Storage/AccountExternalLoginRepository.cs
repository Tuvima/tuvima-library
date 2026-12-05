using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

public sealed class AccountExternalLoginRepository : IAccountExternalLoginRepository
{
    /// <summary>The reason written on a Tuvima ID sign-in that ended because the household's link moved to another person.</summary>
    public const string LinkMovedSessionReason = "tuvima_id_link_moved";

    /// <summary>The reason written on a Tuvima ID sign-in that ended because an administrator removed the household's link.</summary>
    public const string LinkRemovedSessionReason = "tuvima_id_link_removed";

    private readonly IDatabaseConnection _db;

    public AccountExternalLoginRepository(IDatabaseConnection db)
    {
        ArgumentNullException.ThrowIfNull(db);
        _db = db;
    }

    public Task<IReadOnlyList<AccountExternalLogin>> GetByAccountAsync(Guid accountId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        using var conn = _db.CreateConnection();
        var rows = conn.Query<AccountExternalLoginRow>("""
            SELECT id AS Id,
                   account_id AS AccountId,
                   provider AS Provider,
                   issuer AS Issuer,
                   subject AS Subject,
                   email AS Email,
                   display_name AS DisplayName,
                   linked_at AS LinkedAt,
                   last_login_at AS LastLoginAt,
                   linked_profile_id AS LinkedProfileId
            FROM account_external_logins
            WHERE account_id = @accountId
            ORDER BY linked_at ASC;
            """, new { accountId }).AsList();

        return Task.FromResult<IReadOnlyList<AccountExternalLogin>>(rows.Select(MapRow).ToList());
    }

    public Task<AccountExternalLogin?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        using var conn = _db.CreateConnection();
        var row = conn.QueryFirstOrDefault<AccountExternalLoginRow>("""
            SELECT id AS Id,
                   account_id AS AccountId,
                   provider AS Provider,
                   issuer AS Issuer,
                   subject AS Subject,
                   email AS Email,
                   display_name AS DisplayName,
                   linked_at AS LinkedAt,
                   last_login_at AS LastLoginAt,
                   linked_profile_id AS LinkedProfileId
            FROM account_external_logins
            WHERE id = @id
            LIMIT 1;
            """, new { id });

        return Task.FromResult(row is null ? null : MapRow(row));
    }

    public Task<AccountExternalLogin?> GetByProviderSubjectAsync(
        string provider,
        string issuer,
        string subject,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        using var conn = _db.CreateConnection();
        var row = conn.QueryFirstOrDefault<AccountExternalLoginRow>("""
            SELECT id AS Id,
                   account_id AS AccountId,
                   provider AS Provider,
                   issuer AS Issuer,
                   subject AS Subject,
                   email AS Email,
                   display_name AS DisplayName,
                   linked_at AS LinkedAt,
                   last_login_at AS LastLoginAt,
                   linked_profile_id AS LinkedProfileId
            FROM account_external_logins
            WHERE provider = @provider
              AND issuer = @issuer
              AND subject = @subject
            LIMIT 1;
            """, new { provider, issuer, subject });

        return Task.FromResult(row is null ? null : MapRow(row));
    }

    public Task<HouseholdLoginLinkResult> LinkToHouseholdAsync(AccountExternalLogin login, bool allowMove = true, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(login);

        return _db.ExecuteWriteAsync((conn, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            var household = HouseholdOf(conn, transaction, login.AccountId);
            if (household is null)
            {
                return new HouseholdLoginLinkResult(HouseholdLoginLinkOutcome.AccountHasNoHousehold, null);
            }

            var same = conn.QueryFirstOrDefault<AccountExternalLoginRow>("""
                SELECT id AS Id, account_id AS AccountId, provider AS Provider, issuer AS Issuer, subject AS Subject,
                       email AS Email, display_name AS DisplayName, linked_at AS LinkedAt, last_login_at AS LastLoginAt,
                       linked_profile_id AS LinkedProfileId
                FROM account_external_logins
                WHERE provider = @provider AND issuer = @issuer AND subject = @subject
                LIMIT 1;
                """, new { provider = login.Provider, issuer = login.Issuer, subject = login.Subject }, transaction);
            if (same is not null)
            {
                if (HouseholdOf(conn, transaction, same.AccountId) != household)
                {
                    return new HouseholdLoginLinkResult(HouseholdLoginLinkOutcome.IdentityInAnotherHousehold, null);
                }

                if (same.AccountId == login.AccountId)
                {
                    return new HouseholdLoginLinkResult(HouseholdLoginLinkOutcome.AlreadyLinkedToThisAccount, MapRow(same));
                }

                if (!allowMove)
                {
                    return new HouseholdLoginLinkResult(HouseholdLoginLinkOutcome.HeldByAnotherAccount, null);
                }

                // The person who held it must still be able to sign in away without it, or the move would shut them out.
                if (HolderWouldHaveNoOtherSignIn(conn, transaction, same.AccountId, same.Id))
                {
                    return new HouseholdLoginLinkResult(HouseholdLoginLinkOutcome.PreviousHolderWouldHaveNoSignIn, null);
                }

                // The sign-ins the previous holder opened with this Tuvima ID end in the same transaction as the move.
                EndTuvimaIdSessions(conn, transaction, same.AccountId, DateTimeOffset.UtcNow, LinkMovedSessionReason);
                // The linked profile is the profile of the person who linked, so a move to another person changes it with the holder.
                var movedProfile = ProfileOf(conn, transaction, login.AccountId);
                conn.Execute(
                    "UPDATE account_external_logins SET account_id = @accountId, linked_profile_id = @profileId WHERE id = @id;",
                    new { accountId = login.AccountId, profileId = movedProfile, id = same.Id }, transaction);
                same.AccountId = login.AccountId;
                same.LinkedProfileId = movedProfile;
                return new HouseholdLoginLinkResult(HouseholdLoginLinkOutcome.MovedToLinkingAccount, MapRow(same));
            }

            var other = conn.ExecuteScalar<int>("""
                SELECT COUNT(*)
                FROM account_external_logins l
                JOIN accounts a ON a.id = l.account_id
                JOIN profiles p ON p.id = a.profile_id
                WHERE l.provider = @provider AND p.household_id = @household;
                """, new { provider = login.Provider, household }, transaction);
            if (other > 0)
            {
                return new HouseholdLoginLinkResult(HouseholdLoginLinkOutcome.HouseholdHasAnotherLink, null);
            }

            login.LinkedProfileId = ProfileOf(conn, transaction, login.AccountId);
            InsertRow(conn, login, transaction);
            return new HouseholdLoginLinkResult(HouseholdLoginLinkOutcome.Linked, login);
        }, ct);
    }

    public Task<bool> RemoveHouseholdLinkAsync(Guid id, CancellationToken ct = default) =>
        _db.ExecuteWriteAsync((conn, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            var holder = conn.QueryFirstOrDefault<AccountExternalLoginRow>(
                "SELECT id AS Id, account_id AS AccountId, provider AS Provider FROM account_external_logins WHERE id = @id;",
                new { id }, transaction);
            if (holder is null || holder.Provider != TuvimaIdSignIn.Provider)
            {
                return false;
            }

            EndTuvimaIdSessions(conn, transaction, holder.AccountId, DateTimeOffset.UtcNow, LinkRemovedSessionReason);
            conn.Execute("DELETE FROM account_external_logins WHERE id = @id;", new { id }, transaction);
            return true;
        }, ct);

    // True when the account has no password, no passkey and no other outside sign-in besides the link being taken from it.
    private static bool HolderWouldHaveNoOtherSignIn(System.Data.IDbConnection conn, System.Data.IDbTransaction transaction, Guid accountId, Guid loginId) =>
        conn.ExecuteScalar<int>("""
            SELECT (SELECT COUNT(*) FROM account_credentials WHERE account_id = @accountId AND credential_kind = 'Password')
                 + (SELECT COUNT(*) FROM account_passkeys WHERE account_id = @accountId)
                 + (SELECT COUNT(*) FROM account_external_logins WHERE account_id = @accountId AND id <> @loginId);
            """, new { accountId, loginId }, transaction) == 0;

    // A session records the provider that opened it by its security stamp (external:tuvima_id), so those are the ones a Tuvima ID link ends.
    private static void EndTuvimaIdSessions(System.Data.IDbConnection conn, System.Data.IDbTransaction transaction, Guid accountId, DateTimeOffset at, string reason)
    {
        var stamp = "external:" + TuvimaIdSignIn.Provider.ToLowerInvariant();
        var sessions = conn.Query<Guid>(
            "SELECT id FROM auth_sessions WHERE account_id = @accountId AND revoked_at IS NULL AND security_stamp = @stamp;",
            new { accountId, stamp }, transaction).ToArray();
        if (sessions.Length == 0)
        {
            return;
        }

        conn.Execute(
            "UPDATE auth_sessions SET revoked_at = @at, revoked_reason = @reason WHERE account_id = @accountId AND revoked_at IS NULL AND security_stamp = @stamp;",
            new { at = at.ToString("O", System.Globalization.CultureInfo.InvariantCulture), reason, accountId, stamp }, transaction);
        conn.Execute(
            "DELETE FROM profile_admin_unlocks WHERE session_id IN @ids;",
            new { ids = sessions.Select(GuidSql.ToBlob).ToArray() }, transaction);
    }

    private static Guid? ProfileOf(System.Data.IDbConnection conn, System.Data.IDbTransaction transaction, Guid accountId) =>
        conn.QueryFirstOrDefault<Guid?>("SELECT profile_id FROM accounts WHERE id = @accountId;", new { accountId }, transaction);

    private static Guid? HouseholdOf(System.Data.IDbConnection conn, System.Data.IDbTransaction transaction, Guid accountId) =>
        conn.QueryFirstOrDefault<Guid?>(
            "SELECT p.household_id FROM accounts a JOIN profiles p ON p.id = a.profile_id WHERE a.id = @accountId;",
            new { accountId }, transaction);

    public Task InsertAsync(AccountExternalLogin login, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(login);

        using var conn = _db.CreateConnection();
        InsertRow(conn, login, transaction: null);
        return Task.CompletedTask;
    }

    private static void InsertRow(System.Data.IDbConnection conn, AccountExternalLogin login, System.Data.IDbTransaction? transaction) =>
        conn.Execute("""
            INSERT INTO account_external_logins
                (id, account_id, provider, issuer, subject, email, display_name, linked_at, last_login_at, linked_profile_id)
            VALUES
                (@id, @accountId, @provider, @issuer, @subject, @email, @displayName, @linkedAt, @lastLoginAt, @linkedProfileId);
            """, new
        {
            id = login.Id,
            accountId = login.AccountId,
            provider = login.Provider,
            issuer = login.Issuer,
            subject = login.Subject,
            email = login.Email,
            displayName = login.DisplayName,
            linkedAt = login.LinkedAt.ToString("O"),
            lastLoginAt = login.LastLoginAt?.ToString("O"),
            linkedProfileId = login.LinkedProfileId,
        }, transaction);

    public Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        using var conn = _db.CreateConnection();
        var rows = conn.Execute("DELETE FROM account_external_logins WHERE id = @id;", new { id });
        return Task.FromResult(rows > 0);
    }

    public Task<bool> TouchLastLoginAsync(Guid id, DateTimeOffset lastLoginAt, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        using var conn = _db.CreateConnection();
        var rows = conn.Execute("""
            UPDATE account_external_logins
            SET last_login_at = @lastLoginAt
            WHERE id = @id;
            """, new { id, lastLoginAt = lastLoginAt.ToString("O") });

        return Task.FromResult(rows > 0);
    }

    private sealed class AccountExternalLoginRow
    {
        public Guid Id { get; set; }
        public Guid AccountId { get; set; }
        public string Provider { get; set; } = string.Empty;
        public string Issuer { get; set; } = string.Empty;
        public string Subject { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string? DisplayName { get; set; }
        public string LinkedAt { get; set; } = string.Empty;
        public string? LastLoginAt { get; set; }
        public Guid? LinkedProfileId { get; set; }
    }

    private static AccountExternalLogin MapRow(AccountExternalLoginRow row) => new()
    {
        Id = row.Id,
        AccountId = row.AccountId,
        Provider = row.Provider,
        Issuer = row.Issuer,
        Subject = row.Subject,
        Email = row.Email,
        DisplayName = row.DisplayName,
        LinkedAt = DateTimeOffset.Parse(row.LinkedAt),
        LastLoginAt = string.IsNullOrWhiteSpace(row.LastLoginAt)
            ? null
            : DateTimeOffset.Parse(row.LastLoginAt),
        LinkedProfileId = row.LinkedProfileId,
    };
}
