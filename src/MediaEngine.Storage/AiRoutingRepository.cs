using Dapper;
using MediaEngine.Contracts.Ai;
using MediaEngine.Domain;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.Contracts;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage;

public sealed record VerifiedModel(Guid Id, string Origin, string Model, string? ProtectedKey, bool Direct);
public sealed record MoodEvidence(Guid Work, Guid Claim, string Description, string Category, string Library);

/// <summary>One server-owned routing policy. Secrets and live verification never travel with backups.</summary>
public sealed partial class AiRoutingRepository(IDatabaseConnection db)
{
    private const string PendingApproval = "pending";
    private static AiRoute Read(SqliteConnection c, SqliteTransaction? tx = null)
    {
        var row = c.QuerySingle<(long Revision, long Generation, string Default, string Mood, bool Local, string Since, Guid? Cursor)>(
            "SELECT revision,route_revision,library_default,mood_choice,analysis_local,since_utc,cursor_id FROM ai_routing WHERE singleton=1", transaction: tx);
        return new(row.Revision, row.Generation, row.Default, row.Mood, row.Local, row.Since, row.Cursor);
    }

    /// <summary>Initialize once, after restore and before model downloads or scheduled work.</summary>
    public Task<int> InitializeAsync(bool existingInsights, CancellationToken ct = default) =>
        db.ExecuteWriteAsync((c, tx, _) => c.Execute("""
            UPDATE ai_routing SET revision=1,mood_choice=@choice,analysis_local=@existingInsights
            WHERE singleton=1 AND revision=0
            """, new { choice = existingInsights ? "builtin" : "inherit", existingInsights }, tx), ct);

    public AiRoute Current()
    {
        using var c = db.CreateConnection();
        return Read(c);
    }

    public Task<AiRoutingSummary> SummaryAsync(bool enabled, CancellationToken ct) =>
        db.ExecuteReadAsync((c, tx, _) =>
        {
            var r = Read(c, tx);
            var items = c.Query<(Guid Id, string Name, string Origin, string Model, long Verified, long Count, long Ok, string? Last, bool Direct)>("""
                SELECT s.id,s.name,s.origin,s.model,COALESCE(a.expires > unixepoch(),0),
                       count(m.fingerprint),coalesce(sum(m.outcome='Completed'),0),
                       (SELECT outcome FROM ai_mood_attempts WHERE task='mood' AND service_id=s.id ORDER BY started DESC,rowid DESC LIMIT 1),s.direct
                FROM ai_services s LEFT JOIN ai_service_access a ON a.service_id=s.id
                LEFT JOIN ai_mood_attempts m ON m.task='mood' AND m.service_id=s.id AND m.started >= unixepoch('now','-30 days')
                GROUP BY s.id ORDER BY s.name
                """, transaction: tx)
                .Select(x => new AiServiceSummary(x.Id, x.Name, x.Origin, x.Model, x.Verified == 1,
                    (int)x.Count, (int)x.Ok, x.Last, x.Direct)).ToArray();
            return new AiRoutingSummary(r.Revision, r.Default, r.Mood, r.AnalysisLocal, items, enabled, Settings(c, tx, r, true), MoodNeedsApproval: r.Since == PendingApproval);
        }, ct);

    public VerifiedModel? Verified(string destination)
    {
        if (!Guid.TryParseExact(destination, "D", out var id))
        {
            return null;
        }

        using var c = db.CreateConnection();
        var row = c.QuerySingleOrDefault<(string Origin, string Model, string? Key, bool Direct)>("""
            SELECT origin,model,protected_key,direct FROM ai_services JOIN ai_service_access ON service_id=id
            WHERE id=@id AND expires>unixepoch()
            """, new { id });
        return row.Origin is null ? null : new(id, row.Origin, row.Model, row.Key, row.Direct);
    }

