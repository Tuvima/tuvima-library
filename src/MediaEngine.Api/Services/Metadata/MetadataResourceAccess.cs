using MediaEngine.Domain.Authorization;

namespace MediaEngine.Api.Services.Metadata;

/// <summary>
/// The per-request resource check a metadata action makes part-way through. The connection point supplies the implementation
/// (it holds the request and the signed-in person), so every decision is still made on the request path and in the same place
/// in the sequence as before the service took over the rest of the work.
/// </summary>
internal interface IMetadataResourceAccess
{
    /// <summary>Whether the signed-in person holds <paramref name="permission"/> on the scope's artwork owner (or its field owner).</summary>
    ValueTask<bool> AllowsScopeAsync(EditorScopeResolution scope, ApplicationPermissionId permission, CancellationToken ct);

    /// <summary>Whether the signed-in person holds <paramref name="permission"/> on the media file.</summary>
    ValueTask<bool> AllowsAssetAsync(Guid assetId, ApplicationPermissionId permission, CancellationToken ct);
}

/// <summary>The first picture file of an upload, read lazily so the request is only read when the action gets that far.</summary>
internal sealed record ArtworkUploadFile(long Length, string ContentType, Func<Stream> Open);

/// <summary>An uploaded picture: whether the request is a form at all, and how to read its first file.</summary>
internal sealed record ArtworkUploadSource(bool IsForm, Func<CancellationToken, Task<ArtworkUploadFile?>> ReadFirstFileAsync);
