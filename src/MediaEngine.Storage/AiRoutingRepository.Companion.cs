using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Contracts.Ai;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage;

public sealed record CompanionPermit(Guid ProfileId, long Revision, string Version, bool Confirmed);

public sealed partial class AiRoutingRepository
{
    // A preference prepares a future route. This repository does not grant dispatch authority.
    private static (CompanionPreferences View, Dictionary<string, string> Bindings) CompanionState(
        SqliteConnection c, SqliteTransaction tx, Guid profile)
    {
        var state = c.QuerySingleOrDefault<(long Revision, string? Choice, bool Confirm, string? Binding, bool Funded)>(
            "SELECT revision, choice, confirm_cloud, binding, funded FROM ai_companion_preferences WHERE profile_id=@profile",
            new { profile }, tx);
        var options = new List<CompanionDestination> { new("builtin", "Built into Library", false, false) };
        var bindings = new Dictionary<string, string> { ["builtin"] = "builtin-v1" };
        var route = Read(c, tx);
        foreach (var item in c.Query<(Guid Id, string Name, string Model, string Origin, long Expires)>("""
            SELECT s.id,s.name,s.model,s.origin,a.expires FROM ai_services s JOIN ai_service_access a ON a.service_id=s.id
            WHERE a.expires>unixepoch() ORDER BY s.name
            """, transaction: tx))
        {
            var cloud = item.Origin.StartsWith(Hosted, StringComparison.Ordinal);
            if (cloud && !state.Funded)
            {
                continue;
            }
            var id = item.Id.ToString();
            options.Add(new(id, item.Name, cloud, false));
            bindings[id] = Seal(new { item.Id, item.Model, item.Expires, cloud });
        }
        if (options.FirstOrDefault(o => o.Id == route.Default) is { } inherited)
        {
            options.Insert(0, inherited with { Id = "inherit" });
            bindings["inherit"] = bindings[route.Default];
        }
        foreach (var item in c.Query<(string Account, string Provider, long Generation)>(
            "SELECT account,provider,generation FROM ai_cloud_accounts WHERE owner=@owner AND verified_until>unixepoch() ORDER BY provider",
            new { owner = profile.ToString() }, tx))
        {
            var id = "personal/" + item.Account;
            options.Add(new(id, item.Provider, true, true));
            bindings[id] = Seal(new { profile, item.Account, item.Provider, item.Generation });
        }
        var choice = state.Choice ?? "off";
        var review = choice != "off" && (!bindings.TryGetValue(choice, out var current) || state.Binding != current);
        return (new(profile, state.Revision, choice, review || state.Choice == null || state.Confirm, review, options, Seal(bindings)), bindings);
    }

    private static bool Permitted(SqliteConnection c, SqliteTransaction tx, CompanionPermit permit, CloudCredential key)
    {
        if (c.ExecuteScalar<int>("SELECT count(*) FROM profiles WHERE id=@id AND role IN ('Administrator','StandardUser')", new { id = permit.ProfileId }, tx) != 1)
        {
            return false;
        }
        var view = CompanionState(c, tx, permit.ProfileId).View;
        if (view.NeedsReview || view.Revision != permit.Revision || view.Version != permit.Version ||
            view.ConfirmCloud && !permit.Confirmed || view.Choice == "off")
        {
            return false;
        }
        var selected = view.Choice == "inherit" ? Read(c, tx).Default : view.Choice;
        var option = view.Options.FirstOrDefault(x => x.Id == selected);
        return option is { Cloud: true } && (option.Personal
            ? key.Owner == permit.ProfileId.ToString() && selected == "personal/" + key.Account
            : key.Owner == Shared && selected == key.Account);
    }

    public bool Permitted(CompanionPermit permit, CloudCredential key)
    {
        using var c = db.CreateConnection();
        using var tx = c.BeginTransaction(deferred: true);
        return Permitted(c, tx, permit, key);
    }

    private static string Seal(object value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));

    public Task<CompanionPreferences> CompanionAsync(Guid profile, CancellationToken ct) =>
        db.ExecuteReadAsync((c, tx, _) => CompanionState(c, tx, profile).View, ct);

    public Task<bool> SetCompanionAsync(CompanionPreferenceChange change, CancellationToken ct) =>
        db.ExecuteWriteAsync((c, tx, _) =>
        {
            var (view, bindings) = CompanionState(c, tx, change.ProfileId);
            var option = view.Options.FirstOrDefault(x => x.Id == change.Choice);
            if (view.Revision != change.Revision || change.Choice != "off" && (option == null || change.Version != view.Version))
            {
                return false;
            }
            return c.Execute("""
                INSERT INTO ai_companion_preferences(profile_id,revision,choice,confirm_cloud,binding)
                VALUES(@ProfileId,1,@Choice,@confirm,@binding)
                ON CONFLICT(profile_id) DO UPDATE SET revision=revision+1,choice=@Choice,confirm_cloud=@confirm,binding=@binding
                """, new
            {
                change.ProfileId,
                change.Choice,
                confirm = option?.Cloud != true || change.ConfirmCloud,
                binding = option == null ? null : bindings[option.Id]
            }, tx) == 1;
        }, ct);

    public Task<IReadOnlyList<CompanionFunding>> FundingAsync(CancellationToken ct) =>
        db.ExecuteReadAsync<IReadOnlyList<CompanionFunding>>((c, tx, _) =>
            c.Query<(Guid Id, long Revision, bool Allowed)>("SELECT profile_id,revision,funded FROM ai_companion_preferences", transaction: tx)
                .Select(x => new CompanionFunding(x.Id, "", x.Revision, x.Allowed)).ToArray(), ct);

    public Task<bool> SetFundingAsync(CompanionFundingChange change, CancellationToken ct) =>
        db.ExecuteWriteAsync((c, tx, _) =>
        {
            var current = CompanionState(c, tx, change.ProfileId).View;
            if (change.Revision != current.Revision)
            {
                return false;
            }
            var revoke = !change.Allowed && current.Options.Any(x => x.Id == current.Choice && x.Cloud && !x.Personal);
            return c.Execute("""
                INSERT INTO ai_companion_preferences(profile_id,revision,funded) VALUES(@ProfileId,1,@Allowed)
                ON CONFLICT(profile_id) DO UPDATE SET revision=revision+1,funded=@Allowed,
                    binding=CASE WHEN @revoke THEN NULL ELSE binding END,confirm_cloud=CASE WHEN @revoke THEN 1 ELSE confirm_cloud END
                """, new { change.ProfileId, change.Allowed, revoke }, tx) == 1;
        }, ct);
}
