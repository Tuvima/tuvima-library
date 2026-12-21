using System.Text.Json;
using Dapper;
using MediaEngine.Contracts.Ai;
using MediaEngine.Domain.Models;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage;

public sealed record CloudCredential(string Owner, string Account, string Provider, long Generation, string Encrypted, long VerifiedUntil)
{
    public override string ToString() => "Protected AI credential";
}
public sealed record CloudHold(string Id, string TaskName, string Model, string Tariff, long Tokens, long Micros, string? Batch, bool FullContext = false, CompanionPermit? Permit = null);

public sealed partial class AiRoutingRepository
{
    public const string Shared = "library";
    public const string Hosted = "cloud:";
    private static bool IsCloud(SqliteConnection c, SqliteTransaction tx, Guid id) =>
        c.ExecuteScalar<int>("SELECT count(*) FROM ai_services WHERE id=@id AND origin LIKE 'cloud:%'", new { id }, tx) == 1;

    private const decimal Million = 1000000m;

    private static (long Revision, CloudLimits Limits, string? Selected) Payer(SqliteConnection c, SqliteTransaction tx, string owner)
    {
        var row = c.QuerySingleOrDefault<(long Revision, string? Limits, string? Selected)>(
            "SELECT revision,limits,selected FROM ai_cloud_payers WHERE owner=@owner", new { owner }, tx);
        return (row.Revision, row.Limits == null ? new(FollowMonthly: true) : JsonSerializer.Deserialize<CloudLimits>(row.Limits)!, row.Selected);
    }

    private static (long Hour, long Tokens, long Day, long Month, long Held) Totals(SqliteConnection c, SqliteTransaction tx, string owner)
        => c.QuerySingle<(long, long, long, long, long)>("""
            SELECT count(*) FILTER(WHERE started>=unixepoch('now','-1 hour')),
                coalesce(sum(tokens) FILTER(WHERE started>=unixepoch('now','start of day') OR status='Held'),0),
                coalesce(sum(micros) FILTER(WHERE started>=unixepoch('now','start of day') OR status='Held'),0),
                coalesce(sum(micros) FILTER(WHERE started>=unixepoch('now','start of month') OR status='Held'),0),coalesce(sum(micros) FILTER(WHERE status='Held'),0)
            FROM ai_cloud_charges WHERE owner=@owner AND (started>=unixepoch('now','start of month') OR status='Held' OR started>=unixepoch('now','-1 hour'))
            """, new { owner }, tx);

    public Task<CloudOverview> CloudAsync(string owner, IReadOnlyList<CloudModel> models, CancellationToken ct) =>
        db.ExecuteReadAsync((c, tx, _) =>
        {
            var payer = Payer(c, tx, owner);
            var used = Totals(c, tx, owner);
            var accounts = c.Query<(string Id, string Provider, long Verified)>(
                "SELECT account,provider,verified_until>unixepoch() FROM ai_cloud_accounts WHERE owner=@owner ORDER BY provider", new { owner }, tx)
                .Select(x => new CloudAccount(x.Id, x.Provider, x.Provider, x.Verified == 1, payer.Selected == x.Id)).ToArray();
            var activity = c.Query<(string Id, string Provider, string TaskName, long Started, long Tokens, long Micros, string Status)>("""
                SELECT attempt,provider,task,started,tokens,micros,status FROM ai_cloud_charges
                WHERE owner=@owner ORDER BY (status='Held') DESC,started DESC LIMIT 100
                """, new { owner }, tx).Select(x => new CloudUsage(x.Id, x.Provider, x.TaskName, x.Started, x.Tokens, x.Micros / Million, x.Status)).ToArray();
            return new CloudOverview(owner, payer.Revision, payer.Limits, used.Day / Million, used.Month / Million, used.Held / Million, models, accounts, activity, payer.Selected != null, used.Hour, used.Tokens);
        }, ct);

    private static CloudCredential? Credential(SqliteConnection c, SqliteTransaction tx, string owner, string id) =>
        c.QuerySingleOrDefault<CloudCredential>("""
            SELECT owner,account,provider,generation,encrypted,verified_until AS VerifiedUntil FROM ai_cloud_accounts
            WHERE owner=@owner AND account=@id
            """, new { owner, id }, tx);

    // Keep the approval instant when older titles are included. Their batch cap must
    // never stop later additions, even when a scan resumes after a restart.
    private const string IncludeHistory = "history:";
    private static string ApprovalWindow(bool include, bool cloud) =>
        include ? cloud ? IncludeHistory + DateTimeOffset.UtcNow.ToString("O") : "" : DateTimeOffset.UtcNow.ToString("O");

