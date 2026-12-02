using System.Globalization;
using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

/// <summary>The single Tuvima ID link row (see <see cref="ITuvimaIdLinkRepository"/>). Never logs or returns the private key, which is not stored here.</summary>
public sealed class TuvimaIdLinkRepository(IDatabaseConnection db) : ITuvimaIdLinkRepository
{
    private const string SelectRow =
        """
        SELECT installation_id AS InstallationId, server_id AS ServerId, client_id AS ClientId, server_name AS ServerName,
               hostname AS Hostname, plan_proof AS PlanProof, plan_proof_fetched_at AS PlanProofFetchedAt,
               key_thumbprint AS KeyThumbprint, linked_at AS LinkedAt, dropped_by_tuvima_id_at AS DroppedByTuvimaIdAt, created_at AS CreatedAt
          FROM tuvima_id_link
         WHERE id = 1;
        """;

    public Task<TuvimaIdLinkRecord?> GetAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        return Task.FromResult(Read(connection, null, ct));
    }

    public Task<TuvimaIdLinkRecord> EnsureInstallationAsync(string installationId, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installationId);
        return db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            connection.Execute(new CommandDefinition(
                """
                INSERT INTO tuvima_id_link (id, installation_id, created_at)
                VALUES (1, @installationId, @createdAt)
                ON CONFLICT(id) DO NOTHING;
                """,
                new { installationId, createdAt = now.ToString("O", CultureInfo.InvariantCulture) },
                transaction, cancellationToken: token));
            return Read(connection, transaction, token)!;
        }, ct);
    }

    public Task SaveLinkAsync(TuvimaIdLinkDetails details, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(details);
        return db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(details.InstallationIdIfMissing))
            {
                connection.Execute(new CommandDefinition(
                    """
                    INSERT INTO tuvima_id_link (id, installation_id, created_at)
                    VALUES (1, @installationId, @createdAt)
                    ON CONFLICT(id) DO NOTHING;
                    """,
                    new { installationId = details.InstallationIdIfMissing, createdAt = details.LinkedAt.ToString("O", CultureInfo.InvariantCulture) },
                    transaction, cancellationToken: token));
            }

            var changed = connection.Execute(new CommandDefinition(
                """
                UPDATE tuvima_id_link
                   SET server_id = @serverId, client_id = @clientId, server_name = @serverName, hostname = @hostname,
                       plan_proof = @planProof, plan_proof_fetched_at = @fetchedAt, key_thumbprint = @keyThumbprint, linked_at = @linkedAt,
                       dropped_by_tuvima_id_at = NULL
                 WHERE id = 1;
                """,
                new
                {
                    serverId = details.ServerId,
                    clientId = details.ClientId,
                    serverName = details.ServerName,
                    hostname = details.Hostname,
                    planProof = details.PlanProof,
                    fetchedAt = details.PlanProof is null ? null : details.LinkedAt.ToString("O", CultureInfo.InvariantCulture),
                    keyThumbprint = details.KeyThumbprint,
                    linkedAt = details.LinkedAt.ToString("O", CultureInfo.InvariantCulture),
                },
                transaction, cancellationToken: token));
            if (changed == 0)
            {
                throw new InvalidOperationException("There is no Tuvima ID installation record to link.");
            }
        }, ct);
    }

    public Task SavePlanProofAsync(string planProof, DateTimeOffset fetchedAt, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(planProof);
        return db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            connection.Execute(new CommandDefinition(
                "UPDATE tuvima_id_link SET plan_proof = @planProof, plan_proof_fetched_at = @fetchedAt WHERE id = 1 AND server_id IS NOT NULL;",
                new { planProof, fetchedAt = fetchedAt.ToString("O", CultureInfo.InvariantCulture) },
                transaction, cancellationToken: token));
        }, ct);
    }

    public Task SaveKeyThumbprintAsync(string keyThumbprint, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyThumbprint);
        return db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            connection.Execute(new CommandDefinition(
                "UPDATE tuvima_id_link SET key_thumbprint = @keyThumbprint WHERE id = 1;",
                new { keyThumbprint }, transaction, cancellationToken: token));
        }, ct);
    }

    public Task MarkDroppedByTuvimaIdAsync(DateTimeOffset at, CancellationToken ct = default) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            connection.Execute(new CommandDefinition(
                "UPDATE tuvima_id_link SET dropped_by_tuvima_id_at = @at WHERE id = 1 AND server_id IS NOT NULL;",
                new { at = at.ToString("O", CultureInfo.InvariantCulture) }, transaction, cancellationToken: token));
        }, ct);

    public Task ClearAsync(CancellationToken ct = default) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            connection.Execute(new CommandDefinition("DELETE FROM tuvima_id_link WHERE id = 1;", transaction: transaction, cancellationToken: token));
        }, ct);

    private static TuvimaIdLinkRecord? Read(System.Data.IDbConnection connection, System.Data.IDbTransaction? transaction, CancellationToken ct)
    {
        var row = connection.QuerySingleOrDefault<Row>(new CommandDefinition(SelectRow, transaction: transaction, cancellationToken: ct));
        return row is null
            ? null
            : new TuvimaIdLinkRecord(
                row.InstallationId, row.ServerId, row.ClientId, row.ServerName, row.Hostname, row.PlanProof,
                Parse(row.PlanProofFetchedAt), row.KeyThumbprint, Parse(row.LinkedAt), Parse(row.DroppedByTuvimaIdAt), Parse(row.CreatedAt)!.Value);
    }

    private static DateTimeOffset? Parse(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value) ? value : null;

    private sealed class Row
    {
        public string InstallationId { get; set; } = string.Empty;
        public string? ServerId { get; set; }
        public string? ClientId { get; set; }
        public string? ServerName { get; set; }
        public string? Hostname { get; set; }
        public string? PlanProof { get; set; }
        public string? PlanProofFetchedAt { get; set; }
        public string? KeyThumbprint { get; set; }
        public string? LinkedAt { get; set; }
        public string? DroppedByTuvimaIdAt { get; set; }
        public string CreatedAt { get; set; } = string.Empty;
    }
}
