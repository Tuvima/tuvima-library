namespace MediaEngine.Contracts.Playback;

/// <summary>A lyrics or subtitle track available for a media asset.</summary>
public sealed class TextTrackDto
{
    [global::System.Text.Json.Serialization.JsonPropertyName("id")]
    public Guid Id { get; set; }

    [global::System.Text.Json.Serialization.JsonPropertyName("kind")]
    public string Kind { get; set; } = string.Empty;

    [global::System.Text.Json.Serialization.JsonPropertyName("language")]
    public string Language { get; set; } = "und";

    [global::System.Text.Json.Serialization.JsonPropertyName("provider")]
    public string Provider { get; set; } = string.Empty;

    [global::System.Text.Json.Serialization.JsonPropertyName("confidence")]
    public double Confidence { get; set; }

    [global::System.Text.Json.Serialization.JsonPropertyName("sourceFormat")]
    public string SourceFormat { get; set; } = string.Empty;

    [global::System.Text.Json.Serialization.JsonPropertyName("normalizedFormat")]
    public string NormalizedFormat { get; set; } = string.Empty;

    [global::System.Text.Json.Serialization.JsonPropertyName("timingMode")]
    public string TimingMode { get; set; } = string.Empty;

    [global::System.Text.Json.Serialization.JsonPropertyName("isHearingImpaired")]
    public bool IsHearingImpaired { get; set; }

    [global::System.Text.Json.Serialization.JsonPropertyName("isPreferred")]
    public bool IsPreferred { get; set; }

    [global::System.Text.Json.Serialization.JsonPropertyName("isUserOwned")]
    public bool IsUserOwned { get; set; }

    [global::System.Text.Json.Serialization.JsonPropertyName("isLocallyExported")]
    public bool IsLocallyExported { get; set; }

    [global::System.Text.Json.Serialization.JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;
}

public sealed record PreferredTextTrackResponse
{
    public Guid asset_id { get; init; }
    public Guid track_id { get; init; }
    public bool preferred { get; init; }
}

/// <summary>
/// Response for <c>POST /stream/{assetId}/text-tracks/refresh</c> and for <c>GET /stream/{assetId}/text-tracks/refresh/{operationId}</c>
/// (the progress of that one queued lookup). Property names (including
/// snake_case spelling) retain the original fields and add an explicit, truthful outcome
/// so editor clients can distinguish an update from an empty provider result.
/// </summary>
public sealed record RefreshTextTracksResponse
{
    public Guid? operation_id { get; init; }
    public Guid asset_id { get; init; }
    public string enrichment_type { get; init; } = string.Empty;
    public bool refreshed { get; init; }
    public string status { get; init; } = string.Empty;
    public int before_count { get; init; }
    public int after_count { get; init; }
    public Guid? track_id { get; init; }
    public string message { get; init; } = string.Empty;
}

/// <summary>One result a source offers for an item's lyrics or subtitles, for "Not right? Find another".</summary>
public sealed record TextTrackAlternativeDto
{
    public string provider { get; init; } = string.Empty;
    public string provider_name { get; init; } = string.Empty;
    public string source_id { get; init; } = string.Empty;
    public string language { get; init; } = "und";
    public bool is_timed { get; init; }
    public double confidence { get; init; }
    public double? duration_match_score { get; init; }
    public bool is_hearing_impaired { get; init; }
    public string? release_name { get; init; }
    public string? preview { get; init; }
    public bool is_current { get; init; }

    /// <summary>The source's own name for the song (lyrics), its artist and album.</summary>
    public string? title { get; init; }
    public string? artist { get; init; }
    public string? album { get; init; }

    /// <summary>The length the source gives the result (lyrics), and the length of the item it is for (the song, or the film).</summary>
    public double? length_seconds { get; init; }
    public double? item_length_seconds { get; init; }

    /// <summary>
    /// The real words: up to six lyric lines, or the first three spoken lines of a subtitle file with when each appears.
    /// Empty for a subtitle row that has not been read yet (read it with the preview action).
    /// </summary>
    public IReadOnlyList<TextTrackPreviewLineDto> preview_lines { get; init; } = [];

    /// <summary>Where a subtitle file's last line comes, once it has been read.</summary>
    public double? ends_at_seconds { get; init; }

    /// <summary><c>Fits</c> or <c>Off</c>; null when either length is unknown (a subtitle file that has not been read yet has none).</summary>
    public string? length_check { get; init; }

    /// <summary>Seconds the result is longer (positive) or shorter (negative) than the song, or the file's end against the film's length.</summary>
    public double? length_difference_seconds { get; init; }

    /// <summary>Sampled speech and cue overlap (0–100) at the offered timing, absent if unmeasured.</summary>
    public int? speech_overlap_percent { get; init; }

