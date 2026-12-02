using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.Approvals;
using MediaEngine.Api.Services.Plugins;
using MediaEngine.Contracts.Approvals;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// History of approvals (Developer tools spec D-C). Server administrators only: a signed-in person who is an
/// effective administrator always holds the permission behind each item's own action (plugins.manage, ai.manage,
/// identity.applications.write), so this one policy is the strictest that applies. The preview of what an approval covers
/// comes from the approval-required 409 of the action itself.
/// </summary>
internal static class ApprovalEndpoints
{
    internal static RouteGroupBuilder MapApprovalEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/approvals")
            .WithTags("Approvals")
            .RequireEffectiveAdministrator();

        group.MapGet("/", ListAsync)
            .WithName("ListApprovals")
            .WithSummary("The recorded approvals for one item, newest first.")
            .Produces<IReadOnlyList<ApprovalRecordResponse>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        return group;
    }

    internal static async Task<IResult> ListAsync(
        [FromQuery] string? kind,
        [FromQuery(Name = "item_id")] string? itemKey,
        [FromServices] ApprovalService approvals,
        [FromServices] PluginCatalog plugins,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(itemKey))
        {
            return ApiErrors.BadRequest("Give both kind and item_id.");
        }

        if (kind is not (ApprovalKinds.Plugin or ApprovalKinds.ApplicationCredential or ApprovalKinds.Application or ApprovalKinds.Webhook or ApprovalKinds.WatchTogetherTitles))
        {
            return ApiErrors.BadRequest($"Unknown kind '{kind}'.");
        }

        // Plugin ids are matched without regard to case elsewhere; records are stored under the manifest's own spelling.
        var itemId = kind == ApprovalKinds.Plugin
            ? plugins.Get(itemKey)?.Manifest.Id ?? itemKey.Trim()
            : itemKey.Trim();
        return Results.Ok(await approvals.ListAsync(kind, itemId, ct).ConfigureAwait(false));
    }
}
