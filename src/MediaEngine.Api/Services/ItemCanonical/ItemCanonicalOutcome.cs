namespace MediaEngine.Api.Services.ItemCanonical;

/// <summary>How an item action ended when it did not simply succeed. The connection point turns it into the same problem answer it gave before.</summary>
internal enum ItemCanonicalOutcomeKind
{
    Ok,
    BadRequest,
    NotFound,
    Conflict,

    /// <summary>A 409 whose body is the typed answer (the item editor's saved preferences as they now stand), not a problem body.</summary>
    ConflictWithAnswer,

    /// <summary>The bare 403 (no body) the connection point answers with <c>Results.Forbid()</c>.</summary>
    Forbid,

    /// <summary>A 502 problem answer: a provider the action asked could not verify the choice.</summary>
    BadGateway,
}

/// <summary>A refusal with its plain reason; converts to the outcome of whatever the action would otherwise have returned.</summary>
internal readonly record struct ItemCanonicalFailure(ItemCanonicalOutcomeKind Kind, string? Detail, string? Title = null);

/// <summary>Builds the refusals an item service can return.</summary>
internal static class ItemCanonicalOutcome
{
    public static ItemCanonicalFailure BadRequest(string detail) => new(ItemCanonicalOutcomeKind.BadRequest, detail);

    public static ItemCanonicalFailure NotFound(string detail) => new(ItemCanonicalOutcomeKind.NotFound, detail);

    public static ItemCanonicalFailure Conflict(string detail) => new(ItemCanonicalOutcomeKind.Conflict, detail);

    public static ItemCanonicalFailure Forbid() => new(ItemCanonicalOutcomeKind.Forbid, null);

    /// <summary>A 502 problem answer with its own title ("TheTVDB verification is unavailable.").</summary>
    public static ItemCanonicalFailure BadGateway(string title, string detail) => new(ItemCanonicalOutcomeKind.BadGateway, detail, title);

    /// <summary>The 409 that carries the typed answer.</summary>
    public static ItemCanonicalOutcome<T> ConflictWithAnswer<T>(T answer) => new(ItemCanonicalOutcomeKind.ConflictWithAnswer, answer, null, null);
}

/// <summary>
/// What an item service answers: the value, or a refusal with its reason. Services return this instead of an HTTP result so the
/// connection point only shapes the answer.
/// </summary>
internal readonly record struct ItemCanonicalOutcome<T>(ItemCanonicalOutcomeKind Kind, T? Value, string? Detail, string? Title)
{
    public static implicit operator ItemCanonicalOutcome<T>(T value) => new(ItemCanonicalOutcomeKind.Ok, value, null, null);

    public static implicit operator ItemCanonicalOutcome<T>(ItemCanonicalFailure failure) => new(failure.Kind, default, failure.Detail, failure.Title);
}

/// <summary>The value of an action that answers a plain 204 with no body.</summary>
internal readonly record struct ItemCanonicalDone;
