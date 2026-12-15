using Dapper;
using MediaEngine.Storage.Contracts;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.ReadServices;

/// <summary>A person's saved display overrides and when the person was last changed.</summary>
public sealed record PersonEditorStateRow(string? DisplayOverridesJson, string? UpdatedAt);

/// <summary>One line of a person's change history.</summary>
public sealed record PersonHistoryRow(long Id, string OccurredAt, string ActionType, string? Detail, Guid? ProfileId);

/// <summary>
/// Reads and saves what the person editor shows: the saved overrides, the person's history, and (inside the write turn the caller opens)
/// the override update with its activity line.
/// </summary>
public sealed class PersonEditorDataRepository(IDatabaseConnection db)
{
    public static bool LinkUnmatchedPerson(SqliteConnection conn, SqliteTransaction tx, Guid id, string name, string qid) =>
        conn.Execute("""
            UPDATE persons SET wikidata_qid = @qid
            WHERE id = @id AND name = @name AND is_group = 0 AND COALESCE(wikidata_qid, '') = ''
              AND NOT EXISTS (SELECT 1 FROM persons WHERE wikidata_qid = @qid COLLATE NOCASE)
            """, new { id, name, qid }, tx) == 1;

    /// <summary>The saved overrides and last change time of a person, or null for an unknown person.</summary>
    public PersonEditorStateRow? ReadState(Guid personId)
    {
        using var conn = db.CreateConnection();
        return conn.QueryFirstOrDefault<PersonEditorStateRow>("""
            SELECT p.display_overrides_json AS DisplayOverridesJson,
                   COALESCE((SELECT MAX(activity.occurred_at)
                      FROM system_activity activity
                     WHERE activity.entity_id=p.id AND activity.entity_type='Person'), '') AS UpdatedAt
            FROM persons p
            WHERE p.id = @personId
            LIMIT 1;
            """, new { personId });
    }

    /// <summary>The newest 200 history lines of a person.</summary>
    public IReadOnlyList<PersonHistoryRow> ReadHistory(Guid personId)
    {
        using var conn = db.CreateConnection();
        return conn.Query<PersonHistoryRow>("""
            SELECT id AS Id, occurred_at AS OccurredAt, action_type AS ActionType,
                   detail AS Detail, profile_id AS ProfileId
            FROM system_activity
            WHERE entity_id = @personId AND entity_type = 'Person'
            ORDER BY occurred_at DESC
            LIMIT 200;
            """, new { personId }).ToList();
    }

    /// <summary>The saved overrides text of a person.</summary>
    public string? ReadDisplayOverridesJson(Guid personId)
    {
        using var conn = db.CreateConnection();
        return conn.QueryFirstOrDefault<string?>(
            "SELECT display_overrides_json FROM persons WHERE id = @personId LIMIT 1;",
            new { personId });
    }

    /// <summary>The saved overrides text of a person, read inside the caller's write turn.</summary>
    public static string? ReadDisplayOverridesJson(SqliteConnection conn, SqliteTransaction tx, Guid personId) =>
        conn.QueryFirstOrDefault<string?>("""
            SELECT display_overrides_json FROM persons WHERE id=@personId LIMIT 1;
            """, new { personId }, tx);

    /// <summary>Replaces the overrides only while they still read <paramref name="currentJson"/>; returns how many rows changed.</summary>
    public static int UpdateDisplayOverrides(SqliteConnection conn, SqliteTransaction tx, Guid personId, string? nextJson, string? currentJson) =>
        conn.Execute("""
            UPDATE persons SET display_overrides_json=@json
            WHERE id=@personId AND display_overrides_json IS @currentJson;
            """, new { personId, json = nextJson, currentJson }, tx);

    /// <summary>Records that a person's details were changed by hand.</summary>
    public static void InsertManualOverrideActivity(
        SqliteConnection conn, SqliteTransaction tx, string actionType, Guid personId, Guid? profileId, string changesJson, string detail) =>
        conn.Execute("""
            INSERT INTO system_activity (action_type, entity_id, entity_type, profile_id, changes_json, detail)
            VALUES (@actionType, @personId, 'Person', @profileId, @changes, @detail);
            """, new
        {
            actionType,
            personId,
            profileId,
            changes = changesJson,
            detail,
        }, tx);
}
