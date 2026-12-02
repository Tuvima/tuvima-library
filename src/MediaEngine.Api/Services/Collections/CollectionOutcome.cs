namespace MediaEngine.Api.Services.Collections;

/// <summary>How a collection action ended when it did not simply succeed. The connection point turns it into the same problem answer it gave before.</summary>
internal enum CollectionOutcomeKind
{
    Ok,
    BadRequest,
    NotFound,
    Forbidden,
    Forbid,
    Conflict,
}

/// <summary>A refusal with its plain reason; converts to the outcome of whatever the action would otherwise have returned.</summary>
internal readonly record struct CollectionFailure(CollectionOutcomeKind Kind, string? Detail);

/// <summary>Builds the refusals a collection service can return.</summary>
internal static class CollectionOutcome
{
    /// <summary>The value as an answer, for types (interfaces) an implicit conversion cannot take.</summary>
    public static CollectionOutcome<T> Ok<T>(T value) => new(CollectionOutcomeKind.Ok, value, null);

    public static CollectionFailure BadRequest(string detail) => new(CollectionOutcomeKind.BadRequest, detail);

    public static CollectionFailure NotFound(string detail) => new(CollectionOutcomeKind.NotFound, detail);

    /// <summary>A 403 problem answer that carries the plain reason.</summary>
    public static CollectionFailure Forbidden(string detail) => new(CollectionOutcomeKind.Forbidden, detail);

    /// <summary>The bare 403 (no body) the connection point answers with <c>Results.Forbid()</c>.</summary>
    public static CollectionFailure Forbid() => new(CollectionOutcomeKind.Forbid, null);

    public static CollectionFailure Conflict(string detail) => new(CollectionOutcomeKind.Conflict, detail);
}

/// <summary>
/// What a collection service answers: the value, or a refusal with its reason. Services return this instead of an HTTP result so
/// the connection point only shapes the answer.
/// </summary>
internal readonly record struct CollectionOutcome<T>(CollectionOutcomeKind Kind, T? Value, string? Detail)
{
    public static implicit operator CollectionOutcome<T>(T value) => new(CollectionOutcomeKind.Ok, value, null);

    public static implicit operator CollectionOutcome<T>(CollectionFailure failure) => new(failure.Kind, default, failure.Detail);
}

/// <summary>The value of an action that answers a plain 200 with no body.</summary>
internal readonly record struct CollectionDone;
