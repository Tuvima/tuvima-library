using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Metadata;
using MediaEngine.Domain.Authorization;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// What the metadata connection point hands its services and takes back from them: the request's form, the per-request
/// resource checks, and the answer turned into the same HTTP result the action always gave.
/// </summary>
internal static class MetadataEndpointAdapters
{
    /// <summary>Turns a service's answer into the value, or the same problem answer the action gave before it moved.</summary>
    public static IResult ToResult<T>(this MetadataOutcome<T> outcome) =>
        outcome.Kind switch
        {
            MetadataOutcomeKind.Ok => Results.Ok(outcome.Value),
            MetadataOutcomeKind.BadRequest => ApiErrors.BadRequest(outcome.Detail!),
            _ => ApiErrors.NotFound(outcome.Detail!),
        };

    /// <summary>The request's form as the services read it: whether it is a form, and its first file when asked for.</summary>
    public static ArtworkUploadSource ToUploadSource(this HttpRequest request) =>
        new(
            request.HasFormContentType,
            async ct =>
            {
                var form = await request.ReadFormAsync(ct);
                var file = form.Files.FirstOrDefault();
                return file is null ? null : new ArtworkUploadFile(file.Length, file.ContentType, file.OpenReadStream);
            });
}

/// <summary>The resource checks of one request, made by the connection point's own authorization service.</summary>
internal sealed class RequestResourceAccess(
    HttpContext httpContext,
    CatalogueResourceAuthorizationService resources) : IMetadataResourceAccess
{
    public ValueTask<bool> AllowsScopeAsync(EditorScopeResolution scope, ApplicationPermissionId permission, CancellationToken ct) =>
        MetadataEndpoints.HasEditorScopeAccessAsync(httpContext, resources, scope, permission, ct);

    public async ValueTask<bool> AllowsAssetAsync(Guid assetId, ApplicationPermissionId permission, CancellationToken ct) =>
        await resources.EvaluateAssetAsync(httpContext, assetId, permission, ct).ConfigureAwait(false) == CatalogueResourceAccess.Allowed;
}
