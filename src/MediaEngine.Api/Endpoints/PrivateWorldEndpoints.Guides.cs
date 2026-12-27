using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.ReadServices;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Api.Endpoints;

internal static partial class PrivateWorldEndpoints
{
    private sealed record Membership(string Name, HashSet<Guid> Allowed, Dictionary<Guid, string> Titles);

    private static async Task<Membership?> MembersAsync(IServiceProvider services, Guid owner, Guid collection, CancellationToken ct)
    {
        if (await services.GetRequiredService<IProfileRepository>().GetByIdAsync(owner, ct) is not { } profile)
        {
            return null;
        }
        var rows = await services.GetRequiredService<AuthorizedDisplayProjectionReadService>().LoadAuthorizedAssetsAsync(ct);
        var allowed = rows.Select(x => x.WorkId).ToHashSet();
        var catalog = services.GetRequiredService<CollectionCatalogReadService>();
        var summary = await catalog.GetSummaryAsync(collection, profile, ct, allowed);
        if (summary == null)
        {
            return null;
        }
        var result = await catalog.GetItemsAsync(collection, profile, CollectionCatalogReadService.MaxPagedItems, ct, allowed);
        return result.Found && !result.Forbidden ? new(summary.Name, allowed, result.Items
            .Where(x => allowed.Contains(x.WorkId)).DistinctBy(x => x.WorkId).ToDictionary(x => x.WorkId, x => x.Title)) : null;
    }

    private static async Task<IResult> SettingsAsync(Guid collection, GuideUpdate? update, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var services = http.RequestServices;
        var actor = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(http, ct);
        if (actor.PrincipalKind != PrincipalKind.Human || actor.ActiveProfileId is not Guid owner ||
            await MembersAsync(services, owner, collection, ct) is not { } members)
        {
            return ApiErrors.NotFound("Collection unavailable.");
        }

        var store = new PersonalGuideStore(services.GetRequiredService<IDatabaseConnection>());
        bool Current(Guid source, Guid target) => members.Titles.ContainsKey(source) && members.Titles.ContainsKey(target);
        if (update != null)
        {
            PersonalGuideStore.Connection? edit = null;
            if (update.Change is { } change)
            {
                if (change.Source == change.Target || change.Note?.Trim() is not { Length: <= 500 } note ||
                    !members.Allowed.Contains(change.Source) || !members.Allowed.Contains(change.Target) ||
                    note.Length > 0 && !Current(change.Source, change.Target))
                {
                    return ApiErrors.NotFound("Connection unavailable.");
                }
                edit = new() { Source = change.Source, Target = change.Target, Note = note };
            }
            await store.SaveAsync(owner, collection, update.Enabled, edit, ct);
        }
        var choices = store.Read(owner, collection, null, ct)
            .Where(x => members.Allowed.Contains(x.Source) && members.Allowed.Contains(x.Target)).ToArray();
        return Results.Ok(new GuideSettings(choices.Any(x => x.Enabled),
            choices.Select(x => new GuideChoice(x.Source, x.Target, x.Note, Current(x.Source, x.Target))).ToArray()));
    }

    private static async Task<PersonalGuide[]> GuidesAsync(IServiceProvider services, Guid owner, Guid work, CancellationToken ct)
    {
        var store = new PersonalGuideStore(services.GetRequiredService<IDatabaseConnection>());
        var guides = new List<PersonalGuide>();
        foreach (var group in store.Read(owner, null, work, ct).GroupBy(x => x.Collection))
        {
            if (await MembersAsync(services, owner, group.Key, ct) is not { } members || !members.Titles.ContainsKey(work))
            {
                continue;
            }
            foreach (var link in group)
            {
                if (members.Titles.TryGetValue(link.Target, out var title))
                {
                    guides.Add(new(group.Key, members.Name, work, link.Target, title, link.Note));
                }
            }
        }
        return [.. guides];
    }
}
