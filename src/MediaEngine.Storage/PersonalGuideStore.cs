using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

public sealed class PersonalGuideStore(IDatabaseConnection database)
{
    public sealed class Connection
    {
        public Guid Collection { get; init; }
        public Guid Source { get; init; }
        public Guid Target { get; init; }
        public string Note { get; init; } = "";
        public bool Enabled { get; init; }
    }

    public IReadOnlyList<Connection> Read(Guid owner, Guid? collection, Guid? source, CancellationToken ct)
    {
        using var db = database.CreateConnection();
        return db.Query<Connection>(new CommandDefinition("""
            SELECT collection_id AS Collection, source_work_id AS Source, target_work_id AS Target, note, enabled
            FROM profile_collection_guides
            WHERE profile_id=@owner AND (@collection IS NULL OR collection_id=@collection)
              AND (@source IS NULL OR (source_work_id=@source AND enabled=1))
            ORDER BY collection_id, source_work_id, target_work_id
            """, new { owner, collection, source }, cancellationToken: ct)).AsList();
    }

    public Task<bool> SaveAsync(Guid owner, Guid collection, bool enabled, Connection? change, CancellationToken ct)
        => database.ExecuteWriteAsync((db, transaction, token) =>
        {
            db.Execute(new CommandDefinition("""
                UPDATE profile_collection_guides SET enabled=@enabled WHERE profile_id=@owner AND collection_id=@collection
                """, new { owner, collection, enabled }, transaction, cancellationToken: token));
            if (change != null)
            {
                var sql = change.Note.Length == 0 ? """
                    DELETE FROM profile_collection_guides WHERE profile_id=@owner AND collection_id=@collection
                      AND source_work_id=@Source AND target_work_id=@Target
                    """ : """
                    INSERT INTO profile_collection_guides(profile_id,collection_id,source_work_id,target_work_id,note,enabled)
                    VALUES(@owner,@collection,@Source,@Target,@Note,@enabled)
                    ON CONFLICT(profile_id,collection_id,source_work_id,target_work_id)
                    DO UPDATE SET note=excluded.note, enabled=excluded.enabled
                    """;
                db.Execute(new CommandDefinition(sql, new { owner, collection, enabled, change.Source, change.Target, change.Note },
                    transaction, cancellationToken: token));
            }
            return true;
        }, ct);
}
