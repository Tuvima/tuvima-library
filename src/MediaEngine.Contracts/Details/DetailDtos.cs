namespace MediaEngine.Contracts.Details;

public sealed record CharacterAppearance(string Name, IReadOnlyList<AppearanceTitle> AlsoIn);
public sealed record AppearanceTitle(Guid WorkId, string Title);

public sealed class DetailPageViewModel
{
    public string Id { get; init; } = string.Empty;
    public DetailEntityType EntityType { get; init; }
    public DetailPresentationContext PresentationContext { get; init; }
    public bool IsAudiobookShelf { get; init; }
    public DetailEditorTarget? EditorTarget { get; init; }

    public string Title { get; init; } = string.Empty;
    public string? Subtitle { get; init; }
    public string? Tagline { get; init; }
    public string? SecondaryTitleText { get; init; }
    public string? SecondaryTitleTextKind { get; init; }
    public bool SecondaryTitleTextHasMore { get; init; }
    public string? Description { get; init; }
    public DescriptionAttributionViewModel? DescriptionAttribution { get; init; }
    public IReadOnlyList<ExternalSourceLinkViewModel> SourceLinks { get; init; } = [];
    public IReadOnlyList<TitleLinkDto> TitleLinks { get; init; } = [];
    public PersonDetailFacts? PersonDetails { get; init; }
    public DetailFactsViewModel? Facts { get; init; }

    public bool UsesEpisodeArtwork { get; init; }
    public ArtworkSet Artwork { get; init; } = new();
    public HeroBrandViewModel? HeroBrand { get; init; }
    public ProgressViewModel? Progress { get; init; }

    public IReadOnlyList<OwnedFormatViewModel> OwnedFormats { get; init; } = [];
    public MultiFormatState MultiFormatState { get; init; } = MultiFormatState.SingleFormat;
    public SequencePlacementViewModel? SequencePlacement { get; init; }

    /// <summary>
    /// The Universe this item belongs to, set whenever the requesting profile can open that Universe's page, including a
    /// Universe the Library holds a single Series of. Null otherwise, and on every page that is not a single work.
    /// </summary>
    public UniverseLinkViewModel? UniverseLink { get; init; }

    public IReadOnlyList<MetadataPill> Metadata { get; init; } = [];
    public IReadOnlyList<DetailAction> PrimaryActions { get; init; } = [];
    public IReadOnlyList<DetailAction> SecondaryActions { get; init; } = [];
    public MediaEngine.Contracts.Progress.PersonalStatusInfo? PersonalStatus { get; set; }
    public IReadOnlyList<DetailAction> OverflowActions { get; set; } = [];

    public IReadOnlyList<CreditGroupViewModel> ContributorGroups { get; init; } = [];
    public IReadOnlyList<CreditGroupViewModel> FullContributorGroups { get; init; } = [];
    public IReadOnlyList<CharacterAppearance> CharacterAppearances { get; set; } = [];
    public IReadOnlyList<EntityCreditViewModel> PreviewContributors { get; init; } = [];

    public IReadOnlyList<DetailTab> Tabs { get; init; } = [];
    public IReadOnlyList<MediaGroupingViewModel> MediaGroups { get; set; } = [];
    public DetailPrimaryModuleViewModel PrimaryModule { get; init; } = new();
    public MusicAlbumCompanionViewModel? MusicAlbumCompanion { get; init; }

    public LibraryStatus LibraryStatus { get; init; } = LibraryStatus.Unknown;

    /// <summary>
    /// True when this title was moved into its album, season or series with "Add anyway": it has no number and no details borrowed
    /// from any entry, and the page shows it as "Not matched". A later Match clears it.
    /// </summary>
    public bool IsUnmatched { get; set; }

