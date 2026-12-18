using System.Text.Json;
using Dapper;
using MediaEngine.Contracts.Ai;
using MediaEngine.Domain;
using MediaEngine.Domain.Models;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage;

public sealed record TaskBinding(AiTaskSetting Setting, string Destination)
{
    public bool Authorized => Guid.TryParse(Destination, out _) && Setting.ApprovedDestination == Destination;
}

public sealed partial class AiRoutingRepository
{
    private static readonly string[] Tasks = ["DescriptionIntelligence", "Contributors", "SeriesAlignment", "TasteSummary", "SmartLabeling", "TypeLogic"];

    // Pin previously enabled local tasks. New tasks follow the default without inheriting a disclosure grant.
    public Task<int> InitializeTasksAsync(bool series, bool taste, bool insights, CancellationToken ct = default) =>
        db.ExecuteWriteAsync((c, tx, _) =>
        {
            if (c.QuerySingle<string>("SELECT task_routes FROM ai_routing WHERE singleton=1", transaction: tx) != "{}")
            {
                return 0;
            }

            var route = Read(c, tx);
            WriteSettings(c, tx, Tasks.Select(id => new AiTaskSetting(id, id switch
            {
                "SeriesAlignment" when series => "builtin",
                "TasteSummary" when taste => "builtin",
                "Contributors" when insights && route.AnalysisLocal => "builtin",
                "Contributors" or "SmartLabeling" or "TypeLogic" => "off",
                "DescriptionIntelligence" when insights => route.AnalysisLocal ? "builtin" : "off",
                _ => "inherit"
            }, Generation: 1)));
            return 1;
        }, ct);

    private static AiTaskSetting[] Settings(SqliteConnection c, SqliteTransaction? tx, AiRoute route, bool usage = false)
    {
        var json = c.QuerySingle<string>("SELECT task_routes FROM ai_routing WHERE singleton=1", transaction: tx);
        var saved = JsonSerializer.Deserialize<Dictionary<string, AiTaskSetting>>(json)!;
        return Tasks.Select(id =>
        {
            var setting = saved.GetValueOrDefault(id) ?? new AiTaskSetting(id, id switch
            {
                "SeriesAlignment" or "TasteSummary" => "builtin",
                "Contributors" when route.AnalysisLocal => "builtin",
                "DescriptionIntelligence" when route.AnalysisLocal => "builtin",
                _ => "off"
            });
            if (!usage)
            {
                return setting;
            }

            var totals = c.QuerySingle<(int Count, int Ok)>("SELECT count(*),coalesce(sum(outcome='Completed'),0) FROM ai_mood_attempts WHERE task=@id AND started>=unixepoch('now','-30 days')", new { id }, tx);
            return setting with { Requests = totals.Count, Completed = totals.Ok };
        }).ToArray();
    }

    private static void WriteSettings(SqliteConnection c, SqliteTransaction tx, IEnumerable<AiTaskSetting> settings) =>
        c.Execute("UPDATE ai_routing SET task_routes=@json WHERE singleton=1", new { json = JsonSerializer.Serialize(settings.Where(t => t.Generation > 0).ToDictionary(t => t.TaskId)) }, tx);

    private static void Invalidate(SqliteConnection c, SqliteTransaction tx, AiRoute old, AiRoute next, Guid? service)
    {
        WriteSettings(c, tx, Settings(c, tx, old).Select(t =>
            t.Target(old.Default) != t.Target(next.Default) || t.Target(old.Default) == service?.ToString()
            ? t with { ApprovedDestination = null, Generation = t.Generation + 1 } : t));
    }

