using MediaEngine.Api.Http;
using MediaEngine.Api.Services.View;
using MediaEngine.Application.Display;
using MediaEngine.Application.Extras;
using MediaEngine.Application.View;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;
using Microsoft.AspNetCore.Mvc;
using static MediaEngine.Api.Http.ViewOutcomeResults;
using static MediaEngine.Application.View.ViewAccessChecks;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// The Documents Inbox and auto-filing rules: how many documents are waiting, filing one from the Inbox, and a
/// person's own rules. Every route here is closed to a profile that may not use Documents, exactly like the document
/// text route. Rules and the Inbox only ever touch the libraries the resolver approved for the request.
/// </summary>
public static partial class ViewEndpoints
{

    private static void MapDocumentFiling(RouteGroupBuilder group)
    {
        MapMediaDocuments(group);
        group.MapGet("/documents/inbox-summary", async (string? scope, Guid? scopeProfileId,
            IViewRequestProfileContext identity, IViewProfileRepository preferences, IViewScopeResolver resolver,
            IViewResourceAuthorizationService authorization, IDocumentFilingRepository filing, CancellationToken ct) =>
        {
            var (access, refusal) = await ResolveCatalogueAccessAsync(
                scope, scopeProfileId, true, identity, preferences, resolver, authorization, ct);
            return access is null
                ? refusal!
                : Results.Ok(new ViewDocumentInboxSummaryDto(filing.CountInbox(access.Viewer, ct)));
        }).WithName("GetViewDocumentInboxSummary").Produces<ViewDocumentInboxSummaryDto>();

        group.MapPost("/items/{id:guid}/inbox/file", async (Guid id, [FromBody] FileViewDocumentFromInboxRequest request,
            IViewRequestProfileContext identity, IViewProfileRepository preferences, IViewScopeResolver resolver,
            IViewResourceAuthorizationService authorization, IDocumentFilingRepository filing,
            ILocalAssetRepository assets, CancellationToken ct) =>
        {
            // Only your own Inbox is filed from here. Shared documents have no Inbox.
            var decision = await AuthorizeOwnedItemAsync(id, identity, authorization, ct);
            if (!decision.IsAllowed)
            {
                return Access(decision.Outcome);
            }

            try
            {
                var (access, refusal) = await ResolveCatalogueChangeAccessAsync(
                    true, identity, preferences, resolver, authorization, ct);
                if (access is null)
                {
                    return refusal!;
                }

                var write = new FileInboxWrite(
                    request.AcceptSuggestions, request.DocumentDate, request.Correspondent, request.DocumentType, request.Tags,
                    request.Suggestions);
                if (!await filing.FileFromInboxAsync(access.Viewer, id, write, ct))
                {
                    return Missing();
                }

                return assets.Find(id, ct) is { DocumentInfo: { } info } ? Results.Ok(info) : Missing();
            }
            catch (Exception exception) when (exception is ViewCatalogueConflictException or ViewCatalogueAccessException
                or ArgumentException)
            {
                return CatalogueFailure(exception);
            }
        }).WithName("FileViewDocumentFromInbox").Produces<LocalAssetDocumentInfoDto>();

        group.MapGet("/document-rules", async (
            IViewRequestProfileContext identity, IViewProfileRepository preferences, IViewScopeResolver resolver,
            IViewResourceAuthorizationService authorization, ViewDocumentRuleService service, CancellationToken ct) =>
            await RunRuleAsync(identity, preferences, resolver, authorization, changes: false,
                async (access, token) => Results.Ok(await service.ListAsync(access.Authority, access.Viewer, token)), ct))
            .WithName("GetViewDocumentRules").Produces<ViewDocumentRulesDto>();

        group.MapPost("/document-rules", async ([FromBody] SaveViewDocumentRuleRequest request,
            IViewRequestProfileContext identity, IViewProfileRepository preferences, IViewScopeResolver resolver,
            IViewResourceAuthorizationService authorization, ViewDocumentRuleService service, CancellationToken ct) =>
            await RunRuleAsync(identity, preferences, resolver, authorization, changes: true,
                async (access, token) => Results.Ok(await service.CreateAsync(access.Authority, access.Viewer, request, token)), ct))
            .WithName("CreateViewDocumentRule").Produces<ViewDocumentRuleDto>();

        group.MapPut("/document-rules/order", async ([FromBody] ReorderViewDocumentRulesRequest request,
            IViewRequestProfileContext identity, IViewProfileRepository preferences, IViewScopeResolver resolver,
            IViewResourceAuthorizationService authorization, ViewDocumentRuleService service, CancellationToken ct) =>
            await RunRuleAsync(identity, preferences, resolver, authorization, changes: true,
                async (access, token) => await service.ReorderAsync(access.Authority, request.RuleIds ?? [], token)
                    ? Results.NoContent() : Missing(), ct))
            .WithName("ReorderViewDocumentRules").Produces(StatusCodes.Status204NoContent);

        group.MapPut("/document-rules/{id:guid}", async (Guid id, [FromBody] SaveViewDocumentRuleRequest request,
            IViewRequestProfileContext identity, IViewProfileRepository preferences, IViewScopeResolver resolver,
            IViewResourceAuthorizationService authorization, ViewDocumentRuleService service, CancellationToken ct) =>
            await RunRuleAsync(identity, preferences, resolver, authorization, changes: true,
                async (access, token) => await service.UpdateAsync(access.Authority, access.Viewer, id, request, token)
                    is { } updated ? Results.Ok(updated) : Missing(), ct))
            .WithName("UpdateViewDocumentRule").Produces<ViewDocumentRuleDto>();

        group.MapDelete("/document-rules/{id:guid}", async (Guid id,
            IViewRequestProfileContext identity, IViewProfileRepository preferences, IViewScopeResolver resolver,
            IViewResourceAuthorizationService authorization, ViewDocumentRuleService service, CancellationToken ct) =>
            await RunRuleAsync(identity, preferences, resolver, authorization, changes: true,
                async (access, token) => await service.DeleteAsync(access.Authority, id, token)
                    ? Results.NoContent() : Missing(), ct))
            .WithName("DeleteViewDocumentRule").Produces(StatusCodes.Status204NoContent);

        group.MapPost("/document-rules/test", async ([FromBody] SaveViewDocumentRuleRequest request,
            IViewRequestProfileContext identity, IViewProfileRepository preferences, IViewScopeResolver resolver,
            IViewResourceAuthorizationService authorization, ViewDocumentRuleService service, CancellationToken ct) =>
            await RunRuleAsync(identity, preferences, resolver, authorization, changes: false,
                async (access, token) => Results.Ok(await service.TestAsync(access.Authority, access.Viewer, request, token)), ct))
            .WithName("TestViewDocumentRule").Produces<ViewDocumentRuleTestDto>();

        group.MapPost("/document-rules/apply", async (
            IViewRequestProfileContext identity, IViewProfileRepository preferences, IViewScopeResolver resolver,
            IViewResourceAuthorizationService authorization, ViewDocumentRuleService service, CancellationToken ct) =>
            await RunRuleAsync(identity, preferences, resolver, authorization, changes: true,
                async (access, token) => Results.Ok(
                    new ViewDocumentRulesApplyResultDto(await service.ApplyToExistingAsync(access.Authority, token))), ct))
            .WithName("ApplyViewDocumentRules").Produces<ViewDocumentRulesApplyResultDto>();
    }