    private static string ScanStart(SqliteConnection c, string since, string batch)
    {
        if (!since.StartsWith(IncludeHistory, StringComparison.Ordinal))
        {
            return since;
        }
        var full = c.ExecuteScalar<bool>("""
            SELECT count(*) >= coalesce((SELECT json_extract(limits,'$.BatchSize') FROM ai_cloud_payers WHERE owner='library'),0)
            FROM ai_cloud_charges WHERE owner='library' AND batch=@batch
            """, new { batch });
        return full ? since[IncludeHistory.Length..] : "";
    }

    public string? CloudBatch(MoodGuard guard, string since)
    {
        if (!since.StartsWith(IncludeHistory, StringComparison.Ordinal))
        {
            return null;
        }
        using var c = db.CreateConnection();
        var recent = c.ExecuteScalar<bool>("""
            SELECT EXISTS(SELECT 1 FROM editions e JOIN media_assets a ON a.edition_id=e.id
                WHERE e.work_id=@Work AND a.library_id=@Library AND a.is_orphaned=0 AND a.status='Normal'
                AND julianday(a.presented_at)>=julianday(@cutoff))
            """, new { guard.Work, guard.Library, cutoff = since[IncludeHistory.Length..] });
        return recent ? null : $"{guard.TaskId}/{guard.Generation}";
    }

    public string? RestoredAccount(string provider)
    {
        using var c = db.CreateConnection();
        return c.QuerySingleOrDefault<Guid?>("SELECT id FROM ai_services WHERE origin=@origin AND NOT EXISTS(SELECT 1 FROM ai_cloud_accounts WHERE account=lower(ai_services.id))", new { origin = Hosted + provider })?.ToString();
    }

    public CloudCredential? CloudKey(string owner, string id)
    {
        using var c = db.CreateConnection();
        using var tx = c.BeginTransaction(deferred: true);
        return Credential(c, tx, owner, id);
    }

    public bool FullContext(string owner)
    {
        using var c = db.CreateConnection();
        using var tx = c.BeginTransaction(deferred: true);
        return Payer(c, tx, owner).Limits.FullContext;
    }

    public (string? Id, long Generation) PersonalChoice(string owner)
    {
        using var c = db.CreateConnection();
        using var tx = c.BeginTransaction(deferred: true);
        var payer = Payer(c, tx, owner);
        return (payer.Selected, payer.Revision);
    }

    public Task<bool> ChangeCloudAsync(string owner, CloudCommand command, string? encrypted, string? model, CancellationToken ct) =>
        db.ExecuteWriteAsync((c, tx, _) =>
        {
            var payer = Payer(c, tx, owner);
            if (command.Revision != payer.Revision)
            {
                return false;
            }

            var next = payer.Revision + 1;
            var selected = payer.Selected;
            var limits = payer.Limits;
            var id = command.Id ?? "";
            var account = Credential(c, tx, owner, id);
            switch (command.Operation)
            {
                case "pause":
                case "resume":
                    limits = limits with { Paused = command.Operation == "pause" };
                    break;
                case "limits" when command.Limits is { } l:
                    if (l.Daily is < 0 or > 10000 || l.Monthly is < 0 or > 100000 || l.PerRequest is <= 0 or > 100 ||
                        l.HourlyRequests is < 1 or > 1000 || l.DailyTokens is < 1 or > 1000000000 || l.BatchSize is < 1 or > 1000)
                    {
                        return false;
                    }

                    limits = l with { Paused = limits.Paused, FullContext = limits.FullContext };
                    break;
                case "personal" when owner != Shared && (id == "" || account != null && account.VerifiedUntil > DateTimeOffset.UtcNow.ToUnixTimeSeconds()):
                    selected = id == "" ? null : id;
                    break;
                case "resolve" when command.Approved && command.Amount is >= 0 and <= 100:
                    var amount = (long)decimal.Ceiling(command.Amount.Value * Million);
                    if (c.Execute("""
                        UPDATE ai_cloud_charges SET status='Reconciled',micros=@amount
                        WHERE attempt=@id AND owner=@owner AND status='Held' AND started<unixepoch('now','-2 minutes') AND @amount<=ceiling
                        """, new { owner, id, amount }, tx) != 1)
                    {
                        return false;
                    }

                    break;
                case "save" when encrypted != null && model != null && command.Provider != null:
                    if (!Guid.TryParseExact(id, "D", out var guid) || account != null && account.Provider != command.Provider)
                    {
                        return false;
                    }

                    if (c.Execute("""
                        INSERT INTO ai_cloud_accounts(owner,account,provider,generation,encrypted) VALUES(@owner,@id,@Provider,@next,@encrypted)
                        ON CONFLICT(account) DO UPDATE SET encrypted=@encrypted,generation=@next,verified_until=0
                        WHERE owner=@owner AND provider=@Provider
                        """, new { owner, id, command.Provider, next, encrypted }, tx) != 1)
                    {
                        return false;
                    }

                    if (owner == Shared)
                    {
                        c.Execute("""
                            INSERT INTO ai_services(id,name,origin,model) VALUES(@guid,@name,@origin,@model)
                            ON CONFLICT(id) DO UPDATE SET model=@model WHERE origin=@origin
                            """, new { guid, name = command.Provider + " · Cloud", origin = Hosted + command.Provider, model }, tx);
                        Revoke(c, tx, guid, false);
                    }
                    break;
                case "disconnect" when account != null:
                    c.Execute("DELETE FROM ai_cloud_accounts WHERE owner=@owner AND account=@id", new { owner, id }, tx);
                    if (owner == Shared)
                    {
                        Revoke(c, tx, Guid.Parse(id), true);
                    }
                    // A disconnected personal override must never fall back to a shared payer.
                    break;
                default: return false;
            }
            c.Execute("""
                INSERT INTO ai_cloud_payers(owner,revision,limits,selected) VALUES(@owner,@next,@json,@selected)
                ON CONFLICT(owner) DO UPDATE SET revision=@next,limits=@json,selected=@selected
                """, new { owner, next, json = JsonSerializer.Serialize(limits), selected }, tx);
            return true;
        }, ct);

