using MediaEngine.Api.Services.Security;
using MediaEngine.Api.Services.Settings;
using MediaEngine.Application.Settings;
using MediaEngine.Contracts.WriteBack;

namespace MediaEngine.Api.Http;

/// <summary>Turns what a settings service answers into the HTTP result the action always gave: the value, or the same problem answer.</summary>
internal static class SettingsOutcomeResults
{
    /// <summary>The value as a 200, or the same problem answer the action gave before it moved.</summary>
    public static IResult ToResult<T>(this SettingsOutcome<T> outcome) =>
        outcome.Kind == SettingsOutcomeKind.Ok ? Results.Ok(outcome.Value) : Refusal(outcome.Kind, outcome.Detail);

    /// <summary>The answer of an action with nothing to return: a 204, or the refusal.</summary>
    public static IResult ToNoContentResult(this SettingsOutcome<SettingsDone> outcome) =>
        outcome.Kind == SettingsOutcomeKind.Ok ? Results.NoContent() : Refusal(outcome.Kind, outcome.Detail);

    /// <summary>The answer of an action that returns a bare 200 with no body, or the refusal.</summary>
    public static IResult ToEmptyOkResult(this SettingsOutcome<SettingsDone> outcome) =>
        outcome.Kind == SettingsOutcomeKind.Ok ? Results.Ok() : Refusal(outcome.Kind, outcome.Detail);

    /// <summary>"Write now": a 202 that names where the schedule can be read, or the refusal.</summary>
    public static IResult ToAcceptedResult(this SettingsOutcome<FileWriteScheduleDto> outcome) =>
        outcome.Kind == SettingsOutcomeKind.Ok
            ? Results.Accepted("/settings/writeback/schedule", outcome.Value)
            : Refusal(outcome.Kind, outcome.Detail);

    /// <summary>A refusal as the problem answer the action gave before it moved.</summary>
    public static IResult ToResult(this SettingsFailure failure) => Refusal(failure.Kind, failure.Detail);

    private static IResult Refusal(SettingsOutcomeKind kind, string? detail) =>
        kind switch
        {
            SettingsOutcomeKind.BadRequest => ApiErrors.BadRequest(detail!),
            SettingsOutcomeKind.NotFound => ApiErrors.NotFound(detail!),
            SettingsOutcomeKind.Conflict => ApiErrors.Conflict(detail!),
            SettingsOutcomeKind.Forbidden => Results.Problem(detail: detail, statusCode: StatusCodes.Status403Forbidden),
            _ => SecureAccountGate.Refusal(),
        };
}
