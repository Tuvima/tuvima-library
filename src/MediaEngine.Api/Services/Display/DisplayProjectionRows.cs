using MediaEngine.Contracts.Display;
using MediaEngine.Storage.Display;

namespace MediaEngine.Api.Services.Display;

/// <summary>
/// One collection shown as a lane (Collections and lists spec D9): its name and the display root ids of the items the
/// profile may see, in the collection's order, up to the lane limit. The composer turns the ids into tiles.
/// </summary>
public sealed class DisplayCollectionLaneRow
{
    public Guid CollectionId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Subtitle { get; set; }
    public IReadOnlyList<Guid> WorkIds { get; set; } = [];
}

public sealed class DisplayHomeCollectionRow : IDisplayArtworkRow
{
    public Guid CollectionId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Subtitle { get; set; }
    public string? CollectionType { get; set; }
    public string? PrimaryLane { get; set; }
    public int ItemCount { get; set; }
    public int WatchCount { get; set; }
    public int ReadCount { get; set; }
    public int ListenCount { get; set; }
    public int OtherCount { get; set; }
    public int? EarliestYear { get; set; }
    public int? LatestYear { get; set; }
    public IReadOnlyList<DisplayCardPreviewItemDto> PreviewItems { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public string? CoverUrl { get; set; }
    public string? CoverSmallUrl { get; set; }
    public string? CoverMediumUrl { get; set; }
    public string? CoverLargeUrl { get; set; }
    public string? SquareUrl { get; set; }
    public string? SquareSmallUrl { get; set; }
    public string? SquareMediumUrl { get; set; }
    public string? SquareLargeUrl { get; set; }
    public string? BannerUrl { get; set; }
    public string? BannerSmallUrl { get; set; }
    public string? BannerMediumUrl { get; set; }
    public string? BannerLargeUrl { get; set; }
    public string? BackgroundUrl { get; set; }
    public string? BackgroundSmallUrl { get; set; }
    public string? BackgroundMediumUrl { get; set; }
    public string? BackgroundLargeUrl { get; set; }
    public string? LogoUrl { get; set; }
    public string? CoverWidthPx { get; set; }
    public string? CoverHeightPx { get; set; }
    public string? SquareWidthPx { get; set; }
    public string? SquareHeightPx { get; set; }
    public string? BannerWidthPx { get; set; }
    public string? BannerHeightPx { get; set; }
    public string? BackgroundWidthPx { get; set; }
    public string? BackgroundHeightPx { get; set; }
    public string? AccentColor { get; set; }
}