    private static bool SaveSetting(SqliteConnection c, SqliteTransaction tx, AiRoute r, AiRoutingChange change)
    {
        var settings = Settings(c, tx, r);
        var i = Array.FindIndex(settings, t => t.TaskId == change.TaskId);
        if (i < 0 || change.Choice is not { } choice)
        {
            return false;
        }

        var t = settings[i];
        var target = choice == "inherit" ? r.Default : choice;
        if (choice is not ("inherit" or "off" or "builtin") && (!Guid.TryParseExact(choice, "D", out var parsed) || parsed.ToString() != choice))
        {
            return false;
        }

        if (t.TaskId == "Contributors" && target == "builtin" && Binding(c, tx, "DescriptionIntelligence").Destination != "builtin")
        {
            return false;
        }

        var external = Guid.TryParse(target, out var id);
        if (external && (!change.Approved || !Verified(c, tx, id) || IsCloud(c, tx, id) && !change.AcceptCharges))
        {
            return false;
        }

        if (external && t.TaskId is "SmartLabeling" or "TypeLogic" && string.IsNullOrWhiteSpace(change.Library))
        {
            return false;
        }

        settings[i] = t with
        {
            Choice = choice,
            Generation = t.Generation + 1,
            ApprovedDestination = external ? target : null,
            Library = change.Library,
            Since = ApprovalWindow(change.IncludeExisting, external && IsCloud(c, tx, id))
        };
        WriteSettings(c, tx, settings);
        return true;
    }

    private static bool Verified(SqliteConnection c, SqliteTransaction tx, Guid id) =>
        c.ExecuteScalar<int>("SELECT count(*) FROM ai_service_access WHERE service_id=@id AND expires>unixepoch()", new { id }, tx) == 1;

    private static TaskBinding Binding(SqliteConnection c, SqliteTransaction? tx, string task)
    {
        var route = Read(c, tx);
        var t = Settings(c, tx, route).Single(s => s.TaskId == task);
        return new(t, t.Target(route.Default));
    }

    public TaskBinding TaskRoute(string task)
    {
        using var c = db.CreateConnection();
        using var tx = c.BeginTransaction(deferred: true);
        return Binding(c, tx, task);
    }

    private static bool Allowed(SqliteConnection c, SqliteTransaction tx, TaskBinding binding, Guid service)
        => binding.Authorized && binding.Destination == service.ToString() && Verified(c, tx, service)
            && Binding(c, tx, binding.Setting.TaskId) == binding;

    public Task<bool> BeginTaskAsync(TaskBinding binding, VerifiedModel service, string fingerprint, MoodGuard? guard, CancellationToken ct) =>
        db.ExecuteWriteAsync((c, tx, _) => Allowed(c, tx, binding, service.Id)
            && (guard == null || CurrentEvidence(c, tx, guard))
            && c.Execute("""
            INSERT OR IGNORE INTO ai_mood_attempts(fingerprint,service_id,started,outcome,source_claim,model,task)
            SELECT @fingerprint,@Id,unixepoch(),'Unconfirmed',@claim,@Model,@TaskId
            WHERE (SELECT count(*) FROM ai_mood_attempts WHERE service_id=@Id AND started>unixepoch('now','-1 hour'))<120
            """, new { fingerprint, service.Id, claim = guard?.Claim ?? Guid.Empty, service.Model, binding.Setting.TaskId }, tx) == 1, ct);

    public bool FilingAllowed(string library)
    {
        using var c = db.CreateConnection();
        return c.ExecuteScalar<int>("""
            SELECT NOT EXISTS(SELECT 1 FROM vault_libraries WHERE library_id=@library)
            AND (NOT EXISTS(SELECT 1 FROM plugin_library_limits WHERE plugin_id='tuvima.ai-smart-filing')
            OR EXISTS(SELECT 1 FROM plugin_library_limits WHERE plugin_id='tuvima.ai-smart-filing' AND library_id=@library))
            """, new { library }) == 1;
    }

    public string ServiceName(Guid id)
    {
        using var c = db.CreateConnection();
        return c.QuerySingleOrDefault<string>("SELECT name FROM ai_services WHERE id=@id", new { id }) ?? "Disconnected";
    }

    public string? Cached(string fingerprint)
    {
        using var c = db.CreateConnection();
        return c.QuerySingleOrDefault<string>("SELECT result FROM ai_mood_attempts WHERE fingerprint=@fingerprint AND outcome='Completed'", new { fingerprint });
    }

    public Task<bool> CompleteAsync(TaskBinding binding, Guid service, string fingerprint, string? result, MoodGuard? guard, CancellationToken ct) =>
        db.ExecuteWriteAsync((c, tx, _) => Allowed(c, tx, binding, service) && (guard == null || CurrentEvidence(c, tx, guard))
        && c.Execute("UPDATE ai_mood_attempts SET result=@result,outcome='Completed' WHERE fingerprint=@fingerprint AND outcome='Unconfirmed'",
            new { result, fingerprint }, tx) == 1, ct);