    /// <summary>
    /// Opens a rules route: refuses a profile that may not use Documents, and an app when the route
    /// <paramref name="changes"/> rules or documents, then runs the work. A rule can only name
    /// things the person can see, so a failure never says why a name was refused.
    /// </summary>
    private static async Task<IResult> RunRuleAsync(
        IViewRequestProfileContext identity, IViewProfileRepository preferences, IViewScopeResolver resolver,
        IViewResourceAuthorizationService authorization, bool changes,
        Func<CatalogueAccess, CancellationToken, Task<IResult>> work, CancellationToken ct)
    {
        try
        {
            var (access, refusal) = changes
                ? await ResolveCatalogueChangeAccessAsync(true, identity, preferences, resolver, authorization, ct)
                : await ResolveCatalogueAccessAsync(null, null, true, identity, preferences, resolver, authorization, ct);
            return access is null ? refusal! : await work(access, ct);
        }
        catch (ViewDocumentRuleForbiddenException exception)
        {
            return ApiErrors.Forbidden(exception.Message);
        }
        catch (Exception exception) when (exception is ViewCatalogueConflictException or ViewCatalogueAccessException
            or ArgumentException)
        {
            return CatalogueFailure(exception);
        }
    }

    private static void MapMediaDocuments(RouteGroupBuilder group)
    {
        group.MapGet("/documents/attachments", async (string scope, string? q,
            IViewRequestProfileContext identity, IViewProfileRepository preferences, IViewScopeResolver resolver,
            IViewResourceAuthorizationService authorization, [FromServices] IDisplayProjectionReadService display,
            [FromServices] SupportingFileSearchService documents, CancellationToken ct) =>
        {
            if (scope is not ("mine" or "shared"))
            {
                return ApiErrors.BadRequest("Choose Mine or Shared.");
            }

            var (access, refusal) = await ResolveCatalogueAccessAsync(scope, null, true, identity, preferences, resolver, authorization, ct);
            if (access is null)
            {
                return refusal!;
            }

            if (access.Authority.PrincipalKind != PrincipalKind.Human)
            {
                return ApiErrors.Forbidden("Sign in as a person to use media documents.");
            }

            var rows = await display.LoadWorksAsync(ct);
            return Results.Ok(await documents.DocumentsAsync(access.Authority.ActiveProfileId!.Value, rows, q, ct));
        }).WithName("GetMediaDocuments").Produces<IReadOnlyList<MediaDocumentDto>>();

        group.MapPut("/documents/attachments/{id:guid}/tag", async (Guid id, string scope, MediaDocumentTagRequest request,
            IViewRequestProfileContext identity, IViewProfileRepository preferences, IViewScopeResolver resolver,
            IViewResourceAuthorizationService authorization, [FromServices] IDisplayProjectionReadService display,
            [FromServices] SupportingFileSearchService documents, [FromServices] IItemExtraRepository extras, CancellationToken ct) =>
        {
            if (scope is not ("mine" or "shared") || string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 64)
            {
                return ApiErrors.BadRequest("Choose Mine or Shared and enter a tag of up to 64 characters.");
            }

            var (access, refusal) = await ResolveCatalogueAccessAsync(scope, null, true, identity, preferences, resolver, authorization, ct);
            if (access is null)
            {
                return refusal!;
            }

            if (access.Authority.PrincipalKind != PrincipalKind.Human)
            {
                return ApiErrors.Forbidden("Sign in as a person to use media documents.");
            }

            var profileId = access.Authority.ActiveProfileId!.Value;
            var rows = await documents.DocumentsAsync(profileId, await display.LoadWorksAsync(ct), null, ct);
            if (!rows.Any(row => row.ExtraId == id))
            {
                return ApiErrors.NotFound("The document is unavailable.");
            }

            await extras.SetDocumentTagAsync(profileId, id, request.Name, request.Present, ct);
            return Results.NoContent();
        }).WithName("SetMediaDocumentTag").Produces(StatusCodes.Status204NoContent);
    }
}
