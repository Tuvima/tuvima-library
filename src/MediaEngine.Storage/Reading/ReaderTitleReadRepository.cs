using System.Data;
using Dapper;

namespace MediaEngine.Storage.Reading;

/// <summary>
/// Read blueprint for the reader's top line: the catalogue facts about a title. Takes the caller's connection; which of the facts is
/// shown, and as what line, is decided by <c>ReaderTitleService</c>, never here. Presentation only: nothing here decides access.
/// </summary>
public static class ReaderTitleReadRepository
{
    /// <summary>
    /// The title, author, series and series position stored for this file or for the work it belongs to, the file's own facts first.
    /// </summary>
    public static List<(string Key, string Value)> QueryTopLineFacts(IDbConnection connection, Guid assetId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<(string Key, string Value)>(
            new CommandDefinition(
                """
                SELECT cv.key AS Key, cv.value AS Value
                FROM media_assets a
                JOIN editions e ON e.id = a.edition_id
                JOIN canonical_values cv ON cv.entity_id IN (a.id, e.work_id)
                WHERE a.id = @assetId
                  AND cv.key IN ('title', 'author', 'series', 'series_position')
                ORDER BY CASE WHEN cv.entity_id = a.id THEN 0 ELSE 1 END
                """,
                new { assetId },
                cancellationToken: ct)).AsList();
    }
}
