namespace MediaEngine.Web.Services.WatchTogether;

/// <summary>
/// What a Watch Together call came back with, as the screens read it: the answer, or a plain refusal (the Engine's code from
/// <c>WatchTogetherRefusals</c> and its sentence), or "the Engine could not be reached". A refusal is an expected answer (no access to the
/// title, a Kid's profile without a parent's yes), not a failure, so it is never logged as one. Dashboard presentation only, never JSON.
/// </summary>
public sealed record WatchTogetherOutcome<T>
{
    public T? Value { get; init; }

    public bool IsOk { get; init; }

    /// <summary>The Engine's refusal code, when it refused with one.</summary>
    public string? Code { get; init; }

    /// <summary>The Engine's plain sentence for a refusal, or ours when it could not be reached.</summary>
    public string Message { get; init; } = string.Empty;

    public bool Unreachable { get; init; }

    /// <summary>When the Engine asked for an approval first (the plain-words statement), what to show. The caller shows it and repeats the call with the hash.</summary>
    public MediaEngine.Contracts.Approvals.ApprovalRequiredResponse? Approval { get; init; }

    public static WatchTogetherOutcome<T> NeedsApproval(MediaEngine.Contracts.Approvals.ApprovalRequiredResponse approval) => new()
    {
        Approval = approval,
        Message = "This needs your approval first.",
    };

    public static WatchTogetherOutcome<T> Ok(T value) => new() { Value = value, IsOk = true };

    public static WatchTogetherOutcome<T> Refused(string? code, string? message) => new()
    {
        Code = code,
        Message = string.IsNullOrWhiteSpace(message) ? "Watch together is not available right now." : message,
    };

    public static WatchTogetherOutcome<T> Down() => new()
    {
        Unreachable = true,
        Message = "Library could not reach the Engine, so Watch together is not available right now.",
    };
}