    public Task<bool> SaveAsync(AiRoutingChange change, string? encrypted, CancellationToken ct) =>
        db.ExecuteWriteAsync((c, tx, _) =>
        {
            var r = Read(c, tx);
            if (r.Revision != change.Revision)
            {
                return false;
            }

            if (change.ServiceId is { } service && change.Operation is "remove" or "connect" &&
                c.ExecuteScalar<int>("SELECT count(*) FROM ai_services WHERE id=@service AND origin LIKE 'cloud:%'", new { service }, tx) != 0)
            {
                return false;
            }

            var next = r;
            var reset = false;
            switch (change.Operation)
            {
                case "connect":
                    if (change.Origin?.StartsWith(Hosted, StringComparison.OrdinalIgnoreCase) == true)
                    {
                        return false;
                    }

                    var id = change.ServiceId ?? Guid.NewGuid();
                    if (change.ServiceId.HasValue && c.ExecuteScalar<int>("SELECT count(*) FROM ai_services WHERE id=@id", new { id }, tx) != 1)
                    {
                        return false;
                    }
                    // Reverification can replace a credential, never redirect an existing grant.
                    if (c.Execute("""
                        INSERT INTO ai_services(id,name,origin,model,direct) VALUES(@id,@Name,@Origin,@Model,@Direct)
                        ON CONFLICT(id) DO UPDATE SET name=excluded.name WHERE origin=excluded.origin AND model=excluded.model AND direct=excluded.direct
                        """, new { id, change.Name, change.Origin, change.Model, change.Direct }, tx) != 1)
                    {
                        return false;
                    }

                    c.Execute("""
                        INSERT OR REPLACE INTO ai_service_access VALUES(@id,@encrypted,unixepoch('now','+30 days'))
                        """, new { id, encrypted }, tx);
                    reset = r.Destination == id.ToString();
                    break;
                case "task":
                    if (!SaveSetting(c, tx, r, change))
                    {
                        return false;
                    }

                    break;
                case "remove":
                    if (c.Execute("DELETE FROM ai_services WHERE id=@ServiceId", new { change.ServiceId }, tx) != 1)
                    {
                        return false;
                    }

                    reset = r.Destination == change.ServiceId.ToString();
                    if (r.Default == change.ServiceId.ToString())
                    {
                        next = r with { Default = "none" };
                    }

                    break;
                case "default":
                case "features":
                    var choice = change.Choice;
                    var defaults = change.Operation == "default";
                    if (choice != "builtin" && !(defaults ? choice == "none" : choice is "inherit" or "off") &&
                        (!Guid.TryParseExact(choice, "D", out var target) || choice != target.ToString() ||
                         c.ExecuteScalar<int>("SELECT count(*) FROM ai_service_access WHERE service_id=@target AND expires>unixepoch()", new { target }, tx) == 0))
                    {
                        return false;
                    }

                    var destination = choice == "inherit" ? r.Default : choice;
                    if (!defaults && Guid.TryParse(destination, out var paid) && IsCloud(c, tx, paid) && !change.AcceptCharges)
                    {
                        return false;
                    }

                    next = defaults ? r with { Default = choice! } : r with { Mood = choice!, AnalysisLocal = change.AnalysisLocal };
                    reset = next.Destination != r.Destination || !defaults && (next.Mood != r.Mood || change.IncludeExisting || r.Since == PendingApproval);
                    if (!defaults && Guid.TryParse(next.Destination, out var serviceId) && !change.Approved)
                    {
                        return false;
                    }

                    break;
                default: return false;
            }
            if (r.Default != next.Default || change.Operation is "remove" or "connect")
            {
                Invalidate(c, tx, r, next, change.ServiceId);
                if (r.Default != next.Default)
                {
                    c.Execute("UPDATE ai_companion_preferences SET revision=revision+1,binding=NULL,confirm_cloud=1 WHERE choice='inherit'", transaction: tx);
                }
                if (change.ServiceId is { } changed)
                {
                    c.Execute("UPDATE ai_companion_preferences SET revision=revision+1,binding=NULL,confirm_cloud=1 WHERE choice=@id OR (choice='inherit' AND @id=@current)",
                        new { id = changed.ToString(), current = r.Default }, tx);
                }
            }

            c.Execute("""
                UPDATE ai_routing SET revision=revision+1,library_default=@Default,mood_choice=@Mood,analysis_local=@AnalysisLocal,
                  route_revision=route_revision+@reset,cursor_id=CASE WHEN @reset THEN NULL ELSE cursor_id END,
                  since_utc=CASE WHEN @reset THEN @since ELSE since_utc END WHERE singleton=1
                """, new
            {
                next.Default,
                next.Mood,
                next.AnalysisLocal,
                reset,
                since = change.Operation != "features" && Guid.TryParse(next.Destination, out Guid _) ? PendingApproval : ApprovalWindow(change.IncludeExisting, Guid.TryParse(next.Destination, out var hosted) && IsCloud(c, tx, hosted))
            }, tx);
            return true;
        }, ct);

