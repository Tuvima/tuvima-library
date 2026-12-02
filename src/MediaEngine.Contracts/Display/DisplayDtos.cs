using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.Display;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DisplaySubjectKind { Work, TvShow, TvEpisode, Album }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DisplayContinuationState { Unstarted, InProgress, Completed }

public sealed record DisplayEpisodeContextDto(
    Guid ShowWorkId, Guid EpisodeWorkId, Guid EpisodeAssetId,
    string ShowTitle, string EpisodeTitle, int? SeasonNumber, int? EpisodeNumber,
    DisplayContinuationState State, double? PositionSeconds, double? DurationSeconds);

public sealed record DisplayPageDto(
    string Key,
    string Title,
    string? Subtitle,
    DisplayHeroDto? Hero,
    IReadOnlyList<DisplayShelfDto> Shelves,
    IReadOnlyList<DisplayCardDto> Catalog)
{
    public IReadOnlyList<DisplayHeroDto> Spotlights { get; init; } = [];
    public int TotalCount { get; init; }
    public DisplayBrowseFacetsDto? Facets { get; init; }
    public IReadOnlyList<DisplayTimelinePeriodDto>? Timeline { get; init; }
}

public sealed record DisplayTimelinePeriodDto(int Year, int Count, int Offset);

public sealed record DisplayBrowseFacetsDto(
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> Creators,
    IReadOnlyList<string> Years)
{
    /// <summary>Vibes the Vibe tags plugin chose for items in this view; empty when the plugin is off.</summary>
    public IReadOnlyList<string> Vibes { get; init; } = [];

    /// <summary>Themes the Description insights plugin chose for items in this view; empty when the plugin is off.</summary>
    public IReadOnlyList<string> Themes { get; init; } = [];
}