    private const string TaskEvidence = """
        SELECT w.id,m.id,v.value,w.media_type,a.library_id,s.value
        FROM works w JOIN editions e ON e.work_id=w.id JOIN media_assets a ON a.edition_id=e.id
        JOIN canonical_values v ON v.entity_id=w.id AND v.key=CASE WHEN @series=1 THEN 'title' ELSE 'description' END
        JOIN metadata_claims m ON m.entity_id=w.id AND m.claim_key=v.key AND m.claim_value=v.value AND m.provider_id=v.winning_provider_id
        LEFT JOIN canonical_values s ON s.entity_id=w.id AND s.key='series' AND @series=1
        WHERE m.is_current=1 AND m.is_user_locked=0 AND v.is_conflicted=0 AND v.needs_review=0
        AND length(trim(v.value))>0 AND a.is_orphaned=0 AND a.status='Normal' AND a.library_id IS NOT NULL
        AND (@since='' OR julianday(a.presented_at)>=julianday(@since))
        AND NOT EXISTS(SELECT 1 FROM vault_libraries WHERE library_id=a.library_id)
        AND NOT EXISTS(SELECT 1 FROM metadata_claims WHERE entity_id=w.id AND claim_key IN (v.key,'series','series_position') AND is_user_locked=1 AND is_current=1)
        AND (NOT EXISTS(SELECT 1 FROM plugin_library_limits WHERE plugin_id=@plugin)
          OR EXISTS(SELECT 1 FROM plugin_library_limits WHERE plugin_id=@plugin AND library_id=a.library_id))
        AND ((@series=0 AND m.provider_id=@wiki) OR (@series=1 AND s.is_conflicted=0 AND s.needs_review=0
          AND m.provider_id IN (@wiki,@wd) AND s.winning_provider_id IN (@wiki,@wd)
          AND EXISTS(SELECT 1 FROM metadata_claims WHERE entity_id=w.id AND claim_key='series' AND claim_value=s.value AND provider_id=s.winning_provider_id AND is_current=1 AND is_user_locked=0)
          AND NOT EXISTS(SELECT 1 FROM canonical_values WHERE entity_id=w.id AND key='series_position')))
        """;

    private static object Parameters(TaskBinding b, string since, Guid? work = null, Guid? after = null) => new
    {
        series = b.Setting.TaskId == "SeriesAlignment",
        since,
        plugin = b.Setting.TaskId == "SeriesAlignment" ? "tuvima.ai-series-order" : "tuvima.ai-description-insights",
        wiki = WellKnownProviders.Wikipedia,
        wd = WellKnownProviders.Wikidata,
        work,
        after
    };

    public IEnumerable<(Guid Work, Guid Claim, string Text, string Category, string Library, string? Series)> Inputs(TaskBinding b, Guid? after = null)
    {
        using var c = db.CreateConnection();
        return c.Query<(Guid, Guid, string, string, string, string?)>(TaskEvidence + " AND (@after IS NULL OR w.id>@after) GROUP BY w.id ORDER BY w.id LIMIT 200", Parameters(b, ScanStart(c, b.Setting.Since, $"{b.Setting.TaskId}/{b.Setting.Generation}"), after: after));
    }

    private static bool CurrentEvidence(SqliteConnection c, SqliteTransaction tx, MoodGuard guard)
    {
        var b = Binding(c, tx, guard.TaskId);
        return b.Setting.Generation == guard.Generation && Allowed(c, tx, b, guard.Service)
            && c.Query<(Guid Work, Guid Claim, string Text, string Category, string Library, string? Series)>(TaskEvidence + " AND w.id=@work", Parameters(b, b.Setting.Since.StartsWith(IncludeHistory, StringComparison.Ordinal) ? "" : b.Setting.Since, guard.Work), tx)
            .Any(x => x.Claim == guard.Claim && x.Text == guard.Description && x.Library == guard.Library && x.Series == guard.Series);
    }
}
