using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Authorization;

namespace MediaEngine.Application.WatchTogether;

/// <summary>Why a call was refused, with the HTTP status the endpoint answers and a plain sentence the app may show.</summary>
public sealed record WatchTogetherFailure(string Code, string Message, int Status, int? RetryAfterSeconds = null);

public readonly record struct WatchTogetherCall<T>(T? Value, WatchTogetherFailure? Failure = null)
{
    public bool IsOk => Failure is null;

    public static WatchTogetherCall<T> Ok(T value) => new(value);
    public static WatchTogetherCall<T> Fail(WatchTogetherFailure failure) => new(default, failure);
}

/// <summary>
/// What the Watch Together endpoints call: the permission rules (<see cref="IWatchTogetherAccessService"/>) in front of the in-memory rooms
/// (<see cref="IWatchTogetherSessionService"/>). Each call starts from the caller's own authority; a profile is only ever acted for by itself.
/// </summary>
public interface IWatchTogetherService
{
    Task<WatchTogetherCall<WatchTogetherStartResultDto>> StartAsync(RequestAuthority caller, bool requestIsOutside, WatchTogetherStartRequestDto request, CancellationToken ct);
    Task<WatchTogetherCall<WatchTogetherInviteResultDto>> InviteAsync(RequestAuthority caller, Guid sessionId, WatchTogetherInviteRequestDto request, CancellationToken ct);
    Task<WatchTogetherCall<WatchTogetherSessionDto>> JoinAsync(RequestAuthority caller, bool requestIsOutside, Guid sessionId, CancellationToken ct);
    WatchTogetherCall<bool> Decline(RequestAuthority caller, Guid sessionId);
    WatchTogetherCall<bool> Leave(RequestAuthority caller, Guid sessionId);
    Task<WatchTogetherCall<WatchTogetherSessionDto>> ControlAsync(RequestAuthority caller, Guid sessionId, WatchTogetherControlRequestDto request, CancellationToken ct);
    WatchTogetherCall<WatchTogetherSyncAdviceDto> Report(RequestAuthority caller, Guid sessionId, WatchTogetherReportDto report);
    WatchTogetherCall<WatchTogetherSessionDto> Get(RequestAuthority caller, Guid sessionId);
    WatchTogetherCall<WatchTogetherInviteListDto> Invites(RequestAuthority caller);
    Task<WatchTogetherCall<WatchTogetherInviteeListDto>> InviteesAsync(RequestAuthority caller, bool requestIsOutside, Guid assetId, CancellationToken ct);
    Task<WatchTogetherCall<WatchTogetherSettingsDto>> GetSettingsAsync(RequestAuthority caller, Guid? profileId, CancellationToken ct);
    Task<WatchTogetherCall<WatchTogetherSettingsDto>> UpdateSettingsAsync(RequestAuthority caller, Guid profileId, WatchTogetherSettingsUpdateDto update, CancellationToken ct);
}