    /// <summary>
    /// The page's own files that have an Unmatched row (the Engine could not match them), for the "..." menu's Unmatched actions. Filled only
    /// for an administrator on a single-item page; empty for everyone else. Not the same as <see cref="IsUnmatched"/>, which is about placement.
    /// </summary>
    public IReadOnlyList<DetailUnmatchedAssetViewModel> UnmatchedAssets { get; set; } = [];

    /// <summary>
    /// The Extras of this title (Extras spec): guidebooks, picture folders and clips found beside it. Empty on every page that is not a title
    /// and when there are none, in which case the page shows no Extras section. Only a title the viewer may see carries them.
    /// </summary>
    public IReadOnlyList<DetailExtraCardViewModel> Extras { get; set; } = [];

    /// <summary>
    /// How many Extras cards one group shows before "See all" (<c>cards_per_group</c> in <c>config/editor.json</c>, universal editor v5 D34), so the
    /// Dashboard holds no number. 0 when the page has no Extras.
    /// </summary>
    public int ExtrasCardsPerGroup { get; set; }

    /// <summary>
    /// The "Your copy" row (details-page-bottom spec D4): the chips and File details panel for this title's own files, or the summary of a show's,
    /// season's or album's files. Null when the page has no file to describe (a person, a Series, a Universe, a collection), when the viewer may not
    /// see file facts (a Kids profile, anything in the Vault), and when the title has no file on disk. Set by the Engine after the page is composed.
    /// </summary>
    public DetailYourCopyViewModel? YourCopy { get; set; }

    /// <summary>
    /// What a curated collection's page adds to the standard one (Collections and lists spec 4g): how it fills up, the set it is, and
    /// for an imported list the "You own X of Y" counts and the titles it holds that the library does not. Null on every other page.
    /// </summary>
    public DetailCollectionInfoViewModel? CollectionInfo { get; init; }
}

/// <summary>A curated collection's source on its own page.</summary>
public sealed class DetailCollectionInfoViewModel
{
    /// <summary>See <c>CollectionFillKinds</c>: hand_picked, rules, list, pack, set or automatic.</summary>
    public string FillKind { get; init; } = "automatic";

    /// <summary>True for a set, the parent a pack makes: its page lists the collections it holds.</summary>
    public bool IsSet { get; init; }

    /// <summary>The imported list behind the collection. Null for any other collection, and for a Kids profile.</summary>
    public DetailCollectionListViewModel? List { get; init; }
}

/// <summary>An imported list on its collection's page: where it came from, the owned count, and the titles that are not in the library.</summary>
public sealed class DetailCollectionListViewModel
{
    public string SourceKind { get; init; } = "csv";

    /// <summary>The source in words, for example "Letterboxd export".</summary>
    public string SourceLabel { get; init; } = string.Empty;

    public DateTimeOffset? LastRefreshedAt { get; init; }
    public int EntryCount { get; init; }
    public int OwnedCount { get; init; }

    /// <summary>Entries the list could not match to a title the library may or may not own (the "Couldn't match" count).</summary>
    public int UnmatchedCount { get; init; }

    /// <summary>The "Not in your library" section: every entry that matched nothing and was not ignored, in list order.</summary>
    public IReadOnlyList<DetailMissingTitleViewModel> Missing { get; init; } = [];
}

/// <summary>One title of a list that the library does not hold. The action slot beside it is filled by an integration later; nothing acts on it today.</summary>
public sealed class DetailMissingTitleViewModel
{
    public int Position { get; init; }
    public string Title { get; init; } = string.Empty;
    public int? Year { get; init; }
    public string? Creator { get; init; }
}

/// <summary>One of a page's files that is Unmatched: its asset id (the id the Unmatched item routes take) and whether it is kept as it is.</summary>
public sealed class DetailUnmatchedAssetViewModel
{
    public Guid AssetId { get; init; }
    public bool KeptAsIs { get; init; }
}