public sealed record DisplayHeroDto(
    string Title,
    string? Subtitle,
    string? Eyebrow,
    DisplayArtworkDto Artwork,
    DisplayProgressDto? Progress,
    IReadOnlyList<DisplayActionDto> Actions)
{
    public IReadOnlyList<string> Facts { get; init; } = [];
    public Guid? Id { get; init; }
    public Guid? WorkId { get; init; }
    public Guid? CollectionId { get; init; }
    public string? MediaType { get; init; }
    public string? Presentation { get; init; }
    public DisplaySubjectKind Subject { get; init; }
    public DisplayContinuationState ContinuationState { get; init; }
    public DisplayEpisodeContextDto? EpisodeContext { get; init; }
    public string? Tagline { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = [];
    public IReadOnlyList<DisplayCardPreviewItemDto> PreviewItems { get; init; } = [];
    public int? PreviewTotalCount { get; init; }

    /// <summary>Cover addresses for the "Recently added music" hero slide's collage (up to eight); empty for every other slide.</summary>
    public IReadOnlyList<string> CollageUrls { get; init; } = [];

    /// <summary>True when the person is in the middle of this item (Home hero "started"); false for newly added ("new").</summary>
    public bool IsContinued { get; init; }

    /// <summary>The name of the plugin that suggested this slide ("Suggested by ..."); null for slides the Library chose itself.</summary>
    public string? SuggestedBy { get; init; }

    /// <summary>The plugin's short reason for suggesting the slide, such as "Because you finished Dune".</summary>
    public string? SuggestedReason { get; init; }

    /// <summary>True when Local AI produced the suggestion, so the Dashboard can mark it "AI".</summary>
    public bool SuggestedByAi { get; init; }
}

public sealed record DisplayShelfDto(
    string Key,
    string Title,
    string? Subtitle,
    IReadOnlyList<DisplayCardDto> Items,
    string? SeeAllRoute)
{
    /// <summary>
    /// True when the shelf holds more cards than this answer carries. Set only when the caller asked Home for smaller rows
    /// (<c>GET /display/home?limit=N</c>): the rest is read on demand from <c>GET /display/shelves/{key}?offset=N</c>.
    /// Left false on every other answer, so a client that sends no limit still gets its full rows.
    /// </summary>
    public bool HasMore { get; init; }
}

public sealed record DisplayShelfPageDto(
    DisplayShelfDto Shelf,
    string? NextCursor,
    int Offset,
    int Limit,
    bool HasMore);

public sealed record DisplayCardDto(
    Guid Id,
    Guid? WorkId,
    Guid? AssetId,
    Guid? CollectionId,
    string MediaType,
    string GroupingType,
    string Title,
    string? Subtitle,
    IReadOnlyList<string> Facts,
    DisplayArtworkDto Artwork,
    string PreferredShape,
    string Presentation,
    string TileTextMode,
    string PreviewPlacement,
    DisplayProgressDto? Progress,
    IReadOnlyList<DisplayActionDto> Actions,
    DisplayCardFlagsDto Flags,
    DateTimeOffset SortTimestamp)
{
    public DisplaySubjectKind Subject { get; init; }
    public DisplayContinuationState ContinuationState { get; init; }
    public DisplayEpisodeContextDto? EpisodeContext { get; init; }
    public string? Tagline { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = [];
    public IReadOnlyList<DisplayCardBadgeDto> Badges { get; init; } = [];
    public IReadOnlyList<DisplayCardPreviewItemDto> PreviewItems { get; init; } = [];
    public int? PreviewTotalCount { get; init; }
    public DisplayGroupSummaryDto? GroupSummary { get; init; }
    public int SortYear { get; init; }
    public DisplayCardListMetadataDto? ListMetadata { get; init; }

    /// <summary>
    /// True while the item (or, for group cards, any member) still has unsettled identity work.
    /// Tiles use it for the quiet "Still being matched" marker; false once the item settles.
    /// </summary>
    public bool IsSettling { get; init; }

    /// <summary>
    /// The Engine's answer to the New tag (Library activity D14): true for 14 days after a later import added the item, false otherwise.
    /// Null only when a card was built without the rule; tiles then fall back to a short added-recently check.
    /// </summary>
    public bool? IsNew { get; init; }

    /// <summary>
    /// The Wikidata ID of the Universe this title's Series belongs to, set only when that Universe page can open
    /// (the same rule as the detail page's Universe icon). Tiles use it for "Open Universe" in the "..." menu; null draws no row.
    /// </summary>
    public string? UniverseQid { get; init; }

    /// <summary>The content rating a movie or show carries (R, PG-13, TV-MA and so on); null when none is known. Pick up tiles show it instead of a star rating.</summary>
    public string? ContentRating { get; init; }
}

public sealed record DisplayCardListMetadataDto(
    string? Author,
    string? Artist,
    string? Director,
    string? Narrator,
    string? Album,
    string? Series,
    string? Genre,
    string? Duration,
    string? TrackNumber,
    string? Year,
    string? ShowName,
    string? SeasonNumber,
    string? EpisodeNumber)
{
    public int? PlayCount { get; init; }
    public DateTimeOffset? LastPlayedAt { get; init; }
    public Guid? RootWorkId { get; init; }
    public Guid? ArtistPersonId { get; init; }
    public bool IsUpdatingDetails { get; init; }
}

public sealed record DisplayCardBadgeDto(
    string Kind,
    string Label);

public sealed record DisplayCardPreviewItemDto(
    Guid? WorkId,
    Guid? AssetId,
    string Title,
    string ImageUrl,
    string Shape,
    string? Position,
    string? MediaType = null,
    string? WebUrl = null,
    string? Description = null,
    IReadOnlyList<string>? Facts = null);

public sealed record DisplayGroupSummaryDto
{
    public int OwnedCount { get; init; }
    public int? KnownTotalCount { get; init; }
    public int CompletedCount { get; init; }
    public int InProgressCount { get; init; }
    public int? EarliestYear { get; init; }
    public int? LatestYear { get; init; }
    public string? SequenceRange { get; init; }
    public string? RelationshipLabel { get; init; }
    public IReadOnlyList<DisplayGroupMediaCountDto> MediaCounts { get; init; } = [];
}

public sealed record DisplayGroupMediaCountDto(
    string MediaType,
    int Count);

public sealed record DisplayArtworkDto(
    string? CoverUrl,
    string? CoverSmallUrl,
    string? CoverMediumUrl,
    string? CoverLargeUrl,
    string? SquareUrl,
    string? SquareSmallUrl,
    string? SquareMediumUrl,
    string? SquareLargeUrl,
    string? BannerUrl,
    string? BannerSmallUrl,
    string? BannerMediumUrl,
    string? BannerLargeUrl,
    string? BackgroundUrl,
    string? BackgroundSmallUrl,
    string? BackgroundMediumUrl,
    string? BackgroundLargeUrl,
    string? LogoUrl,
    int? CoverWidthPx,
    int? CoverHeightPx,
    int? SquareWidthPx,
    int? SquareHeightPx,
    int? BannerWidthPx,
    int? BannerHeightPx,
    int? BackgroundWidthPx,
    int? BackgroundHeightPx,
    string? AccentColor);

public sealed record DisplayProgressDto(
    double Percent,
    string Label,
    DateTimeOffset? LastAccessed,
    DisplayActionDto? ResumeAction)
{
    public double? PositionSeconds { get; init; }
    public double? DurationSeconds { get; init; }
    public double? RemainingSeconds { get; init; }
}

public sealed record DisplayActionDto(
    string Type,
    string Label,
    Guid? WorkId = null,
    Guid? AssetId = null,
    Guid? CollectionId = null,
    string? WebUrl = null);

public sealed record DisplayCardFlagsDto(
    bool IsPlayable,
    bool IsReadable,
    bool IsCollection,
    bool IsFavorite)
{
    /// <summary>True on a card in the Unmatched filter whose file is kept as it is (Library setup spec D65); false everywhere else.</summary>
    public bool KeptAsIs { get; init; }
}
