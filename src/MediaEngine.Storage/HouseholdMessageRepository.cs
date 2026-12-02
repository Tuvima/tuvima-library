using System.Globalization;
using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

/// <summary>SQLite implementation of <see cref="IHouseholdMessageRepository"/>, backed by <c>household_messages</c> and its two child tables.</summary>
public sealed class HouseholdMessageRepository(IDatabaseConnection db) : IHouseholdMessageRepository
{
    private const string MessageColumns =
        "m.id AS Id, m.body AS Body, m.audience AS Audience, m.sent_by_profile_id AS SentByProfileId, m.created_at AS CreatedAt, m.expires_at AS ExpiresAt";

    public Task<HouseholdMessage> AddAsync(
        string body,
        IReadOnlyCollection<Guid>? recipients,
        Guid? sentByProfileId,
        DateTimeOffset now,
        TimeSpan retention,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(body);
        var distinct = recipients?.Distinct().ToList();
        if (distinct is { Count: 0 })
        {
            throw new ArgumentException("Choose at least one person, or send the message to everyone.", nameof(recipients));
        }

        var message = new HouseholdMessage(
            Guid.CreateVersion7(),
            body,
            distinct is null ? HouseholdMessageAudiences.Everyone : HouseholdMessageAudiences.Chosen,
            sentByProfileId,
            now,
            now + retention);
        return db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (distinct is not null)
            {
                var found = connection.ExecuteScalar<long>(new CommandDefinition(
                    "SELECT COUNT(*) FROM profiles WHERE id IN @ids;",
                    new { ids = distinct.Select(GuidSql.ToBlob).ToArray() }, transaction, cancellationToken: token));
                if (found != distinct.Count)
                {
                    throw new ArgumentException("One of the people chosen was not found.", nameof(recipients));
                }
            }

            connection.Execute(new CommandDefinition(
                """
                INSERT INTO household_messages (id, body, audience, sent_by_profile_id, created_at, expires_at)
                VALUES (@id, @body, @audience, @sentBy, @createdAt, @expiresAt);
                """,
                new
                {
                    id = message.Id,
                    body = message.Body,
                    audience = message.Audience,
                    sentBy = message.SentByProfileId,
                    createdAt = Iso(message.CreatedAt),
                    expiresAt = Iso(message.ExpiresAt),
                }, transaction, cancellationToken: token));
            foreach (var profileId in distinct ?? [])
            {
                connection.Execute(new CommandDefinition(
                    "INSERT INTO household_message_recipients (message_id, profile_id) VALUES (@messageId, @profileId);",
                    new { messageId = message.Id, profileId }, transaction, cancellationToken: token));
            }

            return message;
        }, ct);
    }

    public Task<IReadOnlyList<HouseholdMessage>> ListForProfileAsync(Guid profileId, DateTimeOffset now, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        var rows = connection.Query<MessageRow>(new CommandDefinition(
            $"""
            SELECT {MessageColumns}
              FROM household_messages m
             WHERE m.expires_at > @now
               AND (m.audience = 'everyone'
                    OR EXISTS (SELECT 1 FROM household_message_recipients r WHERE r.message_id = m.id AND r.profile_id = @profileId))
               AND NOT EXISTS (SELECT 1 FROM household_message_dismissals d WHERE d.message_id = m.id AND d.profile_id = @profileId)
             ORDER BY m.created_at DESC, m.id DESC;
            """,
            new { profileId, now = Iso(now) }, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<HouseholdMessage>>(rows.Select(Map).ToList());
    }

    public Task<bool> DismissAsync(Guid messageId, Guid profileId, DateTimeOffset now, CancellationToken ct = default) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            var visible = connection.ExecuteScalar<long>(new CommandDefinition(
                """
                SELECT COUNT(*) FROM household_messages m
                 WHERE m.id = @messageId AND m.expires_at > @now
                   AND (m.audience = 'everyone'
                        OR EXISTS (SELECT 1 FROM household_message_recipients r WHERE r.message_id = m.id AND r.profile_id = @profileId));
                """,
                new { messageId, profileId, now = Iso(now) }, transaction, cancellationToken: token));
            if (visible == 0 || connection.ExecuteScalar<long>(new CommandDefinition(
                    "SELECT COUNT(*) FROM profiles WHERE id = @profileId;", new { profileId }, transaction, cancellationToken: token)) == 0)
            {
                return false;
            }

            connection.Execute(new CommandDefinition(
                "INSERT OR IGNORE INTO household_message_dismissals (message_id, profile_id, dismissed_at) VALUES (@messageId, @profileId, @at);",
                new { messageId, profileId, at = Iso(now) }, transaction, cancellationToken: token));
            return true;
        }, ct);

    public Task<int> DeleteExpiredAsync(DateTimeOffset now, CancellationToken ct = default) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            return connection.Execute(new CommandDefinition(
                "DELETE FROM household_messages WHERE expires_at <= @now;",
                new { now = Iso(now) }, transaction, cancellationToken: token));
        }, ct);

    internal static string Iso(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static HouseholdMessage Map(MessageRow row) => new(
        row.Id, row.Body, row.Audience, row.SentByProfileId,
        DateTimeOffset.Parse(row.CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        DateTimeOffset.Parse(row.ExpiresAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

    private sealed class MessageRow
    {
        public Guid Id { get; set; }
        public string Body { get; set; } = string.Empty;
        public string Audience { get; set; } = string.Empty;
        public Guid? SentByProfileId { get; set; }
        public string CreatedAt { get; set; } = string.Empty;
        public string ExpiresAt { get; set; } = string.Empty;
    }
}
