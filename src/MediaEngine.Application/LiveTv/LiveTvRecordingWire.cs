using MediaEngine.Contracts.LiveTv;
using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Application.LiveTv;

/// <summary>Turns recording rows into the wire types the Dashboard and the native clients read (kept here so the Engine's connection points never import the data store).</summary>
public static class LiveTvRecordingWire
{
    public static LiveTvRecordingDto ToDto(LiveTvRecording recording, IReadOnlyDictionary<Guid, string> names, LiveTvCaller caller) => new()
    {
        Id = recording.Id,
        RuleId = recording.RuleId,
        ChannelId = recording.ChannelId,
        ChannelName = recording.ChannelName,
        Title = recording.Title,
        Subtitle = recording.Subtitle,
        Description = recording.Description,
        SeasonNumber = recording.SeasonNumber,
        EpisodeNumber = recording.EpisodeNumber,
        ProgramStartsAt = recording.ProgramStartsAt,
        ProgramEndsAt = recording.ProgramEndsAt,
        StartsAt = recording.StartsAt,
        EndsAt = recording.EndsAt,
        State = recording.Status,
        Note = recording.StatusNote,
        FileBytes = recording.FileBytes,
        ProfileId = recording.ProfileId,
        ProfileName = recording.ProfileId is { } owner && names.TryGetValue(owner, out var name) ? name : null,
        CanManage = caller.IsAdministrator || recording.ProfileId == caller.ProfileId,
        InLibrary = recording.HandedToLibraryAt is not null,
    };

    public static LiveTvRecordingRuleDto ToDto(LiveTvRecordingRule rule, IReadOnlyDictionary<Guid, string> names, LiveTvCaller caller) => new()
    {
        Id = rule.Id,
        Title = rule.Title,
        ChannelId = rule.ChannelId,
        ChannelName = rule.ChannelName,
        Scope = rule.Scope,
        KeepLast = rule.KeepLast,
        StartEarlyMinutes = rule.StartEarlySeconds / 60,
        EndLateMinutes = rule.EndLateSeconds / 60,
        Status = rule.Status,
        Note = rule.LastNote,
        ProfileId = rule.ProfileId,
        ProfileName = names.TryGetValue(rule.ProfileId, out var name) ? name : null,
        CanManage = caller.IsAdministrator || rule.ProfileId == caller.ProfileId,
    };

    public static LiveTvRecordedShowDto ToDto(LiveTvRecordedShow show) => new()
    {
        ShowKey = show.TitleKey,
        Title = show.Title,
        Recordings = show.Recordings,
        TotalBytes = show.TotalBytes,
        LatestProgramStartsAt = show.LatestProgramStartsAt,
    };
}
