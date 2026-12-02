namespace MediaEngine.Api.Services.View;

/// <summary>How a View action ended. The connection point (<c>Http/ViewOutcomeResults</c>) turns it into the same answer the action always gave.</summary>
internal enum ViewOutcomeKind
{
    Ok,

    /// <summary>A 201 whose address is <see cref="ViewFailure.Detail"/>.</summary>
    Created,

    Unauthenticated,

    /// <summary>The standard "The View resource was not found." 404.</summary>
    Missing,

    /// <summary>A refusal from the access check; the answer follows <see cref="ViewFailure.Access"/> (401, 403 or the standard 404).</summary>
    Denied,

    NotFound,
    BadRequest,
    Unprocessable,
    Forbidden,
    Conflict,

    /// <summary>A 409 that also carries a stable code.</summary>
    ConflictWithCode,

    /// <summary>A problem answer with its own status and title.</summary>
    Problem,

    /// <summary>The bare 403 (no body) the connection point answers with <c>Results.Forbid()</c>.</summary>
    Forbid,

    /// <summary>The artwork placeholder picture.</summary>
    Placeholder,
}

/// <summary>A refusal with its plain reason; converts to the outcome of whatever the action would otherwise have returned.</summary>
internal readonly record struct ViewFailure(
    ViewOutcomeKind Kind,
    string? Detail = null,
    string? Title = null,
    int Status = 0,
    string? Code = null,
    ViewAccessOutcome Access = ViewAccessOutcome.NotFound);

/// <summary>Builds the answers a View service can return.</summary>
internal static class ViewOutcome
{
    public static ViewFailure Unauthenticated() => new(ViewOutcomeKind.Unauthenticated);

    public static ViewFailure Missing() => new(ViewOutcomeKind.Missing);

    public static ViewFailure NotFound(string detail) => new(ViewOutcomeKind.NotFound, detail);

    public static ViewFailure BadRequest(string detail) => new(ViewOutcomeKind.BadRequest, detail);

    public static ViewFailure Unprocessable(string detail) => new(ViewOutcomeKind.Unprocessable, detail);

    public static ViewFailure Forbidden(string detail) => new(ViewOutcomeKind.Forbidden, detail);

    public static ViewFailure Conflict(string detail) => new(ViewOutcomeKind.Conflict, detail);

    public static ViewFailure Conflict(string code, string detail) => new(ViewOutcomeKind.ConflictWithCode, detail, Code: code);

    public static ViewFailure Problem(int status, string title, string detail) => new(ViewOutcomeKind.Problem, detail, title, status);

    public static ViewFailure Forbid() => new(ViewOutcomeKind.Forbid);

    public static ViewFailure Placeholder() => new(ViewOutcomeKind.Placeholder);

    /// <summary>The refusal an access check gave (401, 403 or the standard 404).</summary>
    public static ViewFailure Denied(ViewAccessOutcome outcome) => new(ViewOutcomeKind.Denied, Access: outcome);

    /// <summary>The value when the access check allowed it and there is one; otherwise the refusal the check gave (an allowed check with nothing to return is the standard 404).</summary>
    public static ViewOutcome<T> FromAccess<T>(ViewAccessOutcome outcome, T? value) =>
        outcome == ViewAccessOutcome.Allowed && value is not null ? new ViewOutcome<T>(ViewOutcomeKind.Ok, value, null, null, 0, null, outcome) : Denied(outcome);

    /// <summary>A 201 with the new item's address.</summary>
    public static ViewOutcome<T> Created<T>(string location, T value) => new(ViewOutcomeKind.Created, value, location, null, 0, null, ViewAccessOutcome.Allowed);

    /// <summary>The 204 of an action with nothing to return.</summary>
    public static ViewOutcome<ViewDone> NoContent() => new ViewDone();
}

/// <summary>
/// What a View service answers: the value, or a refusal with its reason. Services return this instead of an HTTP result so the connection
/// point only shapes the answer.
/// </summary>
internal readonly record struct ViewOutcome<T>(ViewOutcomeKind Kind, T? Value, string? Detail, string? Title, int Status, string? Code, ViewAccessOutcome Access)
{
    public static implicit operator ViewOutcome<T>(T value) => new(ViewOutcomeKind.Ok, value, null, null, 0, null, ViewAccessOutcome.Allowed);

    public static implicit operator ViewOutcome<T>(ViewFailure failure) =>
        new(failure.Kind, default, failure.Detail, failure.Title, failure.Status, failure.Code, failure.Access);

    /// <summary>True when the action went through.</summary>
    public bool IsOk => Kind == ViewOutcomeKind.Ok;
}

/// <summary>The value of an action that answers a plain 204 with no body.</summary>
internal readonly record struct ViewDone;

/// <summary>A file the connection point streams back: the path, its type and whether a range request may be answered.</summary>
internal sealed record ViewFileAnswer(string Path, string? ContentType, bool EnableRangeProcessing);

/// <summary>The wording of the refusals several View actions share.</summary>
internal static class ViewRefusals
{
    public const string DocumentsNotAllowed = "Documents are not available for this profile.";
    public const string PersonalVideosNotAllowed = "Personal videos are not available for this profile.";
    public const string PhotosNotAllowed = "Photos are not available for this profile.";
    public const string NotPermitted = "View access is not permitted.";
    public const string MissingResource = "The View resource was not found.";
    public const string UnauthenticatedTitle = "Authentication required.";
    public const string UnauthenticatedDetail = "A trusted View profile is required.";

    /// <summary>What Move to Trash answers (409) for an item in a read-only folder.</summary>
    public const string ReadOnlyTrash = "This item is in a read-only folder, so it can't be moved to Trash.";

    /// <summary>What a Gallery add answers (400) for an id that is not in the Gallery owner's Personal Space.</summary>
    public const string UnknownGalleryItem = "Every Gallery item must belong to the Gallery owner's Personal Space.";

    public static ViewFailure DocumentsRefused() => ViewOutcome.Forbidden(DocumentsNotAllowed);

    /// <summary>The refusal for a View kind (photos, personal_videos, documents) the profile may not use.</summary>
    public static ViewFailure KindRefused(string kind) => kind switch
    {
        MediaEngine.Domain.PersonalMedia.ViewContentKinds.Documents => DocumentsRefused(),
        MediaEngine.Domain.PersonalMedia.ViewContentKinds.PersonalVideos => ViewOutcome.Forbidden(PersonalVideosNotAllowed),
        _ => ViewOutcome.Forbidden(PhotosNotAllowed),
    };
}