    /// <summary>Signed correction to this provider copy. Zero confirms timing, null indicates no reliable offset.</summary>
    public int? speech_offset_ms { get; init; }
}

/// <summary>One line of a result's preview. <c>at_seconds</c> is set for subtitles only.</summary>
public sealed record TextTrackPreviewLineDto
{
    public double? at_seconds { get; init; }
    public string text { get; init; } = string.Empty;
}

/// <summary>Response for <c>GET /stream/{assetId}/text-tracks/alternatives/preview</c>: one result read on request.</summary>
public sealed record TextTrackAlternativePreviewResponse
{
    public Guid asset_id { get; init; }

    /// <summary><c>Found</c>, <c>NotFound</c>, <c>Unavailable</c> or a source status such as <c>LimitReached</c>.</summary>
    public string status { get; init; } = string.Empty;
    public TextTrackAlternativeDto? item { get; init; }
}

/// <summary>Response for <c>GET /stream/{assetId}/text-tracks/alternatives</c>. The list is asked of the sources live and is never stored.</summary>
public sealed record TextTrackAlternativesResponse
{
    public Guid asset_id { get; init; }
    public string kind { get; init; } = string.Empty;

    /// <summary>
    /// <c>Found</c>, <c>NoneFound</c>, <c>NoSourceOn</c>, <c>NotAllowed</c>, <c>Blocked</c>, <c>Unavailable</c>, <c>AssetMissing</c> or <c>Unsupported</c>.
    /// For subtitles also <c>IdentityUnverified</c> (the movie or episode cannot be identified for an online search), <c>SourceKeyRequired</c>
    /// (a source is switched on but its key is missing or was refused), <c>LimitReached</c> (a source's allowance or rate limit is used up)
    /// and <c>LanguageUnknown</c> (the language asked for cannot be searched). For a search by typed words also
    /// <c>TextSearchUnsupported</c> (no source that is switched on can be searched by words; <c>message</c> says so).
    /// </summary>
    public string status { get; init; } = string.Empty;
    public string message { get; init; } = string.Empty;
    public IReadOnlyList<TextTrackAlternativeDto> items { get; init; } = [];

    /// <summary>The display name of the source the status is about (for example <c>SubDL</c>), when there is one.</summary>
    public string? source_name { get; init; }

    /// <summary>The language code that was searched, for subtitles.</summary>
    public string? language { get; init; }
}

/// <summary>
/// Response for <c>GET /stream/{assetId}/text-tracks/sources</c>: whether a source is switched on for this item, answered from settings
/// alone without contacting any source.
/// </summary>
public sealed record TextTrackSourcesResponse
{
    public Guid asset_id { get; init; }
    public string kind { get; init; } = string.Empty;

    /// <summary><c>Ready</c>, <c>NoSourceOn</c>, <c>SourceKeyRequired</c>, <c>Blocked</c>, <c>NotAllowed</c>, <c>Unsupported</c> or <c>AssetMissing</c>.</summary>
    public string status { get; init; } = string.Empty;
}

/// <summary>Body of <c>POST /stream/{assetId}/text-tracks/alternatives/choose</c>.</summary>
public sealed record ChooseTextTrackAlternativeRequest
{
    public string kind { get; init; } = string.Empty;
    public string provider { get; init; } = string.Empty;
    public string source_id { get; init; } = string.Empty;

    /// <summary>For subtitles, the language name or code the list was searched in, so the same result is found again.</summary>
    public string? language { get; init; }

    /// <summary>The words the list was searched with (the <c>query</c> of the search), so the same result is found again. Omitted for the item's own search.</summary>
    public string? query { get; init; }
}

/// <summary>Response for choosing a result or marking one wrong.</summary>
public sealed record TextTrackChoiceResponse
{
    public Guid asset_id { get; init; }
    public string status { get; init; } = string.Empty;
    public string message { get; init; } = string.Empty;

    /// <summary>The track now in use, or null when none is.</summary>
    public Guid? track_id { get; init; }
}

/// <summary>One action a switched-on plugin or source offers on the player for an item, to the person asking.</summary>
public sealed record PlayerPluginActionDto
{
    public string plugin_id { get; init; } = string.Empty;
    public string plugin_name { get; init; } = string.Empty;
    public string action_id { get; init; } = string.Empty;

    /// <summary>What it does: <c>find_lyrics</c>, <c>find_subtitles</c> or <c>rescan_skip_markers</c>.</summary>
    public string kind { get; init; } = string.Empty;
    public string label { get; init; } = string.Empty;

    /// <summary><c>player_overflow</c>, <c>player_core</c> or <c>panel</c>.</summary>
    public string slot { get; init; } = string.Empty;
    public int priority { get; init; }

    /// <summary>True when it changes metadata or files, which makes it desktop-only.</summary>
    public bool edits { get; init; }
}
