using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Application.ReadServices;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Endpoints;

internal static partial class PrivateWorldEndpoints
{
    private static async Task<PrivateWorldService.Membership?> MembersAsync(IServiceProvider services, Guid owner, Guid collection, CancellationToken ct)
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

        var service = ActivatorUtilities.CreateInstance<PrivateWorldService>(services);
        var result = await service.SettingsAsync(owner, collection, update, members, ct);
        return result == null ? ApiErrors.NotFound("Connection unavailable.") : Results.Ok(result);
    }
}
