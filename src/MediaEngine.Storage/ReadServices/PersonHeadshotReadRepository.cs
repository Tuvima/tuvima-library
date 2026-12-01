using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.ReadServices;

/// <summary>Reads the preferred Headshot picture of people.</summary>
public sealed class PersonHeadshotReadRepository(IDatabaseConnection db)
{
    /// <summary>The preferred Headshot of each person in one statement: the person and the picture's saved file path.</summary>
    public Task<IReadOnlyList<(Guid PersonId, string? LocalImagePath)>> ReadPreferredAsync(IEnumerable<Guid> personIds)
    {
        var blobs = personIds.Distinct().Select(GuidSql.ToBlob).ToArray();
        if (blobs.Length == 0)
        {
            return Task.FromResult<IReadOnlyList<(Guid PersonId, string? LocalImagePath)>>([]);
        }

        using var conn = db.CreateConnection();
        var rows = conn.Query<PreferredHeadshotRow>(
            """
            SELECT entity_id AS EntityId, local_image_path AS LocalImagePath
            FROM entity_assets
            WHERE asset_type = 'Headshot' AND is_preferred = 1 AND entity_id IN @ids;
            """,
            new { ids = blobs });
        return Task.FromResult<IReadOnlyList<(Guid PersonId, string? LocalImagePath)>>(rows.Select(row => (GuidSql.FromDb(row.EntityId), row.LocalImagePath)).ToList());
    }

    private sealed class PreferredHeadshotRow
    {
        public byte[] EntityId { get; init; } = [];
        public string? LocalImagePath { get; init; }
    }
}
