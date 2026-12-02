namespace MediaEngine.Api.Services.Settings;

/// <summary>How a settings action ended when it did not simply succeed. The connection point turns it into the same problem answer it gave before.</summary>
internal enum SettingsOutcomeKind
{
    Ok,
    BadRequest,
    NotFound,
    Conflict,

    /// <summary>A 403 problem answer that carries the plain reason (a provider that cannot be removed).</summary>
    Forbidden,

    /// <summary>The 409 "secure the account first" answer the sign-in policy gives before it lets others in.</summary>
    SecureAccountFirst,
}

/// <summary>A refusal with its plain reason; converts to the outcome of whatever the action would otherwise have returned.</summary>
internal readonly record struct SettingsFailure(SettingsOutcomeKind Kind, string? Detail);

/// <summary>Builds the refusals a settings service can return.</summary>
internal static class SettingsOutcome
{
    public static SettingsFailure BadRequest(string detail) => new(SettingsOutcomeKind.BadRequest, detail);

    public static SettingsFailure NotFound(string detail) => new(SettingsOutcomeKind.NotFound, detail);

    public static SettingsFailure Conflict(string detail) => new(SettingsOutcomeKind.Conflict, detail);

    public static SettingsFailure Forbidden(string detail) => new(SettingsOutcomeKind.Forbidden, detail);

    public static SettingsFailure SecureAccountFirst() => new(SettingsOutcomeKind.SecureAccountFirst, null);
}

/// <summary>
/// What a settings service answers: the value, or a refusal with its reason. Services return this instead of an HTTP result so the
/// connection point only shapes the answer.
/// </summary>
internal readonly record struct SettingsOutcome<T>(SettingsOutcomeKind Kind, T? Value, string? Detail)
{
    public static implicit operator SettingsOutcome<T>(T value) => new(SettingsOutcomeKind.Ok, value, null);

    public static implicit operator SettingsOutcome<T>(SettingsFailure failure) => new(failure.Kind, default, failure.Detail);
}

/// <summary>The value of an action that answers with no body (a 204, or a bare 200).</summary>
internal readonly record struct SettingsDone;
