using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

public sealed class WatchTogetherSettingsRepository(IDatabaseConnection db) : IWatchTogetherSettingsRepository
{
    public Task<WatchTogetherProfileSettings> GetAsync(Guid profileId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        var row = connection.QuerySingleOrDefault<(int AllowInvites, int KidsMayJoin)?>(new CommandDefinition(
            """
            SELECT allow_invites AS AllowInvites, kids_may_join AS KidsMayJoin
              FROM profile_watch_together_settings
             WHERE profile_id = @profileId;
            """,
            new { profileId }, cancellationToken: ct));
        return Task.FromResult(row is { } r
            ? new WatchTogetherProfileSettings(r.AllowInvites == 1, r.KidsMayJoin == 1)
            : WatchTogetherProfileSettings.Default);
    }

    public Task SaveAsync(Guid profileId, WatchTogetherProfileSettings settings, CancellationToken ct = default) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (connection.ExecuteScalar<long>(new CommandDefinition(
                    "SELECT COUNT(1) FROM profiles WHERE id = @profileId;",
                    new { profileId }, transaction, cancellationToken: token)) == 0)
            {
                throw new KeyNotFoundException($"Profile '{profileId:D}' was not found.");
            }

            connection.Execute(new CommandDefinition(
                """
                INSERT INTO profile_watch_together_settings (profile_id, allow_invites, kids_may_join, updated_at)
                VALUES (@profileId, @allowInvites, @kidsMayJoin, @updatedAt)
                ON CONFLICT(profile_id) DO UPDATE SET
                    allow_invites = excluded.allow_invites,
                    kids_may_join = excluded.kids_may_join,
                    updated_at = excluded.updated_at;
                """,
                new
                {
                    profileId,
                    allowInvites = settings.AllowInvites ? 1 : 0,
                    kidsMayJoin = settings.KidsMayJoin ? 1 : 0,
                    updatedAt = DateTimeOffset.UtcNow.ToString("O"),
                },
                transaction, cancellationToken: token));
        }, ct);

    public Task<bool> GetChatCardAgreedAsync(Guid profileId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        var agreed = connection.ExecuteScalar<long?>(new CommandDefinition(
            "SELECT chat_card_agreed FROM profile_watch_together_settings WHERE profile_id = @profileId;",
            new { profileId }, cancellationToken: ct));
        return Task.FromResult(agreed == 1);
    }

    public Task SetChatCardAgreedAsync(Guid profileId, bool agreed, CancellationToken ct = default) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (connection.ExecuteScalar<long>(new CommandDefinition(
                    "SELECT COUNT(1) FROM profiles WHERE id = @profileId;",
                    new { profileId }, transaction, cancellationToken: token)) == 0)
            {
                throw new KeyNotFoundException($"Profile '{profileId:D}' was not found.");
            }

            // A profile with no row gets the defaults for everything else (invites allowed, a Kid's profile may not join).
            connection.Execute(new CommandDefinition(
                """
                INSERT INTO profile_watch_together_settings (profile_id, chat_card_agreed, updated_at)
                VALUES (@profileId, @agreed, @updatedAt)
                ON CONFLICT(profile_id) DO UPDATE SET
                    chat_card_agreed = excluded.chat_card_agreed,
                    updated_at = excluded.updated_at;
                """,
                new { profileId, agreed = agreed ? 1 : 0, updatedAt = DateTimeOffset.UtcNow.ToString("O") },
                transaction, cancellationToken: token));
        }, ct);
}
