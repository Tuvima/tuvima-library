using MediaEngine.Api.Http;
using MediaEngine.Api.Services.Collections;
using MediaEngine.Application.Collections;
using MediaEngine.Contracts.Collections;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// What the collection connection points hand their services and take back from them: the request's form, and the answer turned
/// into the same HTTP result the action always gave.
/// </summary>
internal static class CollectionEndpointAdapters
{
    /// <summary>Turns a service's answer into the value, or the same problem answer the action gave before it moved.</summary>
    public static IResult ToResult<T>(this CollectionOutcome<T> outcome) =>
        outcome.Kind == CollectionOutcomeKind.Ok ? Results.Ok(outcome.Value) : Refusal(outcome.Kind, outcome.Detail);

    /// <summary>The answer of an action with nothing to return: a plain 200, or the refusal.</summary>
    public static IResult ToEmptyResult(this CollectionOutcome<CollectionDone> outcome) =>
        outcome.Kind == CollectionOutcomeKind.Ok ? Results.Ok() : Refusal(outcome.Kind, outcome.Detail);

    /// <summary>The answer of a create: 201 with the new collection's address, or the refusal.</summary>
    public static IResult ToCreatedResult(this CollectionOutcome<CollectionCreatedResponse> outcome) =>
        outcome.Kind == CollectionOutcomeKind.Ok
            ? Results.Created($"/collections/{outcome.Value!.id}", outcome.Value)
            : Refusal(outcome.Kind, outcome.Detail);

    /// <summary>The answer of an artwork read: the file, or the refusal.</summary>
    public static IResult ToFileResult(this CollectionOutcome<CollectionArtworkFile> outcome) =>
        outcome.Kind == CollectionOutcomeKind.Ok
            ? Results.File(outcome.Value!.Bytes, outcome.Value.ContentType, outcome.Value.FileName)
            : Refusal(outcome.Kind, outcome.Detail);

    /// <summary>The request's form as the artwork service reads it: whether it is a form, and its uploaded file when asked for.</summary>
    public static CollectionArtworkUploadSource ToCollectionUploadSource(this HttpRequest request) =>
        new(
            request.HasFormContentType,
            async ct =>
            {
                var form = await request.ReadFormAsync(ct);
                var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
                return file is null ? null : new CollectionArtworkUploadFile(file.Length, file.FileName, file.ContentType, file.OpenReadStream);
            });

    private static IResult Refusal(CollectionOutcomeKind kind, string? detail) =>
        kind switch
        {
            CollectionOutcomeKind.BadRequest => ApiErrors.BadRequest(detail!),
            CollectionOutcomeKind.NotFound => ApiErrors.NotFound(detail!),
            CollectionOutcomeKind.Forbidden => ApiErrors.Forbidden(detail!),
            CollectionOutcomeKind.Conflict => ApiErrors.Conflict(detail!),
            CollectionOutcomeKind.Forbid => Results.Forbid(),
            // A kind this switch does not know refuses (fails closed), as it always has.
            _ => Results.Forbid(),
        };
}
