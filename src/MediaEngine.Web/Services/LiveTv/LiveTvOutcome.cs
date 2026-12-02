using MediaEngine.Contracts.LiveTv;

namespace MediaEngine.Web.Services.LiveTv;

/// <summary>
/// What a Live TV call came back with, as the screens read it: the answer, a plain refusal (the Engine's sentence), the "tuners busy" answer
/// with what is using them, or "the Engine could not be reached". A refusal is an expected answer (not allowed to record, no tuner free), so it
/// is never logged as a failure. Dashboard presentation only, never JSON.
/// </summary>
public sealed record LiveTvOutcome<T>
{
    public T? Value { get; init; }

    public bool IsOk { get; init; }

    /// <summary>The HTTP status of a refusal; 0 when there was none.</summary>
    public int Status { get; init; }

    /// <summary>The Engine's fixed word for a refusal (for example <c>disk_low</c>), when it gave one.</summary>
    public string? Code { get; init; }

    /// <summary>The Engine's plain sentence for a refusal, or ours when it could not be reached.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>Set when every stream of a source is in use: the sentence, what is using them and the choice to stop one.</summary>
    public LiveTvBusyResponse? Busy { get; init; }

    public bool Unreachable { get; init; }

    public static LiveTvOutcome<T> Ok(T value) => new() { Value = value, IsOk = true };

    public static LiveTvOutcome<T> Refused(int status, string? code, string? message) => new()
    {
        Status = status,
        Code = code,
        Message = string.IsNullOrWhiteSpace(message) ? "Live TV could not do that right now." : message,
    };

    public static LiveTvOutcome<T> TunersBusy(LiveTvBusyResponse busy) => new()
    {
        Status = 409,
        Code = busy.Code,
        Message = busy.Message,
        Busy = busy,
    };

    public static LiveTvOutcome<T> Down() => new()
    {
        Unreachable = true,
        Message = "Library could not reach the Engine, so Live TV is not available right now.",
    };
}
