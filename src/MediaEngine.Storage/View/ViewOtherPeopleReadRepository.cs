using System.Data;
using Dapper;

namespace MediaEngine.Storage.View;

/// <summary>One person of another household, with whether they have a personal space.</summary>
public sealed class ViewOtherPersonRow
{
    public Guid HouseholdId { get; set; }
    public string HouseholdName { get; set; } = "";
    public Guid ProfileId { get; set; }
    public string DisplayName { get; set; } = "";
    public string? AvatarColor { get; set; }
    public bool HasPersonalSpace { get; set; }
}

/// <summary>One recorded opening of a household's photos.</summary>
public sealed class ViewOtherViewRow
{
    public long Id { get; set; }
    public string ViewedAt { get; set; } = "";
    public string SubjectType { get; set; } = "";
    public string SubjectId { get; set; } = "";
    public string? ViewerName { get; set; }
}

/// <summary>Read blueprint for the "Other people" views of a household's photos.</summary>
public static class ViewOtherPeopleReadRepository
{
    /// <summary>The time text of the latest recorded opening of one space by one account; null when none is recorded.</summary>
    public static string? QueryLatestOpening(
        IDbConnection connection, string openedEventType, Guid accountId, string subjectType, string subjectId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.ExecuteScalar<string?>(new CommandDefinition("""
            SELECT MAX(occurred_at) FROM authorization_audit_events
             WHERE event_type = @OpenedEventType AND actor_account_id = @accountId
               AND subject_type = @subjectType AND subject_id = @subjectId;
            """, new { OpenedEventType = openedEventType, accountId, subjectType, subjectId }, cancellationToken: ct));
    }

    /// <summary>The household a profile belongs to; null when it has none.</summary>
    public static Guid? QueryHouseholdOfProfile(IDbConnection connection, Guid profileId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.ExecuteScalar<Guid?>(new CommandDefinition(
            "SELECT household_id FROM profiles WHERE id = @profileId;", new { profileId }, cancellationToken: ct));
    }

    /// <summary>Every person of every household other than <paramref name="own"/> (all of them when it is null).</summary>
    public static List<ViewOtherPersonRow> QueryOtherPeople(IDbConnection connection, Guid? own, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<ViewOtherPersonRow>(new CommandDefinition("""
            SELECT h.id AS HouseholdId, h.name AS HouseholdName, p.id AS ProfileId, p.display_name AS DisplayName,
                   p.avatar_color AS AvatarColor,
                   EXISTS (SELECT 1 FROM view_personal_spaces s WHERE s.owner_profile_id = p.id) AS HasPersonalSpace
              FROM households h
              JOIN profiles p ON p.household_id = h.id
             WHERE (@own IS NULL OR h.id <> @own)
             ORDER BY h.name COLLATE NOCASE, p.display_name COLLATE NOCASE;
            """, new { own }, cancellationToken: ct)).ToList();
    }

    /// <summary>One page (plus one row) of the recorded openings shown to a person; the arguments are the same values the page read used.</summary>
    public static List<ViewOtherViewRow> QueryOpenings(
        IDbConnection connection, string openedEventType, string personalSubject, string sharedSubject, string? household,
        bool includesSharedLibrary, string own, int limit, int offset, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<ViewOtherViewRow>(new CommandDefinition("""
            SELECT e.id AS Id, e.occurred_at AS ViewedAt, e.subject_type AS SubjectType,
                   vp.display_name AS ViewerName
              FROM authorization_audit_events e
              LEFT JOIN profiles vp ON vp.id = e.actor_profile_id
             WHERE e.event_type = @OpenedEventType
               AND json_extract(e.changes_json, '$.household_id') = @household
               AND ((e.subject_type = @personal AND e.subject_id = @own)
                    OR (@includesSharedLibrary = 1 AND e.subject_type = @shared AND e.subject_id = @household))
             ORDER BY e.occurred_at DESC, e.id DESC
             LIMIT @limit OFFSET @offset;
            """, new
        {
            OpenedEventType = openedEventType,
            personal = personalSubject,
            shared = sharedSubject,
            household,
            includesSharedLibrary = includesSharedLibrary ? 1 : 0,
            own,
            limit,
            offset
        }, cancellationToken: ct)).ToList();
    }
}