/// <summary>
/// A link from an item page to the Universe page (the Universe icon): the Universe's Wikidata QID and its name, plus the
/// two counts its hover card shows (Series and Works the profile can see).
/// </summary>
public sealed class UniverseLinkViewModel
{
    public string Qid { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public int SeriesCount { get; init; }
    public int WorkCount { get; init; }
}

public sealed class MusicAlbumCompanionViewModel
{
    public string? PrimaryArtistId { get; init; }
    public string? PrimaryArtistName { get; init; }
    public string? PrimaryArtistRoute { get; init; }
    public IReadOnlyList<MusicAlbumPreviewViewModel> MoreByAlbums { get; init; } = [];
}

public sealed class MusicAlbumPreviewViewModel
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? Year { get; init; }
    public string? ArtworkUrl { get; init; }
    public string Route { get; init; } = string.Empty;
}

public sealed class DetailEditorTarget
{
    public string EntityId { get; init; } = string.Empty;
    public string EntityKind { get; init; } = "Work";
    public string ContainerMode { get; init; } = "Canonical";
    public string? InitialTab { get; init; }
    public string? InitialScope { get; init; }
}

public sealed class DescriptionAttributionViewModel
{
    public string SourceName { get; init; } = string.Empty;
    public string? SourceTitle { get; init; }
    public string? SourceUrl { get; init; }
    public string LicenseName { get; init; } = string.Empty;
    public string? LicenseUrl { get; init; }
    public DateTimeOffset? RetrievedAt { get; init; }
    public bool IsModifiedOrSummarized { get; init; }
    public string Notice { get; init; } = string.Empty;
}

public sealed record TitleLinkDto(string Kind, string Url, string Label, string? Language, string Source);

public sealed class ExternalSourceLinkViewModel
{
    public string Key { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public string SourceName { get; init; } = string.Empty;
    public string? Tooltip { get; init; }
}

/// <summary>
/// What Local AI features worked out about an item: vibes, themes, moods, a short summary and content warnings. Always shown
/// marked as AI, and empty (so absent) when the AI plugins are off or have nothing for the item.
/// </summary>
public sealed class DetailAiResultsViewModel
{
    public IReadOnlyList<string> Vibes { get; init; } = [];
    public IReadOnlyList<string> Themes { get; init; } = [];
    public IReadOnlyList<string> Moods { get; init; } = [];
    public IReadOnlyList<string> ContentWarnings { get; init; } = [];
    public string? Summary { get; init; }

    public bool IsEmpty => Vibes.Count == 0 && Themes.Count == 0 && Moods.Count == 0 && ContentWarnings.Count == 0 && string.IsNullOrWhiteSpace(Summary);
}

public sealed class DetailFactsViewModel
{
    /// <summary>AI-made suggestions for this item, or null when there are none.</summary>
    public DetailAiResultsViewModel? AiResults { get; init; }

