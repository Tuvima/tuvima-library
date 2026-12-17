using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

/// <summary>Presentation choices never change the source collection or membership.</summary>
public sealed class CollectionPresentationRepository(IDatabaseConnection database)
{
    public sealed class Choice
    {
        public string IdentityKey { get; init; } = "";
        public string? DisplayName { get; init; }
        public bool Hidden { get; init; }
    }

    public async Task<Dictionary<string, Choice>> ReadAsync(CancellationToken ct)
    {
        using var connection = database.CreateConnection();
        var rows = await connection.QueryAsync<Choice>(new CommandDefinition(
            "SELECT identity_key AS IdentityKey, display_name AS DisplayName, hidden AS Hidden FROM collection_presentation",
            cancellationToken: ct));
        return rows.ToDictionary(row => row.IdentityKey, StringComparer.Ordinal);
    }

    public Task<bool> SetAsync(string identity, string? name, bool? hidden, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, transaction, token) => connection.Execute(new CommandDefinition(
            hidden.HasValue
                ? """
                  INSERT INTO collection_presentation(identity_key, hidden) VALUES (@identity, @hidden)
                  ON CONFLICT(identity_key) DO UPDATE SET hidden=excluded.hidden
                  """
                : """
                  INSERT INTO collection_presentation(identity_key, display_name) VALUES (@identity, @name)
                  ON CONFLICT(identity_key) DO UPDATE SET display_name=excluded.display_name
                  """, new { identity, name, hidden }, transaction, cancellationToken: token))
            == 1, ct);

    public async Task<HashSet<Guid>> HomeExclusionsAsync(Guid profileId, CancellationToken ct)
    {
        using var connection = database.CreateConnection();
        return (await connection.QueryAsync<Guid>(new CommandDefinition(
            "SELECT item_id FROM profile_home_exclusions WHERE profile_id=@profileId",
            new { profileId }, cancellationToken: ct))).ToHashSet();
    }

    public Task SetHomeAsync(Guid profileId, Guid itemId, bool remove, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, transaction, token) => connection.Execute(new CommandDefinition(
            remove
                ? "INSERT OR IGNORE INTO profile_home_exclusions(profile_id,item_id) VALUES (@profileId,@itemId)"
                : "DELETE FROM profile_home_exclusions WHERE profile_id=@profileId AND item_id=@itemId",
            new { profileId, itemId }, transaction, cancellationToken: token)), ct);
}
