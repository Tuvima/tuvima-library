using MediaEngine.Contracts.LiveTv;
using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>Maps Live TV rows into the wire types. No map ever carries a stream address or a provider address.</summary>
internal static class LiveTvContractMapper
{
    public static LiveTvSourceDto ToDto(LiveTvSourceView view) => new()
    {
        Id = view.Source.Id,
        Kind = view.Source.Kind,
        Name = view.Source.Name,
        Status = view.Source.Status,
        DeviceModel = view.Source.DeviceModel,
        DeviceAddress = view.Source.DeviceAddress,
        TunerCount = view.Source.TunerCount,
        StreamsAtOnce = view.Source.MaxStreams,
        PlaylistLocationKind = view.Source.PlaylistLocationKind,
        GuideLocationKind = view.Source.GuideLocationKind,
        RefreshIntervalMinutes = view.Source.RefreshIntervalMinutes,
        NextRefreshAt = view.Source.NextRefreshAt,
        LastRefreshAt = view.Source.LastRefreshAt,
        LastGoodRefreshAt = view.Source.LastGoodRefreshAt,
        LastRefreshOk = view.Source.LastRefreshOk,
        LastRefreshNote = view.Source.LastRefreshNote,
        GuideLastImportAt = view.Source.GuideLastImportAt,
        RefreshRunning = view.RefreshRunning,
        ChannelCount = view.Counts.Channels,
        VisibleChannelCount = view.Counts.Visible,
        GroupCount = view.Counts.Groups,
        EnabledGroupCount = view.Counts.EnabledGroups,
        UnmatchedChannelCount = view.Counts.Unmatched,
    };

    public static LiveTvChannelsResponse ToResponse(LiveTvChannelPage page) =>
        new() { Total = page.Total, Items = [.. page.Items.Select(ToDto)] };

    public static LiveTvChannelDto ToDto(LiveTvChannel channel) => new()
    {
        Id = channel.Id,
        SourceId = channel.SourceId,
        Number = channel.GuideNumber,
        Name = channel.DisplayName,
        OriginalName = channel.OriginalName,
        UserName = channel.UserName,
        Group = channel.GroupName,
        SortOrder = channel.SortOrder,
        IsHidden = channel.IsHidden,
        GuideMatch = channel.GuideMatch,
    };

    public static LiveTvProgramDto ToDto(LiveTvGuideEntry entry) => new()
    {
        Title = entry.Title,
        Subtitle = entry.Subtitle,
        Description = entry.Description,
        Category = entry.Category,
        ContentRating = entry.ContentRating,
        SeasonNumber = entry.SeasonNumber,
        EpisodeNumber = entry.EpisodeNumber,
        StartsAt = entry.StartsAt,
        EndsAt = entry.EndsAt,
        Origin = entry.Origin,
    };

    public static DiscoveredTunerDto ToDto(DiscoveredTuner tuner) => new()
    {
        DeviceId = tuner.Device.DeviceId,
        Name = tuner.Device.Name,
        Model = tuner.Device.Model,
        Address = tuner.Device.BaseAddress.GetLeftPart(UriPartial.Authority),
        TunerCount = tuner.Device.TunerCount,
        AlreadyAdded = tuner.AlreadyAdded,
    };
}
