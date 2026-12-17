using System.Text.Json.Serialization;
using MediaEngine.Domain.Models;

namespace MediaEngine.Contracts.Collections;

/// <summary>
/// DTO for non-Universe collections displayed in the managed collections surface.
/// Includes management fields (enabled, featured, rules) not present in <see cref="CollectionDto"/>.
/// </summary>
public class ManagedCollectionDto
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("icon_name")]
    public string? IconName { get; init; }

    [JsonPropertyName("cover_artwork_url")]
    public string? CoverArtworkUrl { get; set; }

    [JsonPropertyName("background_artwork_url")]
    public string? BackgroundArtworkUrl { get; set; }

    [JsonPropertyName("banner_artwork_url")]
    public string? BannerArtworkUrl { get; set; }

    [JsonPropertyName("logo_artwork_url")]
    public string? LogoArtworkUrl { get; set; }

    [JsonPropertyName("collection_type")]
    public string CollectionType { get; init; } = "Custom";

    [JsonPropertyName("scope")]
    public string Scope { get; init; } = "library";

    [JsonPropertyName("profile_id")]
    public Guid? ProfileId { get; init; }

    [JsonPropertyName("visibility")]
    public string Visibility { get; init; } = "private";

    [JsonPropertyName("membership_mode")]
    public string MembershipMode { get; init; } = "Manual";

    [JsonPropertyName("primary_area")]
    public string PrimaryArea { get; init; } = "Mixed";

    [JsonPropertyName("owner_kind")]
    public string OwnerKind { get; init; } = "Profile";

    [JsonPropertyName("audience")]
    public string Audience { get; init; } = "Private";

    [JsonPropertyName("selected_profile_ids")]
    public IReadOnlyList<Guid> SelectedProfileIds { get; init; } = [];

    [JsonPropertyName("is_enabled")]
    public bool IsEnabled { get; init; } = true;

    [JsonPropertyName("is_featured")]
    public bool IsFeatured { get; init; }

    [JsonPropertyName("min_items")]
    public int MinItems { get; init; }

    /// <summary>"At most N": the most items any read returns. Null means no limit.</summary>
    [JsonPropertyName("max_items")]
    public int? MaxItems { get; init; }

    /// <summary>Start of the optional seasonal window as MM-dd. Null when the collection is not seasonal.</summary>
    [JsonPropertyName("season_from")]
    public string? SeasonFrom { get; init; }

    /// <summary>End of the optional seasonal window as MM-dd, edge included.</summary>
    [JsonPropertyName("positions"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid[][]? Positions { get; init; }

    [JsonPropertyName("season_to")]
    public string? SeasonTo { get; init; }

    /// <summary>
    /// ISO date (yyyy-MM-dd) the collection is next shown, set only on the editor's list while it is outside its
    /// seasonal window ("Hidden until 1 October"). Null while it is shown. Lanes and the Collections page never list a hidden collection.
    /// </summary>
    [JsonPropertyName("hidden_until")]
    public string? HiddenUntil { get; init; }

    [JsonPropertyName("rule_json")]
    public string? RuleJson { get; init; }

    [JsonPropertyName("resolution")]
    public string Resolution { get; init; } = "query";

    [JsonPropertyName("rule_hash")]
    public string? RuleHash { get; init; }

    [JsonPropertyName("match_mode")]
    public string MatchMode { get; init; } = "all";

    [JsonPropertyName("sort_field")]
    public string? SortField { get; init; }

    [JsonPropertyName("sort_direction")]
    public string SortDirection { get; init; } = "desc";

    [JsonPropertyName("secondary_sort_field")]
    public string? SecondarySortField { get; init; }

    [JsonPropertyName("secondary_sort_direction")]
    public string? SecondarySortDirection { get; init; }

    [JsonPropertyName("refresh_schedule")]
    public string? RefreshSchedule { get; init; }

    [JsonPropertyName("item_count")]
    public int ItemCount { get; set; }

    /// <summary>
    /// Playlists and curated lists only: <c>picture</c> when the person chose their own cover (<see cref="CoverArtworkUrl"/> is set),
    /// <c>mosaic</c> when the cover is the automatic mosaic of the members' covers. Left out of the paired-app Collections catalogue; the paired-app playlist list carries it.
    /// </summary>
    [JsonPropertyName("cover_mode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CoverMode { get; init; }

    /// <summary>Whether the active profile pinned this playlist to the top of its list. Pins are per profile. Left out of the paired-app Collections catalogue; the paired-app playlist list carries it.</summary>
    [JsonPropertyName("is_pinned")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IsPinned { get; init; }

    /// <summary>
    /// The summed length in seconds of the hand-picked songs whose length is stored. Null when no member has a known length
    /// (show the count only); a song with no stored length adds nothing to the total. Left out of the paired-app Collections catalogue; the paired-app playlist list carries it.
    /// </summary>
    [JsonPropertyName("total_duration_seconds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TotalDurationSeconds { get; init; }

    [JsonPropertyName("status")]
    public string Status { get; init; } = "Active";

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }

    [JsonPropertyName("modified_at")]
    public DateTimeOffset? ModifiedAt { get; init; }

    [JsonPropertyName("can_edit")]
    public bool CanEdit { get; init; }

    [JsonPropertyName("can_share")]
    public bool CanShare { get; init; }

}

/// <summary>
/// DTO for the rich Collections hub. This intentionally keeps classification
/// decisions server-side so the UI does not guess system/global/user semantics.
/// </summary>
public sealed record CollectionPresentationChange(string Operation, string? DisplayName = null);

public class CollectionManagementCatalogDto : ManagedCollectionDto
{
    [JsonIgnore] public string PresentationKey { get; set; } = string.Empty;
    [JsonPropertyName("hidden")] public bool Hidden { get; set; }
    [JsonPropertyName("source_name")] public string? SourceName { get; set; }
    [JsonPropertyName("can_manage_visibility")] public bool CanManageVisibility { get; set; }
    [JsonPropertyName("family")]
    public string Family { get; init; } = "User";

    [JsonPropertyName("system_key")]
    public string? SystemKey { get; init; }

    /// <summary>
    /// The user-facing kind of group: <c>show</c>, <c>series</c>, <c>collection</c> (a rollup across
    /// shelves or a rule-built curated group) or <c>list</c> (a hand-picked or system list).
    /// </summary>
    [JsonPropertyName("group_type")]
    public string GroupType { get; init; } = "collection";

    /// <summary>
    /// The Wikidata QID of the Universe this entry is, or null when the entry is not a Universe. Only a well-formed
    /// QID is ever set; paired apps use it to open <c>GET /api/v1/universe/{qid}</c>.
    /// </summary>
    [JsonPropertyName("universe_qid")]
    public string? UniverseQid { get; init; }

    /// <summary>
    /// How the collection fills up: <c>hand_picked</c>, <c>rules</c>, <c>list</c>, <c>pack</c> (made by a pack, inside its set),
    /// <c>set</c> or <c>automatic</c>. See <see cref="CollectionFillKinds"/>.
    /// </summary>
    [JsonPropertyName("fill_kind")]
    public string FillKind { get; init; } = CollectionFillKinds.Automatic;

    /// <summary>The imported list behind a list collection. Null for any other collection, and for a Kids profile (a list's unowned titles are not theirs to see).</summary>
    [JsonPropertyName("list_source")]
    public CollectionCatalogListSourceDto? ListSource { get; init; }

    /// <summary>The set a pack's collection sits in. Null for every other collection.</summary>
    [JsonPropertyName("set_id")]
    public Guid? SetId { get; init; }

    [JsonPropertyName("set_name")]
    public string? SetName { get; init; }

    /// <summary>For a set, how many collections it holds.</summary>
    [JsonPropertyName("child_collection_count")]
    public int ChildCollectionCount { get; init; }

    [JsonPropertyName("primary_lane")]
    public string PrimaryLane { get; init; } = "CrossMedia";

    [JsonPropertyName("is_global")]
    public bool IsGlobal { get; init; }

    [JsonPropertyName("is_system")]
    public bool IsSystem { get; init; }

    [JsonPropertyName("is_cross_media")]
    public bool IsCrossMedia { get; init; }

    [JsonPropertyName("watch_count")]
    public int WatchCount { get; init; }

    [JsonPropertyName("listen_count")]
    public int ListenCount { get; init; }

    [JsonPropertyName("read_count")]
    public int ReadCount { get; init; }

    [JsonPropertyName("other_count")]
    public int OtherCount { get; init; }

    [JsonPropertyName("movie_count")]
    public int MovieCount { get; init; }

    [JsonPropertyName("tv_count")]
    public int TvCount { get; init; }

    [JsonPropertyName("book_count")]
    public int BookCount { get; init; }

    [JsonPropertyName("comic_count")]
    public int ComicCount { get; init; }

    [JsonPropertyName("music_count")]
    public int MusicCount { get; init; }

    [JsonPropertyName("audiobook_count")]
    public int AudiobookCount { get; init; }

    [JsonPropertyName("earliest_year")]
    public int? EarliestYear { get; init; }

    [JsonPropertyName("latest_year")]
    public int? LatestYear { get; init; }

    [JsonPropertyName("can_delete")]
    public bool CanDelete { get; init; }

    [JsonPropertyName("can_rename")]
    public bool CanRename { get; init; }

    [JsonPropertyName("can_toggle_global")]
    public bool CanToggleGlobal { get; init; }

    [JsonPropertyName("artwork_items")]
    public IReadOnlyList<CollectionArtworkItemDto> ArtworkItems { get; init; } = [];

    [JsonPropertyName("artwork_palette")]
    public ArtworkPalette ArtworkPalette { get; init; } = ArtworkPalette.TuvimaDefault();

    [JsonPropertyName("person")]
    public CollectionCatalogPersonDto? Person { get; init; }

}

public sealed class CollectionCatalogPersonDto
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("headshot_url")]
    public string? HeadshotUrl { get; set; }

    [JsonPropertyName("roles")]
    public IReadOnlyList<string> Roles { get; init; } = [];
}

public sealed class CollectionArtworkItemDto
{
    [JsonPropertyName("work_id")]
    public Guid WorkId { get; init; }

    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("media_type")]
    public string MediaType { get; init; } = string.Empty;

    [JsonPropertyName("cover_url")]
    public string? CoverUrl { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("facts")]
    public IReadOnlyList<string> Facts { get; init; } = [];

    [JsonPropertyName("primary_color")]
    public string? PrimaryColor { get; init; }

    [JsonPropertyName("secondary_color")]
    public string? SecondaryColor { get; init; }

    [JsonPropertyName("accent_color")]
    public string? AccentColor { get; init; }

    [JsonPropertyName("artwork_shape")]
    public string ArtworkShape { get; init; } = "square";

    [JsonIgnore]
    public string? LocalImagePath { get; init; }
}

public sealed record CollectionCatalogClassification(
    string Family,
    string CollectionType,
    string? SystemKey,
    bool IsSystem,
    string? PrimaryLaneOverride = null);

public sealed record CollectionMediaCounts(
    int WatchCount,
    int ListenCount,
    int ReadCount,
    int OtherCount,
    int TvCount = 0,
    int MovieCount = 0,
    int BookCount = 0,
    int ComicCount = 0,
    int MusicCount = 0,
    int AudiobookCount = 0,
    int? EarliestYear = null,
    int? LatestYear = null)
{
    public int TotalCount => WatchCount + ListenCount + ReadCount + OtherCount;

    public bool IsCrossMedia =>
        new[] { WatchCount, ListenCount, ReadCount, OtherCount }
            .Count(count => count > 0) != 1;

    public string PrimaryLane
    {
        get
        {
            if (IsCrossMedia)
            {
                return "CrossMedia";
            }

            if (WatchCount > 0)
            {
                return "Watch";
            }

            if (ListenCount > 0)
            {
                return "Listen";
            }

            if (ReadCount > 0)
            {
                return "Read";
            }

            return "CrossMedia";
        }
    }
}
