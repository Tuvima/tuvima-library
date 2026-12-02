using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>A program read from a tuner's own on-air guide.</summary>
internal sealed record OnAirProgram(
    Guid ChannelId,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string Title,
    string? Subtitle,
    string? Description,
    string? Category,
    string? ContentRating,
    int? SeasonNumber,
    int? EpisodeNumber);

/// <summary>
/// Reads the guide a broadcast carries with it (the free guide, spec live-tv-and-dvr D3) from one kind of tuner. A tuner kind without a reader simply
/// has no on-air guide; the person can add a guide file or address instead.
/// </summary>
internal interface IOnAirGuideReader
{
    bool CanRead(LiveTvSource source);

    Task<IReadOnlyList<OnAirProgram>> ReadAsync(
        LiveTvSource source, IReadOnlyList<LiveTvChannel> channels, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
}
