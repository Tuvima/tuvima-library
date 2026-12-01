using Dapper;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.ReadServices;

/// <summary>The saved genre and tag values the editor offers as suggestions. Anything in a Vault library is never offered.</summary>
public sealed class EditorSuggestionReadRepository(IDatabaseConnection db)
{
    public IReadOnlyList<string> ReadGenres(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        // Genres of anything in a Vault library are never offered as suggestions (Videos spec D17).
        var canonical = connection.Query<string>(new CommandDefinition(
            $"""
            SELECT value FROM canonical_value_arrays WHERE key = 'genre' AND NULLIF(TRIM(value), '') IS NOT NULL
              AND {VaultSql.NotVaultAnyEntity("canonical_value_arrays.entity_id")}
            UNION ALL
            SELECT value FROM canonical_values WHERE key = 'genre' AND NULLIF(TRIM(value), '') IS NOT NULL
              AND {VaultSql.NotVaultAnyEntity("canonical_values.entity_id")};
            """,
            cancellationToken: ct));
        var overrides = connection.Query<string?>(new CommandDefinition(
            $"SELECT json_extract(display_overrides_json, '$.genre') FROM works WHERE json_valid(display_overrides_json) AND {VaultSql.NotVaultEntity("works.id")};",
            cancellationToken: ct));
        return canonical.Concat(overrides.OfType<string>().Where(value => !string.IsNullOrWhiteSpace(value))).ToList();
    }

    public IReadOnlyList<string> ReadTags(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        // Tags of anything in a Vault library are never offered as suggestions (Videos spec D17).
        return connection.Query<string?>(new CommandDefinition(
                $"""
                WITH canonical_tag_values AS (
                    SELECT entity_id, value FROM canonical_value_arrays
                    WHERE key='custom_tags' AND NULLIF(TRIM(value), '') IS NOT NULL
                      AND {VaultSql.NotVaultAnyEntity("canonical_value_arrays.entity_id")}
                    UNION ALL
                    SELECT entity_id, value FROM canonical_values
                    WHERE key='custom_tags' AND NULLIF(TRIM(value), '') IS NOT NULL
                      AND {VaultSql.NotVaultAnyEntity("canonical_values.entity_id")}
                )
                SELECT tags.value
                  FROM canonical_tag_values tags
                 WHERE NOT EXISTS (
                    SELECT 1
                      FROM works owner
                      LEFT JOIN editions edition ON edition.work_id=owner.id
                      LEFT JOIN media_assets asset ON asset.edition_id=edition.id
                     WHERE (owner.id=tags.entity_id OR edition.id=tags.entity_id OR asset.id=tags.entity_id)
                       AND json_valid(owner.display_overrides_json)
                       AND json_type(owner.display_overrides_json, '$.custom_tags') IS NOT NULL
                 )
                   AND NOT EXISTS (
                    SELECT 1 FROM persons owner
                     WHERE owner.id=tags.entity_id
                       AND json_valid(owner.display_overrides_json)
                       AND json_type(owner.display_overrides_json, '$.custom_tags') IS NOT NULL
                 )
                UNION ALL
                SELECT json_extract(display_overrides_json, '$.custom_tags')
                  FROM works
                 WHERE json_valid(display_overrides_json)
                   AND NULLIF(TRIM(json_extract(display_overrides_json, '$.custom_tags')), '') IS NOT NULL
                   AND {VaultSql.NotVaultEntity("works.id")}
                UNION ALL
                SELECT json_extract(display_overrides_json, '$.custom_tags')
                  FROM persons
                 WHERE json_valid(display_overrides_json)
                   AND NULLIF(TRIM(json_extract(display_overrides_json, '$.custom_tags')), '') IS NOT NULL;
                """,
                cancellationToken: ct))
            .SelectMany(LibraryTagCatalog.ParseDisplayValue)
            .ToList();
    }
}