    private static void Revoke(SqliteConnection c, SqliteTransaction tx, Guid id, bool remove)
    {
        var old = Read(c, tx);
        c.Execute("UPDATE ai_companion_preferences SET revision=revision+1,binding=NULL,confirm_cloud=1 WHERE choice=@id OR (choice='inherit' AND @id=@current)",
            new { id = id.ToString(), current = old.Default }, tx);
        var affected = old.Destination == id.ToString();
        var next = old with { Default = old.Default == id.ToString() ? "none" : old.Default };
        Invalidate(c, tx, old, next, id);
        c.Execute("DELETE FROM ai_service_access WHERE service_id=@id", new { id }, tx);
        if (remove)
        {
            c.Execute("DELETE FROM ai_services WHERE id=@id", new { id }, tx);
        }

        c.Execute("""
            UPDATE ai_routing SET revision=revision+1,library_default=@Default,route_revision=route_revision+@affected,
            mood_choice=CASE WHEN @affected THEN 'off' ELSE mood_choice END WHERE singleton=1
            """, new { next.Default, affected }, tx);
    }

    public Task<bool> VerifyCloudAsync(CloudCredential key, CancellationToken ct) =>
        db.ExecuteWriteAsync((c, tx, _) =>
        {
            if (c.Execute("""
                UPDATE ai_cloud_accounts SET verified_until=unixepoch('now','+30 days')
                WHERE owner=@Owner AND account=@Account AND generation=@Generation
                """, new { key.Owner, key.Account, key.Generation }, tx) != 1)
            {
                return false;
            }

            if (key.Owner == Shared)
            {
                c.Execute("INSERT OR REPLACE INTO ai_service_access(service_id,expires) VALUES(@id,unixepoch('now','+30 days'))",
                    new { id = Guid.Parse(key.Account) }, tx);
                c.Execute("UPDATE ai_routing SET revision=revision+1 WHERE singleton=1", transaction: tx);
            }
            return true;
        }, ct);

    private static bool WithinLimits(SqliteConnection c, SqliteTransaction tx, CloudCredential key, CloudHold hold, CloudLimits limits)
    {
        var used = Totals(c, tx, key.Owner);
        if (limits.Paused || limits.FullContext != hold.FullContext || used.Hour >= limits.HourlyRequests || hold.Tokens > limits.DailyTokens - used.Tokens ||
            hold.Micros > limits.PerRequest * Million || hold.Micros > limits.EffectiveDaily * Million - used.Day ||
            hold.Micros > limits.Monthly * Million - used.Month)
        {
            return false;
        }

        if (hold.Batch != null && c.ExecuteScalar<long>("SELECT count(*) FROM ai_cloud_charges WHERE owner=@Owner AND batch=@Batch", new { key.Owner, hold.Batch }, tx) >= limits.BatchSize)
        {
            return false;
        }

        return true;
    }

    public bool CanPreviewDraft(CloudCredential key, CloudHold hold, long revision)
    {
        using var c = db.CreateConnection();
        using var tx = c.BeginTransaction(deferred: true);
        var payer = Payer(c, tx, key.Owner);
        return payer.Revision == revision && WithinLimits(c, tx, key, hold, payer.Limits) &&
            c.ExecuteScalar<int>("SELECT count(*) FROM ai_cloud_charges WHERE attempt=@id", new { id = hold.Id }, tx) == 0;
    }

    public long PayerRevision(string owner)
    {
        using var c = db.CreateConnection();
        using var tx = c.BeginTransaction(deferred: true);
        return Payer(c, tx, owner).Revision;
    }

