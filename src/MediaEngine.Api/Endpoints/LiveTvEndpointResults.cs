using MediaEngine.Api.Http;
using MediaEngine.Application.LiveTv;
using MediaEngine.Contracts.LiveTv;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Turns what the Live TV services answer into wire types and error answers. A refusal is always a plain sentence; a "tuners busy" refusal
/// carries what is using the streams so the person can choose to stop one (spec live-tv-and-dvr D7). Nothing here ever carries a stream address.
/// </summary>
internal static class LiveTvEndpointResults
{
    public static IResult Refused(LiveTvRefusedException refusal, LiveTvCaller? caller = null) => refusal switch
    {
        LiveTvBusyException busy => Results.Json(ToBusyResponse(busy.Busy, caller), statusCode: StatusCodes.Status409Conflict),
        _ => refusal.Kind switch
        {
            LiveTvRefusal.NotFound => ApiErrors.NotFound(refusal.Message),
            LiveTvRefusal.Forbidden => refusal.Code is null ? ApiErrors.Forbidden(refusal.Message) : ApiErrors.Forbidden(refusal.Code, refusal.Message),
            LiveTvRefusal.BadRequest => ApiErrors.BadRequest(refusal.Message),
            LiveTvRefusal.Busy => ApiErrors.Conflict(refusal.Code ?? "tuners_busy", refusal.Message),
            _ => refusal.Code is null
                ? ApiErrors.Problem(StatusCodes.Status503ServiceUnavailable, "Live TV is not available", refusal.Message)
                : ApiErrors.Conflict(refusal.Code, refusal.Message),
        },
    };

    /// <summary>The busy answer. <paramref name="caller"/> decides which uses the person may stop; when it is not known none is offered.</summary>
    public static LiveTvBusyResponse ToBusyResponse(LiveTvBusy busy, LiveTvCaller? caller) => new()
    {
        Message = busy.Message,
        SourceId = busy.SourceId,
        SourceName = busy.SourceName,
        Limit = busy.Limit,
        InUse = [.. busy.InUse.Select(use => ToDto(use, caller))],
    };

    public static LiveTvTunerUseDto ToDto(TunerUse use, LiveTvCaller? caller) => new()
    {
        Id = use.Id,
        Kind = use.Kind == TunerUseKind.Recording ? "recording" : "live",
        ChannelName = use.ChannelName,
        Title = use.Title,
        ProfileName = use.ProfileName,
        StartedAt = use.StartedAt,
        CanStop = caller is not null && (caller.IsAdministrator || use.ProfileId == caller.ProfileId),
    };
}
