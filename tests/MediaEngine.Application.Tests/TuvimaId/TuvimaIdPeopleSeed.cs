using Dapper;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>One person made in a test data store: a local account that signed in with Tuvima ID, with the sessions that sign-in opened.</summary>
internal sealed record SeededPerson(Guid AccountId, Guid ExternalLoginId, string Subject, Guid TuvimaSessionId, Guid PasswordSessionId);

/// <summary>Makes people in the real temporary data store of a <see cref="TuvimaIdWorld"/>, the way a Tuvima ID sign-in leaves them.</summary>
internal static class TuvimaIdPeopleSeed
{
    public static SeededPerson Seed(TuvimaIdWorld world, string? subject = null, bool withLocalPassword = false, string provider = TuvimaIdSignIn.Provider)
    {
        subject ??= "sub-" + Guid.NewGuid().ToString("N");
        var accountId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var loginId = Guid.NewGuid();
        var tuvimaSession = Guid.NewGuid();
        var passwordSession = Guid.NewGuid();
        var now = world.Clock.GetUtcNow();
        var text = now.ToString("O");

        using var connection = world.Database.CreateConnection();
        connection.Execute(
            "INSERT INTO profiles (id, display_name, avatar_color, role, created_at) VALUES (@profileId, 'Person', '#000000', 'StandardUser', @text);" +
            "INSERT INTO accounts (id, sign_in_name, normalized_sign_in_name, created_at, updated_at, profile_id) VALUES (@accountId, hex(@accountId), hex(@accountId), @text, @text, @profileId);" +
            "INSERT INTO account_external_logins (id, account_id, provider, issuer, subject, linked_at) VALUES (@loginId, @accountId, @provider, @issuer, @subject, @text);",
            new { profileId, accountId, loginId, provider, issuer = FakeTuvimaId.Issuer.AbsoluteUri, subject, text });
        InsertSession(connection, tuvimaSession, accountId, profileId, "Oidc", "external:" + provider.ToLowerInvariant(), text, now);
        InsertSession(connection, passwordSession, accountId, profileId, "Password", "password-stamp", text, now);
        if (withLocalPassword)
        {
            connection.Execute(
                "INSERT INTO account_credentials (id, account_id, credential_kind, secret_hash, hash_scheme, hash_version, security_stamp, created_at, updated_at) " +
                "VALUES (@id, @accountId, 'Password', 'hash', 'test', 1, 'stamp', @text, @text);",
                new { id = Guid.NewGuid(), accountId, text });
        }

        return new SeededPerson(accountId, loginId, subject, tuvimaSession, passwordSession);
    }

    public static bool SessionIsActive(TuvimaIdWorld world, Guid sessionId)
    {
        using var connection = world.Database.CreateConnection();
        return connection.ExecuteScalar<int>("SELECT COUNT(*) FROM auth_sessions WHERE id = @sessionId AND revoked_at IS NULL;", new { sessionId }) == 1;
    }

    public static bool AccountExists(TuvimaIdWorld world, Guid accountId)
    {
        using var connection = world.Database.CreateConnection();
        return connection.ExecuteScalar<int>("SELECT COUNT(*) FROM accounts WHERE id = @accountId;", new { accountId }) == 1;
    }

    public static int ExternalLoginCount(TuvimaIdWorld world, Guid accountId)
    {
        using var connection = world.Database.CreateConnection();
        return connection.ExecuteScalar<int>("SELECT COUNT(*) FROM account_external_logins WHERE account_id = @accountId;", new { accountId });
    }

    /// <summary>Adds another profile (a Kids profile, say) and makes the given session act as it, the way choosing it from the household's profile choice does.</summary>
    public static Guid SwitchSessionToAnotherProfile(TuvimaIdWorld world, Guid sessionId)
    {
        var profileId = Guid.NewGuid();
        using var connection = world.Database.CreateConnection();
        connection.Execute(
            "INSERT INTO profiles (id, display_name, avatar_color, role, created_at) VALUES (@profileId, 'Kid', '#000000', 'RestrictedProfile', @text);" +
            "UPDATE auth_sessions SET active_profile_id = @profileId WHERE id = @sessionId;",
            new { profileId, sessionId, text = world.Clock.GetUtcNow().ToString("O") });
        return profileId;
    }

    public static bool ProfileExists(TuvimaIdWorld world, Guid profileId)
    {
        using var connection = world.Database.CreateConnection();
        return connection.ExecuteScalar<int>("SELECT COUNT(*) FROM profiles WHERE id = @profileId;", new { profileId }) == 1;
    }

    public static bool HasLocalPassword(TuvimaIdWorld world, Guid accountId)
    {
        using var connection = world.Database.CreateConnection();
        return connection.ExecuteScalar<int>("SELECT COUNT(*) FROM account_credentials WHERE account_id = @accountId;", new { accountId }) == 1;
    }

    private static void InsertSession(System.Data.IDbConnection connection, Guid id, Guid accountId, Guid profileId, string method, string stamp, string text, DateTimeOffset now) =>
        connection.Execute(
            "INSERT INTO auth_sessions (id, account_id, active_profile_id, token_hash, device_id, device_name, client, authentication_method, security_stamp, created_at, last_seen_at, expires_at) " +
            "VALUES (@id, @accountId, @profileId, @tokenHash, 'device', 'Device', 'Dashboard', @method, @stamp, @text, @text, @expires);",
            new { id, accountId, profileId, tokenHash = "hash-" + id.ToString("N"), method, stamp, text, expires = now.AddDays(30).ToString("O") });
}