    public Task<bool> HoldAsync(CloudCredential key, CloudHold hold, long? expectedRevision, CancellationToken ct) =>
        ReserveAsync(key, hold, expectedRevision, null, ct);

    // A draft is scoped separately from Taste, Companion and every installed plugin.
    public Task<bool> HoldDraftAsync(CloudCredential key, CloudHold hold, DraftFunding grant, CancellationToken ct) =>
        ReserveAsync(key, hold, grant.PayerRevision, grant, ct);

    private Task<bool> ReserveAsync(CloudCredential key, CloudHold hold, long? expectedRevision, DraftFunding? grant, CancellationToken ct) =>
        db.ExecuteWriteAsync((c, tx, _) =>
        {
            var payer = Payer(c, tx, key.Owner);
            var limits = payer.Limits;
            var companion = hold.TaskName == "Companion";
            if (grant == null ? hold.TaskName is DraftFunding.PrivateTask or DraftFunding.LibraryTask : !grant.Allows(key, hold))
            {
                return false;
            }
            if (companion && (hold.Permit == null || !Permitted(c, tx, hold.Permit, key)) || !companion && hold.Permit != null)
            {
                return false;
            }
            if (expectedRevision != null && payer.Revision != expectedRevision || hold.Micros <= 0 || hold.Tokens <= 0 ||
                Credential(c, tx, key.Owner, key.Account) != key || hold.TaskName != "Sample" &&
                (key.VerifiedUntil <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() || key.Owner != Shared && !companion && grant == null &&
                (payer.Selected != key.Account || hold.TaskName != "TasteSummary")))
            {
                return false;
            }

            if (!WithinLimits(c, tx, key, hold, limits))
            {
                return false;
            }

            var reserved = c.Execute("""
                INSERT OR IGNORE INTO ai_cloud_charges(attempt,owner,account,provider,model,tariff,task,started,tokens,micros,ceiling,status,batch)
                VALUES(@Id,@Owner,@Account,@Provider,@Model,@Tariff,@TaskName,unixepoch(),@Tokens,@Micros,@Micros,'Held',@Batch)
                """, new { hold.Id, key.Owner, key.Account, key.Provider, hold.Model, hold.Tariff, hold.TaskName, hold.Tokens, hold.Micros, hold.Batch }, tx) == 1;
            if (reserved && hold.TaskName == "Sample" && expectedRevision != null)
            {
                // Consume the confirmation in the same transaction as the hold.
                // A replay from the Dashboard must never become another billable call.
                c.Execute("UPDATE ai_cloud_payers SET revision=revision+1 WHERE owner=@Owner", new { key.Owner }, tx);
            }
            return reserved;
        }, ct);

    public Task<int> ReleaseUnsentAsync(string id) => db.ExecuteWriteAsync((c, tx, _) => c.Execute(
        "DELETE FROM ai_cloud_charges WHERE attempt=@id AND status='Held'", new { id }, tx), CancellationToken.None);

    public Task<bool> RecordOverrunAsync(string id, long tokens, long micros) =>
        db.ExecuteWriteAsync((c, tx, _) =>
        {
            var owner = c.QuerySingleOrDefault<string>("SELECT owner FROM ai_cloud_charges WHERE attempt=@id AND status='Held'", new { id }, tx);
            if (owner == null)
            {
                return false;
            }
            var limits = Payer(c, tx, owner).Limits with { Paused = true, FullContext = true };
            c.Execute("UPDATE ai_cloud_payers SET limits=@json,revision=revision+1 WHERE owner=@owner", new { owner, json = JsonSerializer.Serialize(limits) }, tx);
            c.Execute("UPDATE ai_cloud_charges SET status='Exceeded estimate',tokens=@tokens,micros=@micros WHERE attempt=@id", new { id, tokens, micros }, tx);
            return true;
        }, CancellationToken.None);

    public Task<bool> SettleAsync(string id, long tokens, long micros, string status, string? personalResult = null) =>
        db.ExecuteWriteAsync((c, tx, _) =>
        {
            if (tokens < 0 || micros < 0 || c.Execute("""
                UPDATE ai_cloud_charges SET status=@status,tokens=@tokens,micros=@micros
                WHERE attempt=@id AND status='Held' AND @tokens<=tokens AND @micros<=ceiling
                """, new { id, status, tokens, micros }, tx) != 1)
            {
                return false;
            }

            if (personalResult != null)
            {
                c.Execute("UPDATE ai_cloud_charges SET summary=@personalResult WHERE attempt=@id", new { id, personalResult }, tx);
            }

            return true;
        }, CancellationToken.None);

    public string? PersonalResult(string owner, string id)
    {
        using var c = db.CreateConnection();
        return c.QuerySingleOrDefault<string>("SELECT summary FROM ai_cloud_charges WHERE owner=@owner AND attempt=@id AND status='Completed'", new { owner, id });
    }
}