    public string? MediaKind { get; init; }
    public string? Year { get; init; }
    public string? ReleaseDate { get; init; }
    public string? Rating { get; init; }
    public string? ContentRating { get; init; }
    public string? Runtime { get; init; }
    public string? Duration { get; init; }
    public string? Language { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = [];
    public IReadOnlyDictionary<string, string> Identifiers { get; init; } = new Dictionary<string, string>();

    public IReadOnlyList<string> Authors { get; init; } = [];
    public IReadOnlyList<string> Artists { get; init; } = [];
    public IReadOnlyList<string> AlbumArtists { get; init; } = [];
    public IReadOnlyList<string> Actors { get; init; } = [];
    public IReadOnlyList<string> Directors { get; init; } = [];
    public IReadOnlyList<string> Writers { get; init; } = [];
    public IReadOnlyList<string> Composers { get; init; } = [];
    public IReadOnlyList<string> Narrators { get; init; } = [];
    public IReadOnlyList<string> Illustrators { get; init; } = [];
    public IReadOnlyList<string> Producers { get; init; } = [];

    public string? ShowName { get; init; }
    public string? SeasonNumber { get; init; }
    public string? EpisodeNumber { get; init; }
    public string? EpisodeTitle { get; init; }
    /// <summary>Where an episode's picture comes from: "TheTVDB", or "Stand-in from show image" with the next check date while TheTVDB has none.</summary>
    public string? EpisodePicture { get; init; }
    public string? Network { get; init; }
    public string? SeasonCount { get; init; }
    public string? EpisodeCount { get; init; }

    public string? Album { get; init; }
    public string? AlbumArtist { get; init; }
    public string? TrackNumber { get; init; }
    public string? TrackCount { get; init; }
    public string? DiscNumber { get; init; }
    public string? DiscCount { get; init; }
    public string? Isrc { get; init; }
    public string? Label { get; init; }
    public bool? IsExplicit { get; init; }

    public string? Series { get; init; }
    public string? SeriesPosition { get; init; }
    public string? IssueNumber { get; init; }
    public string? IssueTitle { get; init; }
    public string? Publisher { get; init; }
    public string? PageCount { get; init; }
}

public enum DetailEntityType
{
    Work,
    Movie,
    MovieSeries,
    TvShow,
    TvSeason,
    TvEpisode,
    Book,
    BookSeries,
    Audiobook,
    ComicIssue,
    ComicSeries,
    MusicAlbum,
    Person,
    Universe,
    Collection
}

public enum DetailPresentationContext
{
    Default,
    Listen,
    Watch,
    Read,
    Comics,
    Search,
    Universe
}

/// <summary>Fractions of the uncropped backdrop. Zero dimensions indicate a completed negative check.</summary>
public sealed record HeroTitleRegion(double X, double Y, double Width, double Height);

public sealed class ArtworkSet
{
    [global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HeroTitleRegion? EmbeddedTitle { get; set; }
    public string? BackdropUrl { get; init; }
    public string? BannerUrl { get; init; }
    public string? PosterUrl { get; init; }
    public string? CoverUrl { get; init; }
    public string? LogoUrl { get; init; }
    public string? PortraitUrl { get; init; }
    public IReadOnlyList<string> RelatedArtworkUrls { get; init; } = [];

    public IReadOnlyList<string> DominantColors { get; init; } = [];
    public string? PrimaryColor { get; init; }
    public string? SecondaryColor { get; init; }
    public string? AccentColor { get; init; }
    public string? BackdropLeftTopColor { get; init; }
    public string? BackdropLeftMiddleColor { get; init; }
    public string? BackdropLeftBottomColor { get; init; }

    public HeroArtworkViewModel HeroArtwork { get; init; } = new();
    public ArtworkPresentationMode PresentationMode { get; init; } = ArtworkPresentationMode.GeneratedIdentity;
    public ArtworkSource Source { get; init; } = ArtworkSource.Generated;
}

public sealed class HeroArtworkViewModel
{
    public string? Url { get; init; }
    public string? SmallUrl { get; init; }
    public string? MediumUrl { get; init; }
    public string? LargeUrl { get; init; }
    public HeroArtworkMode Mode { get; init; } = HeroArtworkMode.Placeholder;
    public bool HasImage { get; init; }
    public double? AspectRatio { get; init; }
    public string? BackgroundPosition { get; init; }
    public string? MobilePosition { get; init; }
}

public enum HeroArtworkMode
{
    BackdropWithLogo = 0,
    BackdropWithRenderedTitle = 1,
    ArtworkFallback = 2,
    Placeholder = 3
}

public sealed class HeroBrandViewModel
{
    public string? Label { get; init; }
    public string? ImageUrl { get; init; }
}

public enum ArtworkPresentationMode
{
    CinematicBackdrop,
    ColorGradientFromArtwork,
    PortraitEcho,
    CollageGradient,
    GeneratedIdentity,
    PairedEditionGradient
}

public enum ArtworkSource
{
    Unknown,
    User,
    Provider,
    Generated
}

public sealed class MetadataPill
{
    public string Label { get; init; } = string.Empty;
    public string? Icon { get; init; }
    public string? Kind { get; init; }
    public string? Route { get; init; }
    public string? Tooltip { get; init; }
}

public sealed class DetailAction
{
    public string Key { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string? Subtitle { get; init; }
    public string? Icon { get; init; }
    public string? Route { get; init; }
    public string? Tooltip { get; init; }
    public bool IsPrimary { get; init; }
    public bool IsDestructive { get; init; }
    public bool IsAdminOnly { get; init; }
    public bool IsDisabled { get; init; }
    public bool IsSelected { get; set; }
    public string? DisplayStyle { get; init; }
    public IReadOnlyList<DetailAction> Children { get; init; } = [];
}

public sealed class DetailTab
{
    public string Key { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
}

public sealed class DetailPrimaryModuleViewModel
{
    public DetailPrimaryModuleKind Kind { get; init; } = DetailPrimaryModuleKind.None;
    public string Title { get; init; } = string.Empty;
    public IReadOnlyList<string> GroupKeys { get; init; } = [];
    public bool SupportsLaneFilter { get; init; }
    public bool SupportsRoleFilter { get; init; }
}

public enum DetailPrimaryModuleKind
{
    None,
    Sequence,
    Tracks,
    Chapters,
    Episodes,
    Works,
    CollectionItems
}

public sealed class PersonDetailFacts
{
    public string? WikidataQid { get; init; }
    public string? WikidataUrl { get; init; }
    public string? Biography { get; init; }
    public string? Occupation { get; init; }
    public IReadOnlyList<string> Roles { get; init; } = [];
    public string? DateOfBirth { get; init; }
    public string? DateOfDeath { get; init; }
    public string? PlaceOfBirth { get; init; }
    public string? PlaceOfDeath { get; init; }
    public string? Nationality { get; init; }
    public bool IsPseudonym { get; init; }
    public bool IsGroup { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? EnrichedAt { get; init; }
    public IReadOnlyList<PersonExternalLink> ExternalLinks { get; init; } = [];
    public IReadOnlyList<PersonRelatedLink> Aliases { get; init; } = [];
    public IReadOnlyList<PersonRelatedLink> GroupMembers { get; init; } = [];
    public IReadOnlyList<PersonRelatedLink> MemberOfGroups { get; init; } = [];
}

public sealed class PersonExternalLink
{
    public string Key { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public string? IconLabel { get; init; }
}

public sealed class PersonRelatedLink
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Subtitle { get; init; }
    public string? ImageUrl { get; init; }
    public string? Route { get; init; }
}

public sealed class SequencePlacementViewModel
{
    public string ContainerId { get; init; } = string.Empty;
    public string? SourceContainerId { get; init; }
    public string ContainerTitle { get; init; } = string.Empty;
    public string? ContainerDescription { get; init; }
    public string? ContainerWikipediaUrl { get; init; }
    public string SelectedContainerId { get; init; } = string.Empty;
    public bool CanChooseContainer { get; init; }
    public bool CanSetDefaultContainer { get; init; }
    public IReadOnlyList<SequenceContainerOptionViewModel> AvailableContainers { get; init; } = [];
    public string? UniverseId { get; init; }
    public string? UniverseTitle { get; init; }
    public string ContainerLabel { get; init; } = "Series";
    public string ItemLabel { get; init; } = "Item";
    public string ItemPluralLabel { get; init; } = "Items";
    public string? GroupLabel { get; init; }
    public string? CurrentGroupKey { get; init; }
    public int? PositionNumber { get; set; }
    public double? PositionSort { get; set; }
    public int? TotalKnownItems { get; init; }
    /// <summary>
    /// How many titles of the Series the person owns, counted by the Engine from every owned member (novellas and short stories
    /// included), when that is wider than the numbered placement below (issue 1191). Null leaves the count to the placement's own items.
    /// </summary>
    public int? OwnedCount { get; set; }
    public bool HasAuthoritativeTotal { get; init; }
    public string? PositionLabel { get; set; }
    public string? PositionText { get; set; }
    public string? PositionSummary { get; set; }
    public SequenceOrderingType OrderingType { get; init; } = SequenceOrderingType.LibraryOrder;
    public SequenceItemViewModel? PreviousItem { get; init; }
    public SequenceItemViewModel CurrentItem { get; init; } = new();
    public SequenceItemViewModel? NextItem { get; init; }
    public IReadOnlyList<SequenceItemViewModel> OrderedItems { get; set; } = [];
    /// <summary>
    /// Supplementary, collected-content and broader-context members of the same Series ("Also in this world"), in
    /// Series order. They are never numbered with, or counted in, the Series run in <see cref="OrderedItems"/>.
    /// </summary>
    public IReadOnlyList<SequenceItemViewModel> AlsoInThisWorld { get; init; } = [];
    public IReadOnlyList<SequenceGroupViewModel> Groups { get; set; } = [];
    /// <summary>The show's landscape backdrop, used to draw stand-ins for episodes TheTVDB has no picture for; null when the show has none.</summary>
    public string? StandInBackdropUrl { get; set; }
}

public sealed class SequenceContainerOptionViewModel
{
    public string ContainerId { get; init; } = string.Empty;
    public string? SourceContainerId { get; init; }
    public string ContainerTitle { get; init; } = string.Empty;
    public bool IsSelected { get; init; }
    public bool IsDefault { get; init; }
    public string? MediaScope { get; init; }
    public IReadOnlyList<string> EquivalentContainerIds { get; init; } = [];
}

public sealed class SetDefaultSequenceRequest
{
    public string ContainerId { get; init; } = string.Empty;
    public string? ContainerTitle { get; init; }
}

public enum SequenceOrderingType
{
    PublicationOrder,
    ReleaseOrder,
    StoryOrder,
    LibraryOrder,
    IssueNumber,
    EpisodeNumber,
    VolumeNumber
}

public sealed class SequenceGroupViewModel
{
    public IReadOnlyList<TitleLinkDto> TitleLinks { get; set; } = [];
    public int OwnedCount { get; set; }
    public int CompletedCount { get; init; }
    public string Key { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? EntityId { get; init; }
    public string? ArtworkSmallUrl { get; init; }
    public string? ArtworkUrl { get; init; }
    public string? BackgroundArtworkUrl { get; init; }
    public int? TotalKnownItems { get; init; }
    public bool HasAuthoritativeTotal { get; init; }
    /// <summary>
    /// How many items the group holds in total. <see cref="Items"/> can be only a window of them: when this is larger
    /// than <c>Items.Count</c> (or <c>Items</c> is empty), fetch the rest through the detail endpoint's sequence window.
    /// 0 means the group did not report a count and <c>Items</c> is complete.
    /// </summary>
    public int ItemCount { get; set; }
    /// <summary>
    /// How many physical files hold this group's owned episodes (a file named S01E19-20 is one file for two episodes). 0 means the group did not
    /// report it and every owned episode is its own file; compare with <see cref="OwnedCount"/> (episodes) to show "20 episodes, 19 files".
    /// </summary>
    public int FileCount { get; init; }
    /// <summary>Position of <c>Items[0]</c> within the group's full ordering (0 when <c>Items</c> starts at the beginning).</summary>
    public int ItemOffset { get; init; }
    public IReadOnlyList<SequenceItemViewModel> Items { get; set; } = [];
}

/// <summary>Another episode that lives in the same physical file as a sequence item.</summary>
public sealed class SequenceCoverageLinkViewModel
{
    public string Id { get; init; } = string.Empty;
    public string? PositionLabel { get; init; }
    public string? Title { get; init; }
    public string? Route { get; init; }
}

public sealed class SequenceItemViewModel
{
    /// <summary>
    /// How many episodes this one entry stands for: 2 for "E19-20: Title A + Title B" (one file covering two episodes), otherwise 1.
    /// An entry that stands for several episodes carries no "Same file" chip; its <see cref="CoveredWith"/> lists the other episodes it covers.
    /// </summary>
    public int EpisodeCount { get; init; } = 1;
    public IReadOnlyList<SequenceCoverageLinkViewModel> CoveredWith { get; init; } = [];
    public string? EpisodeStillUrl { get; init; }
    public int? EpisodeStillWidthPx { get; init; }
    public int? EpisodeStillHeightPx { get; init; }
    /// <summary>True when TheTVDB has no picture for this episode, so the screen draws a marked stand-in from the show's own artwork.</summary>
    public bool PictureIsStandIn { get; init; }
    /// <summary>The date (yyyy-MM-dd) Library checks TheTVDB again for the real picture; set only with <see cref="PictureIsStandIn"/>.</summary>
    public string? StandInRetryAfter { get; init; }
    public MediaEngine.Contracts.Display.DisplayEpisodeContextDto? EpisodeContext { get; init; }
    public double? ProgressPercent { get; init; }
    public double? PositionSeconds { get; init; }
    public double? DurationSeconds { get; init; }
    public double? RemainingSeconds { get; init; }
    public string? ProgressLabel { get; init; }
    public string Id { get; init; } = string.Empty;
    public DetailEntityType EntityType { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? ArtworkUrl { get; init; }
    public string? Route { get; init; }
    public string? Description { get; init; }
    public string? Duration { get; init; }
    public string? PublicationDate { get; init; }
    public int? PositionNumber { get; set; }
    public double? PositionSort { get; set; }
    public string? PositionLabel { get; set; }
    public string? PositionText { get; set; }
    public string? GroupKey { get; init; }
    public string? GroupTitle { get; init; }
    public string MembershipScope { get; init; } = "MainSequence";
    public bool IsCurrent { get; init; }
    public bool IsOwned { get; init; }
    public LibraryProgressState ProgressState { get; init; } = LibraryProgressState.Unknown;

    /// <summary>True for a title added to this Series or season anyway: no number, shown as "Not matched" (Details overlay D13).</summary>
    public bool IsUnmatched { get; set; }
}

public sealed class OwnedFormatViewModel
{
    public string Id { get; init; } = string.Empty;
    public MediaFormatType FormatType { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string? CoverUrl { get; init; }
    public string? EditionTitle { get; init; }
    public string? Publisher { get; init; }
    public string? ReleaseDate { get; init; }
    public string? PrimaryContributor { get; init; }
    public string? FileFormat { get; init; }
    public string? Runtime { get; init; }
    public int? PageCount { get; init; }
    public int? ChapterCount { get; init; }
    public ProgressViewModel? Progress { get; init; }
    public IReadOnlyList<DetailAction> Actions { get; init; } = [];
}

public enum MediaFormatType
{
    Ebook,
    Audiobook,
    Paperback,
    Hardcover,
    ComicIssue,
    ComicVolume,
    Movie,
    TvSeries,
    MusicAlbum
}

public enum MultiFormatState
{
    SingleFormat,
    MultipleFormatsSeparateProgress
}

public sealed class ProgressViewModel
{
    public double Percent { get; init; }
    public DetailProgressKind Kind { get; init; }
    public string? Label { get; init; }
    public string? ContextLabel { get; init; }
    public string? PercentLabel { get; init; }
    public string? RemainingLabel { get; init; }
    public string? SecondaryLabel { get; init; }
}

public enum DetailProgressKind
{
    Unknown,
    Reading,
    Listening,
    Watching,
}

public sealed class EntityCreditViewModel
{
    public bool IsUpdatingDetails { get; set; }
    [global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? EpisodeCoverage { get; init; }
    public IReadOnlyList<int> Seasons { get; init; } = [];
    public string EntityId { get; init; } = string.Empty;
    public RelatedEntityType EntityType { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string? ImageUrl { get; init; }
    public string? FallbackInitials { get; init; }
    public string PrimaryRole { get; init; } = string.Empty;
    public string? SecondaryRole { get; init; }
    public string? CharacterName { get; init; }
    public string? CharacterEntityId { get; init; }
    public string? CharacterImageUrl { get; init; }
    public int SortOrder { get; init; }
    public bool IsPrimary { get; init; }
    public bool IsCanonical { get; init; }
    public string? SourceName { get; init; }
    public string? SourceId { get; init; }
}

public enum RelatedEntityType
{
    Person,
    Organization,
    Group,
    Publisher,
    Label,
    Universe,
    Series
}

public sealed class CreditGroupViewModel
{
    public string Title { get; init; } = string.Empty;
    public CreditGroupType GroupType { get; init; }
    public IReadOnlyList<EntityCreditViewModel> Credits { get; init; } = [];
    public int DisplayPriority { get; init; }
    public bool IsInitiallyExpanded { get; init; } = true;
    public int InitialVisibleCount { get; init; } = 8;
}

public enum CreditGroupType
{
    Cast,
    Directors,
    Writers,
    Producers,
    Authors,
    Narrators,
    Translators,
    Editors,
    Illustrators,
    CreativeTeam,
    MusicCredits,
    RelatedPeople,
    Collaborators,
    Organizations,
    Publishers,
    Labels,
    PrimaryArtists,
    FeaturedArtists,
    BandMembers,
    RelatedArtists
}

public sealed class MediaGroupingViewModel
{
    public string Key { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public IReadOnlyList<MediaGroupingItemViewModel> Items { get; set; } = [];
    public int OwnedCount { get; set; }
    public int TotalCount { get; set; }
    public int MissingCount { get; init; }
    public double CompletionPercent { get; set; }
    public bool InitiallyCollapsed { get; init; }
}

public sealed class MediaGroupingItemViewModel
{
    [global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? CollectionPosition { get; init; }
    [global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SeriesNumber { get; init; }
    public string Id { get; init; } = string.Empty;
    public DetailEntityType EntityType { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Subtitle { get; init; }
    public string? Description { get; init; }
    public string? ArtworkUrl { get; init; }
    public string? TrackNumber { get; set; }
    public string? Duration { get; init; }
    public double? DurationSeconds { get; init; }
    public string? Artist { get; init; }
    public string? AssetId { get; init; }
    public int? ChapterIndex { get; init; }
    public double? StartSeconds { get; init; }
    public double? EndSeconds { get; init; }
    public double? ResumePositionSeconds { get; init; }
    public bool IsExplicit { get; init; }
    public string? Quality { get; init; }
    public double? ProgressPercent { get; init; }
    public string? Lane { get; init; }

    /// <summary>Release year when known; lets a person's works be sorted newest or oldest first.</summary>
    public string? Year { get; init; }
    public IReadOnlyList<string> Roles { get; init; } = [];
    public IReadOnlyList<MetadataPill> Metadata { get; init; } = [];
    public IReadOnlyList<DetailAction> Actions { get; init; } = [];
    public bool IsOwned { get; init; } = true;
    public bool IsFavorite { get; init; }
    public LibraryProgressState ProgressState { get; init; } = LibraryProgressState.Unknown;

    /// <summary>True for a track, episode or audiobook part added anyway: no number, shown as "Not matched" (Details overlay D13).</summary>
    public bool IsUnmatched { get; set; }
}

public enum CanonicalIdentityStatus
{
    Unknown,
    LocalOnly,
    ProviderMatched,
    WikidataLinked,
    NeedsReview
}

public enum LibraryStatus
{
    Unknown,
    Owned,
    PartiallyOwned,
    Unowned,
    InProgress,
    Completed
}

public enum LibraryProgressState
{
    Unknown,
    Unstarted,
    InProgress,
    Completed,
    Missing,
    Unowned
}
