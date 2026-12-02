using MediaEngine.Api.Services.ItemCanonical;

namespace MediaEngine.Api.Http;

/// <summary>
/// Turns what an item service answers into the HTTP result the action always gave: the value, or the same problem answer. Shared by the
/// item connection point and the one write path (the retail match) that still answers with an HTTP result for the edit session.
/// </summary>
internal static class ItemCanonicalOutcomeResults
{
    /// <summary>The value as a 200, or the same problem answer the action gave before it moved.</summary>
    public static IResult ToResult<T>(this ItemCanonicalOutcome<T> outcome) =>
        outcome.Kind switch
        {
            ItemCanonicalOutcomeKind.Ok => Results.Ok(outcome.Value),
            ItemCanonicalOutcomeKind.ConflictWithAnswer => Results.Json(outcome.Value, statusCode: StatusCodes.Status409Conflict),
            _ => Refusal(outcome.Kind, outcome.Detail, outcome.Title),
        };

    /// <summary>The answer of an action with nothing to return: a 204, or the refusal.</summary>
    public static IResult ToNoContentResult(this ItemCanonicalOutcome<ItemCanonicalDone> outcome) =>
        outcome.Kind == ItemCanonicalOutcomeKind.Ok ? Results.NoContent() : Refusal(outcome.Kind, outcome.Detail, outcome.Title);

    /// <summary>A refusal as the problem answer the action gave before it moved.</summary>
    public static IResult ToResult(this ItemCanonicalFailure failure) => Refusal(failure.Kind, failure.Detail, failure.Title);

    private static IResult Refusal(ItemCanonicalOutcomeKind kind, string? detail, string? title) =>
        kind switch
        {
            ItemCanonicalOutcomeKind.BadRequest => ApiErrors.BadRequest(detail!),
            ItemCanonicalOutcomeKind.NotFound => ApiErrors.NotFound(detail!),
            ItemCanonicalOutcomeKind.Conflict => ApiErrors.Conflict(detail!),
            ItemCanonicalOutcomeKind.BadGateway => ApiErrors.Problem(StatusCodes.Status502BadGateway, title!, detail!),
            _ => Results.Forbid(),
        };
}