    // Only a live, unedited Wikipedia description with its exact current claim can leave Library.
    private const string Evidence = """
        SELECT w.id,m.id,v.value,w.media_type,a.library_id
        FROM works w JOIN editions e ON e.work_id=w.id JOIN media_assets a ON a.edition_id=e.id
        JOIN canonical_values v ON v.entity_id=w.id AND v.key='description'
        JOIN metadata_claims m ON m.entity_id=w.id AND m.claim_key=v.key AND m.claim_value=v.value
          AND m.provider_id=v.winning_provider_id
        WHERE m.provider_id=@provider AND m.is_current=1 AND m.is_user_locked=0
          AND v.is_conflicted=0 AND v.needs_review=0 AND length(trim(v.value))>0
          AND a.is_orphaned=0 AND a.status='Normal' AND a.library_id IS NOT NULL
          AND (@since='' OR julianday(a.presented_at)>=julianday(@since))
          AND NOT EXISTS(SELECT 1 FROM vault_libraries WHERE library_id=a.library_id)
          AND NOT EXISTS(SELECT 1 FROM metadata_claims WHERE entity_id=w.id AND claim_key IN ('description','vibe') AND is_user_locked=1 AND is_current=1)
          AND NOT EXISTS(SELECT 1 FROM canonical_value_arrays WHERE entity_id=w.id AND key='vibe')
          AND (NOT EXISTS(SELECT 1 FROM plugin_library_limits WHERE plugin_id='tuvima.ai-description-insights')
            OR EXISTS(SELECT 1 FROM plugin_library_limits WHERE plugin_id='tuvima.ai-description-insights' AND library_id=a.library_id))
        """;

    public IReadOnlyList<MoodEvidence> Candidates(AiRoute route)
    {
        using var c = db.CreateConnection();
        return c.Query<(Guid Work, Guid Claim, string Text, string Category, string Library)>(
            Evidence + " AND (@Cursor IS NULL OR w.id>@Cursor) GROUP BY w.id ORDER BY w.id LIMIT 200",
            new { route.Cursor, since = ScanStart(c, route.Since, $"mood/{route.Generation}"), provider = WellKnownProviders.Wikipedia })
            .Select(x => new MoodEvidence(x.Work, x.Claim, x.Text, x.Category, x.Library)).ToList();
    }

    public Task<int> AdvanceAsync(AiRoute route, Guid? cursor, CancellationToken ct) =>
        db.ExecuteWriteAsync((c, tx, _) => c.Execute(
            "UPDATE ai_routing SET cursor_id=@cursor WHERE singleton=1 AND route_revision=@Generation",
            new { cursor, route.Generation }, tx), ct);

    internal static bool StillAllowed(SqliteConnection c, SqliteTransaction tx, MoodGuard guard)
    {
        if (guard.TaskId != "mood")
        {
            return CurrentEvidence(c, tx, guard);
        }

        var r = Read(c, tx);
        return r.Since != PendingApproval && r.Destination == guard.Service.ToString() && r.Generation == guard.Generation && c.ExecuteScalar<int>(
            "SELECT EXISTS(" + Evidence + """
             AND w.id=@Work AND m.id=@Claim AND a.library_id=@Library AND v.value=@Description
             AND EXISTS(SELECT 1 FROM ai_service_access WHERE service_id=@Service AND expires>unixepoch()))
            """, new { guard.Work, guard.Claim, guard.Library, guard.Description, guard.Service, since = r.Since.StartsWith(IncludeHistory, StringComparison.Ordinal) ? "" : r.Since, provider = WellKnownProviders.Wikipedia }, tx) == 1;
    }

    public bool Attempted(string fingerprint)
    {
        using var c = db.CreateConnection();
        return c.ExecuteScalar<int>("SELECT EXISTS(SELECT 1 FROM ai_mood_attempts WHERE fingerprint=@fingerprint)",
            new { fingerprint }) != 0;
    }

    public Task<bool> ReserveAsync(MoodGuard guard, string fingerprint, string model, CancellationToken ct) =>
        db.ExecuteWriteAsync((c, tx, _) => StillAllowed(c, tx, guard) && c.Execute("""
            INSERT OR IGNORE INTO ai_mood_attempts
                (fingerprint,service_id,started,outcome,source_claim,model)
            SELECT @fingerprint,@Service,unixepoch(),'Unconfirmed',@Claim,@model
            WHERE (SELECT count(*) FROM ai_mood_attempts WHERE service_id=@Service AND started>unixepoch('now','-1 hour'))<120
            """, new { fingerprint, guard.Service, guard.Claim, model }, tx) == 1, ct);

    public Task<int> FinishAsync(string fingerprint, string outcome, long elapsed) =>
        db.ExecuteWriteAsync((c, tx, _) => c.Execute("""
            UPDATE ai_mood_attempts SET outcome=@outcome,duration_ms=@elapsed
            WHERE fingerprint=@fingerprint AND outcome='Unconfirmed'
            """, new { fingerprint, outcome, elapsed }, tx), CancellationToken.None);
}
