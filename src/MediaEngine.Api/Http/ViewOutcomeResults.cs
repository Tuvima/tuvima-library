using System.Security.Cryptography;
using System.Text;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Services.View;
using MediaEngine.Application.View;

namespace MediaEngine.Api.Http;

internal static class ViewDerivativeTag
{
    internal static Microsoft.Net.Http.Headers.EntityTagHeaderValue For(string path)
    {
        var file = new FileInfo(path);
        var key = $"{file.FullName}/{file.Length}/{file.LastWriteTimeUtc.Ticks}";
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{digest}\"", isWeak: true);
    }
}

/// <summary>
/// Turns what a View service answers into the HTTP result the action always gave: the value, or the same problem answer. The View
/// connection point files use the plain helpers here (<see cref="Access"/>, <see cref="Missing"/>, <see cref="Unauthenticated"/>) for the
/// answers they shape themselves.
/// </summary>
internal static class ViewOutcomeResults
{
    /// <summary>The value as a 200 (or a 201 with its address), or the same problem answer the action gave before it moved.</summary>
    public static IResult ToResult<T>(this ViewOutcome<T> outcome) =>
        outcome.Kind switch
        {
            ViewOutcomeKind.Ok => Results.Ok(outcome.Value),
            ViewOutcomeKind.Created => Results.Created(outcome.Detail!, outcome.Value),
            _ => Refusal(outcome.Kind, outcome.Detail, outcome.Title, outcome.Status, outcome.Code, outcome.Access),
        };

    /// <summary>The answer of an action with nothing to return: a 204, or the refusal.</summary>
    public static IResult ToNoContentResult(this ViewOutcome<ViewDone> outcome) =>
        outcome.Kind == ViewOutcomeKind.Ok
            ? Results.NoContent()
            : Refusal(outcome.Kind, outcome.Detail, outcome.Title, outcome.Status, outcome.Code, outcome.Access);

    /// <summary>A file to stream (with range requests when the service asked for them), or the refusal.</summary>
    public static IResult ToFileResult(this ViewOutcome<ViewFileAnswer> outcome) =>
        outcome.Kind == ViewOutcomeKind.Ok
            ? Results.File(outcome.Value!.Path, outcome.Value.ContentType, enableRangeProcessing: outcome.Value.EnableRangeProcessing,
                entityTag: outcome.Value.EnableRangeProcessing ? null : ViewDerivativeTag.For(outcome.Value.Path))
            : Refusal(outcome.Kind, outcome.Detail, outcome.Title, outcome.Status, outcome.Code, outcome.Access);

    /// <summary>A refusal as the problem answer the action gave before it moved.</summary>
    public static IResult ToResult(this ViewFailure failure) =>
        Refusal(failure.Kind, failure.Detail, failure.Title, failure.Status, failure.Code, failure.Access);

    /// <summary>The answer for an access check: the value when allowed, 401 when not signed in, 403 when refused, otherwise the standard 404.</summary>
    public static IResult Access(ViewAccessOutcome outcome, object? value = null) => outcome switch
    {
        ViewAccessOutcome.Allowed when value is not null => Results.Ok(value),
        ViewAccessOutcome.Unauthenticated => Unauthenticated(),
        ViewAccessOutcome.Forbidden => ApiErrors.Forbidden(ViewRefusals.NotPermitted),
        _ => Missing(),
    };

    public static IResult Missing() => ApiErrors.NotFound(ViewRefusals.MissingResource);

    public static IResult Unauthenticated() => ApiErrors.Problem(401, ViewRefusals.UnauthenticatedTitle, ViewRefusals.UnauthenticatedDetail);

    public static IResult DocumentsNotAllowed() => ApiErrors.Forbidden(ViewRefusals.DocumentsNotAllowed);

    public static IResult KindNotAllowed(string kind) => ViewRefusals.KindRefused(kind).ToResult();

    private static IResult Refusal(ViewOutcomeKind kind, string? detail, string? title, int status, string? code, ViewAccessOutcome access) =>
        kind switch
        {
            ViewOutcomeKind.Unauthenticated => Unauthenticated(),
            ViewOutcomeKind.Missing => Missing(),
            ViewOutcomeKind.Denied => Access(access),
            ViewOutcomeKind.NotFound => ApiErrors.NotFound(detail!),
            ViewOutcomeKind.BadRequest => ApiErrors.BadRequest(detail!),
            ViewOutcomeKind.Unprocessable => ApiErrors.Unprocessable(detail!),
            ViewOutcomeKind.Forbidden => ApiErrors.Forbidden(detail!),
            ViewOutcomeKind.Conflict => ApiErrors.Conflict(detail!),
            ViewOutcomeKind.ConflictWithCode => ApiErrors.Conflict(code!, detail!),
            ViewOutcomeKind.Problem => ApiErrors.Problem(status, title!, detail!),
            ViewOutcomeKind.Placeholder => ArtworkFileResults.Placeholder(),
            _ => Results.Forbid(),
        };
}
