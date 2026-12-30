using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.Playback;

public sealed record PlaybackManifestDto
{
    public Guid AssetId { get; init; }

    /// <summary>
    /// True when the file is in a Vault library. A player shows a generic title ("Video") for it in the browser tab, history and the
    /// device's media controls, and keeps Vault mode awake while it plays. False (the default) for every ordinary file.
    /// </summary>
    public bool IsVault { get; init; }
    public string Client { get; init; } = "web";
    public string MediaType { get; init; } = "Unknown";
    public string SourceExtension { get; init; } = string.Empty;
    public string RecommendedDelivery { get; init; } = PlaybackDeliveryModes.DirectStream;
    public bool DirectPlaySupported { get; init; }
    public string? DirectStreamUrl { get; init; }
    public string? HlsUrl { get; init; }
    public string? HlsStatus { get; init; }
    public double? DurationSeconds { get; init; }
    /// <summary>The second of the film a converted stream starts at (a whole number of segments), or null when it starts at the beginning. Times inside that stream are this much earlier than the film's.</summary>
    public double? StreamStartSeconds { get; init; }
    public DateTimeOffset? HlsExpiresAt { get; init; }
    public PlaybackProfileDto Profile { get; init; } = new();
    public IReadOnlyList<PlaybackTrackDto> AudioTracks { get; init; } = [];
    public IReadOnlyList<PlaybackSubtitleTrackDto> SubtitleTracks { get; init; } = [];
    /// <summary>True while the Engine is still reading text subtitles out of the video file. They are listed in <see cref="SubtitleTracks"/> only once they can be shown, so a player asks for the manifest again until this is false.</summary>
    public bool SubtitlesPreparing { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SubtitleIssue { get; init; }
    public IReadOnlyList<PlaybackChapterDto> Chapters { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TrackGainDb { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? AlbumGainDb { get; init; }
    public IReadOnlyList<OfflineVariantDto> OfflineVariants { get; init; } = [];
    public PlaybackResumeDto? Resume { get; init; }
    public IReadOnlyList<PlaybackSegmentDto> Segments { get; init; } = [];
    public PlaybackTechnicalInfoDto Technical { get; init; } = new();
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public string? ConversionReason { get; init; }
    public int? SourceBitrateKbps { get; init; }
    public PlaybackConnectionContextDto Connection { get; init; } = new();

    /// <summary>
    /// Where the Engine serves the scrub-preview index (<see cref="ScrubPreviewIndexDto"/>) for this file, or null when it has no
    /// previews (audio, previews switched off, or not made yet). The sprite sheets it names are served beside it.
    /// </summary>
    public string? ScrubPreviewIndexUrl { get; init; }

    /// <summary>
    /// How the Engine chose to play this title (playback-path spec D1, D7, D8): the rung of the ladder, the plain reason, the encoder
    /// and where it runs, and the line a player shows while it waits. Null for books, comics and files with no picture.
    /// </summary>
    public PlaybackPathDto? PlaybackPath { get; init; }
}

/// <summary>The four ways a title can start, lightest first (playback-path spec).</summary>
public static class PlaybackRungs
{
    public const string Direct = "direct";
    public const string Repackage = "repackage";
    public const string ConvertSound = "convert-sound";
    public const string EncodePicture = "encode-picture";
}

/// <summary>Where a picture encode runs.</summary>
public static class PlaybackEncodePlaces
{
    public const string None = "none";
    public const string GraphicsCard = "graphics-card";
    public const string Processor = "processor";
}

/// <summary>The phases a prepared stream goes through, as a player shows them while it waits.</summary>
public static class PlaybackPathPhases
{
    public const string Ready = "ready";
    public const string WaitingForSlot = "waiting-for-slot";
    public const string Working = "working";
    public const string Failed = "failed";
}

/// <summary>What the Engine chose for one start and why. The same words feed the player's waiting state and Playing now.</summary>
public sealed record PlaybackPathDto
{
    /// <summary>One of <see cref="PlaybackRungs"/>.</summary>
    public string Rung { get; init; } = PlaybackRungs.Direct;

    /// <summary>The plain-English reason, for example "MKV is not a browser container; video copied, audio copied".</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>The FFmpeg encoder in use ("h264_nvenc", "libx264"), or "copy" when nothing is re-encoded.</summary>
    public string Encoder { get; init; } = "copy";

    /// <summary>One of <see cref="PlaybackEncodePlaces"/>.</summary>
    public string RanOn { get; init; } = PlaybackEncodePlaces.None;

    /// <summary>Why the graphics card was not used when it was expected to be, or null.</summary>
    public string? FallbackReason { get; init; }

    /// <summary>The line a player shows while waiting (never only "Preparing video…"); empty for direct play.</summary>
    public string WaitingLabel { get; init; } = string.Empty;

    /// <summary>One of <see cref="PlaybackPathPhases"/>.</summary>
    public string Phase { get; init; } = PlaybackPathPhases.Ready;

    /// <summary>How much of the title is ready, 0 to 100, once known; null before the first segment.</summary>
    public int? PercentPrepared { get; init; }

    /// <summary>The Engine's own error text for "Show details" when <see cref="Phase"/> is failed.</summary>
    public string? FailureDetail { get; init; }

    /// <summary>True when the picture is HDR and this start converts its colours to SDR because the screen cannot show it (hdr-and-surround spec D2).</summary>
    public bool ToneMapped { get; init; }

    /// <summary>Where the colour conversion runs: one of <see cref="PlaybackEncodePlaces"/>; <see cref="PlaybackEncodePlaces.None"/> when the colours are not converted.</summary>
    public string ToneMapRanOn { get; init; } = PlaybackEncodePlaces.None;

    /// <summary>The warning shown when the colour conversion runs on the processor (slower, heavier), or null.</summary>
    public string? ToneMapWarning { get; init; }
}

public sealed record PlaybackTechnicalInfoDto
{
    public string? Container { get; init; }
    public string? VideoCodec { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public double? FrameRate { get; init; }
    public string? AudioCodec { get; init; }
    public int? AudioBitrateKbps { get; init; }
    public int? SampleRateHz { get; init; }
    public int? BitDepth { get; init; }
    public int? Channels { get; init; }

    /// <summary>The file's name with its extension, never any folder (Playback information, video-player follow-ups D13).</summary>
    public string? FileName { get; init; }

    public long? FileSizeBytes { get; init; }

    /// <summary>"SDR", "HDR10", "HDR10+", "HLG" or "Dolby Vision"; null when the file's picture range is not known.</summary>
    public string? ColorFormat { get; init; }

    /// <summary>The sound format's own name when it has one ("Dolby Atmos", "DTS:X", "DTS-HD Master Audio", "Dolby TrueHD", "Dolby Digital Plus"); null otherwise.</summary>
    public string? AudioFormat { get; init; }

    /// <summary>The sound's channel layout as a number group ("2.0", "5.1", "7.1", "7.1.4"); null when the file does not say.</summary>
    public string? ChannelLayout { get; init; }

    /// <summary>The video stream's profile as ffprobe names it (for example "Main 10" or "High"); null when not known.</summary>
    public string? VideoProfile { get; init; }

    public string? QualityLabel => Height switch
    {
        >= 2160 => "4K",
        >= 1440 => "1440p",
        >= 1080 => "1080p",
        >= 720 => "720p",
        >= 480 => "480p",
        > 0 => $"{Height}p",
        _ => null,
    };
}

public sealed record PlaybackProfileDto
{
    public string Key { get; init; } = "web";
    public string DisplayName { get; init; } = "Web";
    public string PreferredDelivery { get; init; } = PlaybackDeliveryModes.DirectStream;
    public IReadOnlyList<string> SupportedContainers { get; init; } = [];
    public IReadOnlyList<string> SupportedVideoCodecs { get; init; } = [];
    public IReadOnlyList<string> SupportedAudioCodecs { get; init; } = [];
    public IReadOnlyList<string> SupportedSubtitleFormats { get; init; } = [];
    public int? MaxHeight { get; init; }
    public int? MaxBitrateKbps { get; init; }
    public bool SupportsPlaybackSpeed { get; init; }
    public bool SupportsAlternateAudio { get; init; }
    public bool SupportsSubtitles { get; init; }
    public bool SupportsOfflineDownloads { get; init; }
}

public sealed record PlaybackTrackDto
{
    public int Index { get; init; }
    public string Kind { get; init; } = "audio";
    public string? Language { get; init; }
    public string? Codec { get; init; }
    public string? DisplayName { get; init; }
    public bool IsDefault { get; init; }
    public int? Channels { get; init; }
    public int? BitrateKbps { get; init; }

    /// <summary>What this track is for: <c>commentary</c>, <c>description</c> (audio description) or null for an ordinary track (spec player-conveniences D6).</summary>
    public string? Role { get; init; }

    /// <summary>True for an audio file found beside the video (<c>Movie.en.ac3</c>), played in place of the film's own sound (spec player-conveniences D7).</summary>
    public bool IsExternal { get; init; }

    /// <summary>The key a rename of this track is kept under: <c>a:</c> and the track's number, or <c>x:</c> and the file's name for a separate audio file.</summary>
    public string? Key { get; init; }

    /// <summary>The Engine's plain words for the track, from the file: language, channel layout and role ("English, 5.1, Commentary"). Every client shows the same words.</summary>
    public string? PlainName { get; init; }

    /// <summary>The person's own name for this track on this title, or null. It is a local choice and is never written into the file.</summary>
    public string? CustomName { get; init; }
}

public sealed record PlaybackSubtitleTrackDto
{
    public int Index { get; init; }
    public string? Language { get; init; }
    public string? Codec { get; init; }
    public string? DisplayName { get; init; }
    public bool IsDefault { get; init; }
    public bool IsForced { get; init; }
    public string? DeliveryUrl { get; init; }

    /// <summary>The track's own name in the file (for example "English" or "SDH"), when it has one.</summary>
    public string? Title { get; init; }

    /// <summary>True for a track made for the deaf and hard of hearing (the file's own flag).</summary>
    public bool IsHearingImpaired { get; init; }

    /// <summary>True for a picture-based track (PGS, DVD): a browser cannot show it as text, so it has no <see cref="DeliveryUrl"/> and can only be burned into the video.</summary>
    public bool IsPicture { get; init; }

    /// <summary>True when the track is inside the video file, rather than found online or added by a person.</summary>
    public bool IsEmbedded { get; init; }

    /// <summary>The stream number inside the file, used to burn a picture track into the video.</summary>
    public int? StreamIndex { get; init; }

    /// <summary>The key a rename of this track is kept under: <c>s:</c> and the stream's number, or <c>t:</c> and the language for a track the Engine keeps.</summary>
    public string? Key { get; init; }

    /// <summary>The Engine's plain words for the track ("English, Hearing impaired"), from the file. Every client shows the same words.</summary>
    public string? PlainName { get; init; }

    /// <summary>The person's own name for this track on this title, or null. It is a local choice and is never written into the file.</summary>
    public string? CustomName { get; init; }
}

public sealed record PlaybackChapterDto
{
    public Guid? AssetId { get; init; }
    public int Index { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? OriginalTitle { get; init; }
    public string Kind { get; init; } = PlaybackChapterKinds.Chapter;
    public string TitleSource { get; init; } = PlaybackChapterTitleSources.Generated;
    public double StartSeconds { get; init; }
    public double? EndSeconds { get; init; }
}

public static class PlaybackChapterKinds
{
    public const string Chapter = "Chapter";
}

public static class PlaybackChapterTitleSources
{
    public const string Embedded = "Embedded";
    public const string Generated = "Generated";
    public const string Override = "Override";
}

public static class AudiobookStartKinds
{
    public const string Resume = "Resume";
    public const string Chapter = "Chapter";
    public const string History = "History";
    public const string Bookmark = "Bookmark";
}

public sealed record PlaybackResumeDto
{
    public double ProgressPct { get; init; }
    public double? PositionSeconds { get; init; }
    public DateTimeOffset? LastAccessed { get; init; }
}

public sealed record PlayerStateDto
{
    [global::System.Text.Json.Serialization.JsonPropertyName("progress_conflict_pending")]
    public bool ProgressConflictPending { get; init; }
    public Guid ProfileId { get; init; }
    public Guid SessionId { get; init; }
    public string DeviceId { get; init; } = "web";
    public string Client { get; init; } = "web";
    public string PlaybackState { get; init; } = PlayerPlaybackStates.Stopped;
    public string Experience { get; init; } = PlayerExperienceModes.Music;
    public long StateVersion { get; init; }
    public Guid? CurrentQueueItemId { get; init; }
    public PlayerQueueItemDto? CurrentItem { get; init; }
    public IReadOnlyList<PlayerQueueItemDto> Queue { get; init; } = [];
    public double PositionSeconds { get; init; }
    public double? DurationSeconds { get; init; }
    public double ProgressPct { get; init; }
    public double Volume { get; init; } = 0.8d;
    public bool IsMuted { get; init; }
    public double PlaybackRate { get; init; } = 1d;
    public bool ShuffleEnabled { get; init; }
    public string RepeatMode { get; init; } = PlayerRepeatModes.Off;
    public string? SourceLabel { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public DateTimeOffset? LastHeartbeatAt { get; init; }
    public bool IsStale { get; init; }
    public PlayerCapabilitiesDto Capabilities { get; init; } = new();
    public IReadOnlyList<AudiobookListenHistoryItemDto> AudiobookHistory { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public PlaybackConnectionContextDto Connection { get; init; } = new();
}

public sealed record AudiobookListenHistoryItemDto
{
    public Guid Id { get; init; }
    public Guid ProfileId { get; init; }
    public Guid WorkId { get; init; }
    public Guid AssetId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? ChapterTitle { get; init; }
    public int? ChapterIndex { get; init; }
    public double PositionSeconds { get; init; }
    public double? DurationSeconds { get; init; }
    public double ProgressPct { get; init; }
    public string DeviceId { get; init; } = "web";
    public string Client { get; init; } = "web";
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset EndedAt { get; init; }
}

public sealed record AudiobookBookmarkDto
{
    public Guid Id { get; init; }
    public Guid ProfileId { get; init; }
    public Guid WorkId { get; init; }
    public Guid AssetId { get; init; }
    public int? ChapterIndex { get; init; }
    public string? ChapterTitle { get; init; }
    public double PositionSeconds { get; init; }
    public double? DurationSeconds { get; init; }
    /// <summary>Where the part ends, in seconds, when the bookmark marks a part of the video (a scene). Null for a plain bookmark.</summary>
    public double? EndSeconds { get; init; }
    public string? Label { get; init; }
    /// <summary>The short note, up to 200 characters.</summary>
    public string? Note { get; init; }
    /// <summary>The optional longer description, up to 4,000 characters.</summary>
    public string? Description { get; init; }
    /// <summary>True for a bookmark shared with everybody who can see the title; only a server administrator can make or change one.</summary>
    public bool IsGlobal { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    /// <summary>Whose bookmark it is, by display name. The player lists it on an Everyone row (and on the person's own).</summary>
    public string? OwnerName { get; init; }
    /// <summary>True when the profile asking made this bookmark (it belongs in Mine). Decided by the Engine; a client never compares profile ids.</summary>
    public bool IsYours { get; init; }
    /// <summary>True when the bookmark is part of the title's Everyone list for the profile asking: the administrator's set once there is one, otherwise every profile's bookmarks pooled.</summary>
    public bool InEveryone { get; init; }
    /// <summary>
    /// Where the Engine serves the still frame taken at this bookmark's time (Unified player v2 D21a): a 320 px wide JPEG, shown only to a
    /// profile that may see the bookmark. Null for an audiobook, music or book bookmark (the cover is used instead) and until the frame
    /// has been made, so a row shows its placeholder first and the picture a moment later.
    /// </summary>
    public string? FrameUrl { get; init; }
}

/// <summary>Native owner proof returned when capturing a live audiobook position.</summary>
public sealed record AudiobookBookmarkNativeCaptureDto
{
    public Guid AssetId { get; init; }
    public long PlaybackRequestVersion { get; init; }
    public bool SourceVerified { get; init; }
    public double PositionSeconds { get; init; }
    public double? DurationSeconds { get; init; }
}

public sealed record CreateAudiobookBookmarkRequestDto
{
    public Guid? ProfileId { get; init; }
    public Guid AssetId { get; init; }
    public int? ChapterIndex { get; init; }
    public string? ChapterTitle { get; init; }
    public double PositionSeconds { get; init; }
    public double? DurationSeconds { get; init; }
    /// <summary>Where the part ends, in seconds, when the bookmark marks a part of the video (a scene). Must be after the position.</summary>
    public double? EndSeconds { get; init; }
    public string? Label { get; init; }
    public string? Note { get; init; }
    /// <summary>The optional longer description, up to 4,000 characters.</summary>
    public string? Description { get; init; }
    /// <summary>Refused by the player (<c>400</c>) for everyone: a bookmark made while playing is always the person's own, and Everyone's set is made in the editor's Bookmarks tab.</summary>
    public bool IsGlobal { get; init; }
}

/// <summary>A person's change to one of their own bookmarks: its name and its note. Both are replaced; an empty value clears it.</summary>
public sealed record UpdateAudiobookBookmarkRequestDto
{
    public string? Label { get; init; }
    public string? Note { get; init; }
}

public sealed record AudiobookChapterTitleOverrideDto
{
    public Guid WorkId { get; init; }
    public Guid AssetId { get; init; }
    public int ChapterIndex { get; init; }
    public string Title { get; init; } = string.Empty;
    public string TitleSource { get; init; } = PlaybackChapterTitleSources.Override;
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record UpsertAudiobookChapterTitleOverrideRequestDto
{
    public Guid? ProfileId { get; init; }
    public Guid AssetId { get; init; }
    public int ChapterIndex { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? TitleSource { get; init; }
}

public sealed record PlayerQueueItemDto
{
    public Guid QueueItemId { get; init; }
    public Guid WorkId { get; init; }
    public Guid? AssetId { get; init; }
    public Guid? CollectionId { get; init; }
    public string MediaType { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? Subtitle { get; init; }
    public string? Album { get; init; }
    public string? Author { get; init; }
    public string? Artist { get; init; }
    public string? Narrator { get; init; }
    public string? Series { get; init; }
    public string? Year { get; init; }
    public string? ContentRating { get; init; }
    public string? SeasonNumber { get; init; }
    public string? EpisodeNumber { get; init; }
    public string? EpisodeTitle { get; init; }
    public string? Quality { get; init; }
    public string? CoverUrl { get; init; }
    public double? DurationSeconds { get; init; }
    public double? PositionSeconds { get; init; }
    public double? ProgressPct { get; init; }
    public string? StreamUrl { get; init; }
    public string? DownloadUrl { get; init; }
    public IReadOnlyList<PlaybackChapterDto> Chapters { get; init; } = [];
    public PlaybackManifestDto? Manifest { get; init; }
    public DateTimeOffset AddedAt { get; init; }
}

public sealed record PlayerCommandRequestDto
{
    public Guid? ProfileId { get; init; }
    public string? DeviceId { get; init; }
    public string? Client { get; init; }
    public long? ExpectedStateVersion { get; init; }
    public bool Force { get; init; }
    public string Command { get; init; } = PlayerCommands.Pause;
    public Guid? QueueItemId { get; init; }
    /// <summary>On a stop sent by a player that is closing: the film it was showing. The Engine stops counting that player as a viewer of it.</summary>
    public Guid? AssetId { get; init; }
    public double? PositionSeconds { get; init; }
    public double? DeltaSeconds { get; init; }
    public double? DurationSeconds { get; init; }
    public double? Volume { get; init; }
    public bool? IsMuted { get; init; }
    public double? PlaybackRate { get; init; }
    public bool? ShuffleEnabled { get; init; }
    public string? RepeatMode { get; init; }
}

public sealed record PlayerQueueMutationDto
{
    public Guid? ProfileId { get; init; }
    public string? DeviceId { get; init; }
    public string? Client { get; init; }
    public long? ExpectedStateVersion { get; init; }
    public bool Force { get; init; }
    public string Mode { get; init; } = PlayerQueueMutationModes.Replace;
    public IReadOnlyList<PlayerQueueMutationItemDto> Items { get; init; } = [];
    public IReadOnlyList<Guid> WorkIds { get; init; } = [];
    public IReadOnlyList<Guid> QueueItemIds { get; init; } = [];
    public int? StartIndex { get; init; }
    public Guid? StartWorkId { get; init; }
    public Guid? StartQueueItemId { get; init; }
    public string? SourceLabel { get; init; }
    public bool Shuffle { get; init; }
    public bool ClearExisting { get; init; }
}

public sealed record PlayerQueueMutationItemDto
{
    public Guid WorkId { get; init; }
    public Guid? AssetId { get; init; }
    public Guid? CollectionId { get; init; }
    public string? MediaType { get; init; }
    public string? Title { get; init; }
    public string? Subtitle { get; init; }
    public string? Album { get; init; }
    public string? Author { get; init; }
    public string? Artist { get; init; }
    public string? Narrator { get; init; }
    public string? Series { get; init; }
    public string? Year { get; init; }
    public string? ContentRating { get; init; }
    public string? SeasonNumber { get; init; }
    public string? EpisodeNumber { get; init; }
    public string? EpisodeTitle { get; init; }
    public string? Quality { get; init; }
    public string? CoverUrl { get; init; }
    public double? DurationSeconds { get; init; }
    public double? PositionSeconds { get; init; }
    public string? StreamUrl { get; init; }
    public string? DownloadUrl { get; init; }
}

public sealed record PlayerHeartbeatDto
{
    /// <summary>Explicit launch context only. Never establishes collection or title access.</summary>
    public Guid? OriginCollectionId { get; init; }
    public Guid? ProfileId { get; init; }
    public Guid? SessionId { get; init; }
    /// <summary>
    /// Optional monotonic sequence for idempotent telemetry updates within the
    /// server-issued player session. It does not participate in authorization.
    /// </summary>
    public long? Sequence { get; init; }
    public string? DeviceId { get; init; }
    public string? Client { get; init; }
    public Guid? QueueItemId { get; init; }
    public Guid? AssetId { get; init; }
    public bool IsPlaying { get; init; }
    public bool HasPlaybackEnded { get; init; }
    public double PositionSeconds { get; init; }
    public double? DurationSeconds { get; init; }
    public double? ProgressPct { get; init; }
    public double? Volume { get; init; }
    public bool? IsMuted { get; init; }
    public double? PlaybackRate { get; init; }
    public long? StateVersion { get; init; }
    public int? ChapterIndex { get; init; }
    public string? ChapterTitle { get; init; }
    public string? AudiobookStartKind { get; init; }
    public PlaybackConnectionContextDto? Connection { get; init; }

    [global::System.Text.Json.Serialization.JsonPropertyName("expected_revision")]
    public long? ExpectedRevision { get; init; }

    [global::System.Text.Json.Serialization.JsonPropertyName("expected_content_hash")]
    public string? ExpectedContentHash { get; init; }

    /// <summary>Replay a paired device's saved position without altering live playback.</summary>
    [global::System.Text.Json.Serialization.JsonPropertyName("offline")]
    public bool Offline { get; init; }

    /// <summary>
    /// When the heartbeat was recorded on the device (ISO 8601, UTC). Only read when <see cref="Offline"/> is true.
    /// The Engine treats a time later than its own clock as its own current time.
    /// </summary>
    [global::System.Text.Json.Serialization.JsonPropertyName("client_timestamp")]
    public DateTimeOffset? ClientTimestamp { get; init; }
}

/// <summary>
/// Observed playback connection facts. These values guide delivery selection and
/// diagnostics; they are never trusted as an authorization signal.
/// </summary>
public sealed record PlaybackConnectionContextDto
{
    public string ConnectionPath { get; init; } = PlaybackConnectionPaths.Local;
    public string? RemoteConnectivityProvider { get; init; }
    public double? EstimatedBandwidthMbps { get; init; }
    public int? LatencyMs { get; init; }
    public Guid? RoomId { get; init; }
}

public static class PlaybackConnectionPaths
{
    public const string Local = "local";
    public const string RemoteDirect = "remote-direct";
    public const string RemoteSecureProvider = "remote-secure-provider";
    public const string RemoteCustom = "remote-custom";
    public const string RemoteRelay = "remote-relay";

    public static bool IsKnown(string? value) => value is Local or RemoteDirect
        or RemoteSecureProvider or RemoteCustom or RemoteRelay;
}

public sealed record PlayerCapabilitiesDto
{
    public bool CanPlay { get; init; } = true;
    public bool CanPause { get; init; } = true;
    public bool CanStop { get; init; } = true;
    public bool CanSeek { get; init; } = true;
    public bool CanSkipNext { get; init; } = true;
    public bool CanSkipPrevious { get; init; } = true;
    public bool CanSetVolume { get; init; } = true;
    public bool CanMute { get; init; } = true;
    public bool CanSetSpeed { get; init; } = true;
    public bool CanShuffle { get; init; } = true;
    public bool CanRepeat { get; init; } = true;
    public bool CanUseChapters { get; init; } = true;
    public bool CanUseCaptions { get; init; } = true;
    public bool CanSelectAudioTrack { get; init; } = true;
    public bool CanSelectQuality { get; init; } = true;
    public bool CanUseFullscreen { get; init; } = true;
    public bool CanUsePictureInPicture { get; init; } = true;
    public bool CanReorderQueue { get; init; } = true;
    public bool CanTakeover { get; init; } = true;
    public IReadOnlyList<string> SupportedMediaTypes { get; init; } = ["Music", "Audiobooks", "Movie", "TV"];
    public IReadOnlyList<double> SupportedPlaybackRates { get; init; } = [0.5d, 0.75d, 1d, 1.25d, 1.5d, 1.75d, 2d, 2.5d, 3d];
    public IReadOnlyList<double> SupportedScanRates { get; init; } = [2d, 4d, 8d, 16d];
}

public sealed record PlayerSessionTakeoverRequestDto
{
    public Guid? ProfileId { get; init; }
    public string? DeviceId { get; init; }
    public string? Client { get; init; }
    public bool Force { get; init; }
}

public sealed record EncodeJobDto
{
    public Guid Id { get; init; }
    public Guid AssetId { get; init; }
    public string ProfileKey { get; init; } = string.Empty;
    public string Status { get; init; } = EncodeJobStatuses.Queued;
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? ScheduledFor { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public double ProgressPct { get; init; }
    public string? OutputPath { get; init; }
    public long? OutputBytes { get; init; }
    public string? LastError { get; init; }
    public int RetryCount { get; init; }

    /// <summary>When the Engine will remove the prepared variant this job produced; null until it completes or when it never expires.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}

public sealed record OfflineVariantDto
{
    public Guid Id { get; init; }
    public Guid AssetId { get; init; }
    public string ProfileKey { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Status { get; init; } = OfflineVariantStatuses.Pending;
    public string? DownloadUrl { get; init; }
    public long? FileSizeBytes { get; init; }
    public string? Container { get; init; }
    public string? VideoCodec { get; init; }
    public string? AudioCodec { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public int? BitrateKbps { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }
    public string? SourceHash { get; init; }
}

public sealed record QueueEncodeRequestDto
{
    public string ProfileKey { get; init; } = "mobile";
    public DateTimeOffset? ScheduledFor { get; init; }
}

public sealed record PlaybackDiagnosticsDto
{
    public bool FFmpegAvailable { get; init; }
    public string? FFmpegVersion { get; init; }
    public bool HlsMuxerAvailable { get; init; }
    public bool H264EncoderAvailable { get; init; }
    public bool AacEncoderAvailable { get; init; }
    public bool WebVttEncoderAvailable { get; init; }
    public string? PreferredHardwareEncoder { get; init; }
    public IReadOnlyList<EncodeJobDto> ActiveJobs { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class UserPlaybackSettingsDto
{
    public Guid ProfileId { get; set; }
    public PlaybackGeneralSettingsDto General { get; set; } = new();
    public WatchingSettingsDto Watching { get; set; } = new();
    public ListeningSettingsDto Listening { get; set; } = new();
    public ReadingSettingsDto Reading { get; set; } = new();
    public SubtitleLanguageSettingsDto Subtitles { get; set; } = new();
    public Dictionary<string, ContextSidebarLayoutDto> ContextSidebars { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTimeOffset UpdatedAt { get; set; }

    public static UserPlaybackSettingsDto CreateDefaults(Guid profileId) => new()
    {
        ProfileId = profileId,
        UpdatedAt = DateTimeOffset.UtcNow,
    };
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ContextSidebarLayoutDto
{
    public bool Open { get; set; }
    public int Width { get; set; } = 340;
    public string? ActivePanelKey { get; set; }
}

public sealed class PlaybackGeneralSettingsDto
{
    public bool ResumePlayback { get; set; } = true;
    public bool AskBeforeResuming { get; set; }
    public int MinimumProgressToTrackPercent { get; set; } = 5;
    public int MarkCompleteThresholdPercent { get; set; } = 90;
    public bool TrackPartiallyPlayedItems { get; set; } = true;
    public bool SyncProgressBetweenBookAndAudiobook { get; set; } = true;

    /// <summary>
    /// "Show chapter marks on the progress bar" (player controls v3 D8). Null means the media default: off for video, on for
    /// audiobooks. Once the profile picks a value it applies to both.
    /// </summary>
    public bool? ShowChapterMarks { get; set; }

    /// <summary>"Show bookmarks on the bar" (player controls v3 D8a): the bookmark beads on the video progress bar. On by default (video player follow-ups D4, D16); a profile that saved an explicit off keeps it.</summary>
    public bool ShowBookmarksOnBar { get; set; } = true;

    /// <summary>The bookmark list filter the profile last chose in the player: <c>All</c>, <c>Mine</c>, <c>Global</c> or <c>Everyones</c> (administrators).</summary>
    public string BookmarkFilter { get; set; } = PlaybackPreferenceValues.Mine;

    /// <summary>
    /// How much of a story characters may reveal for this profile: <c>up_to_progress</c> ("Up to where I am", the default) or
    /// <c>everything</c>. Read-only here: it changes only through the profile's own spoiler action, never a bulk save.
    /// </summary>
    public string SpoilerLevel { get; set; } = "up_to_progress";

    /// <summary>
    /// "Show Vault in the navigation bar" (Library pages D20), off by default. Read-only here: it changes only through the
    /// person's own Vault action, never a bulk save.
    /// </summary>
    public bool ShowVaultInNavigation { get; set; }
    public bool SyncAcrossDevices { get; set; } = true;
    public int SyncFrequencyMinutes { get; set; } = 15;
    public bool UseBannerArtWhenAvailable { get; set; } = true;
}

public sealed class WatchingSettingsDto
{
    public decimal DefaultPlaybackSpeed { get; set; } = 1.0m;
    public int SkipBackSeconds { get; set; } = 10;
    public int SkipForwardSeconds { get; set; } = 30;
    public bool AutoplayNextEpisode { get; set; } = true;
    public bool ContinueFromCredits { get; set; }
    public bool PreferHeroBanners { get; set; } = true;
    public bool RememberPerTitlePlaybackSpeed { get; set; } = true;

    /// <summary>"Video quality" (playback-path spec D15): <c>Auto</c>, <c>High</c> (Highest), <c>Balanced</c> or <c>DataSaver</c>.</summary>
    public string PreferredVideoQuality { get; set; } = PlaybackPreferenceValues.Auto;

    /// <summary>"Quality on mobile data" (D15): the same four choices, used when the connection is not the home network.</summary>
    public string MobileDataVideoQuality { get; set; } = PlaybackPreferenceValues.Auto;

    /// <summary>"Convert only when needed" (D15), on by default; off lets the Engine prefer a prepared stream.</summary>
    public bool ConvertOnlyWhenNeeded { get; set; } = true;

    /// <summary>"Allow HDR" (D15), on by default; off treats HDR as needing a picture conversion.</summary>
    public bool AllowHdr { get; set; } = true;

    /// <summary>"Skip intro" (player conveniences D4): <c>off</c>, <c>ask</c> (the Skip button, the default) or <c>auto</c>.</summary>
    public string AutoSkipIntro { get; set; } = AutoSkipModes.Ask;

    /// <summary>The same three choices for credits.</summary>
    public string AutoSkipCredits { get; set; } = AutoSkipModes.Ask;

    /// <summary>The same three choices for a recap.</summary>
    public string AutoSkipRecap { get; set; } = AutoSkipModes.Ask;

    /// <summary>The same three choices for commercials.</summary>
    public string AutoSkipCommercials { get; set; } = AutoSkipModes.Ask;
}

public sealed class ListeningSettingsDto
{
    public decimal AudiobookDefaultSpeed { get; set; } = 1.25m;
    public int SkipBackSeconds { get; set; } = 10;
    public int SkipForwardSeconds { get; set; } = 30;
    public int ResumeRewindSeconds { get; set; } = 10;
    public int AudiobookListenQualificationSeconds { get; set; } = 60;
    public int AudiobookHistoryLimit { get; set; } = 25;
    public int AudiobookResumeRegressionGuardSeconds { get; set; } = 90;
    public int AudiobookNearStartGuardSeconds { get; set; } = 30;
    public int AudiobookHistoryActiveSegmentGapSeconds { get; set; } = 20;
    public int AudiobookHistoryPositionJumpToleranceSeconds { get; set; } = 12;
    public List<double> AudiobookScanRates { get; set; } = [2d, 4d, 8d, 16d];
    public List<int> SleepTimerOptionsMinutes { get; set; } = [5, 10, 15, 30, 45, 60];
    public bool AllowEndOfChapterSleepTimer { get; set; } = true;
    public bool MusicCrossfade { get; set; }
    public int CrossfadeSeconds { get; set; } = 5;
    public string DefaultSleepTimer { get; set; } = "30";
    public bool SkipSilence { get; set; } = true;
    public bool RememberPerTitlePlaybackSpeed { get; set; } = true;
    public string OutputPreference { get; set; } = PlaybackPreferenceValues.Auto;

    /// <summary>
    /// Song table columns and widths this profile chose, kept on the profile so they follow the person across devices: the place
    /// ("songs", "albums", "albumpage" or "playlist") to the table's own text, for example <c>show=genre;hide=plays;width=song:400</c>.
    /// A place that is not listed uses its default columns. The key "songssort" holds the phone Songs sort (<c>song:asc</c>).
    /// </summary>
    public Dictionary<string, string> SongTableColumns { get; set; } = [];
}

public sealed class ReadingSettingsDto
{
    public string ReadingMode { get; set; } = PlaybackPreferenceValues.Paginated;
    public int FontSizePercent { get; set; } = 100;
    public string LineSpacing { get; set; } = PlaybackPreferenceValues.Comfortable;
    public string Margins { get; set; } = PlaybackPreferenceValues.Medium;
    public bool KeepScreenAwake { get; set; } = true;
    public bool ShowChapterProgress { get; set; } = true;
    public bool ShowPageNumbers { get; set; } = true;
    public string DefaultComicMode { get; set; } = PlaybackPreferenceValues.Page;

    /// <summary>Book reader paper: "light", "sepia", "dark" or "system" (match the app).</summary>
    public string Theme { get; set; } = ReadingPreferenceValues.ThemeSystem;

    /// <summary>Book reader typeface: "book" (the book's own), "serif" or "sans".</summary>
    public string Font { get; set; } = ReadingPreferenceValues.FontBook;

    /// <summary>Book reader text size in pixels, 12 to 32.</summary>
    public int FontSizePx { get; set; } = ReadingPreferenceValues.DefaultFontSizePx;

    /// <summary>Book reader line height as a multiplier, 1.2 to 2.4.</summary>
    public decimal LineHeight { get; set; } = ReadingPreferenceValues.DefaultLineHeight;

    /// <summary>Book reader page width: "narrow", "standard" or "wide".</summary>
    public string PageWidth { get; set; } = ReadingPreferenceValues.PageWidthStandard;

    /// <summary>Page reader (comics and PDFs): how the page fits, "page" or "width".</summary>
    public string PageFit { get; set; } = ReadingPreferenceValues.PageFitPage;

    /// <summary>Page reader: the colour around the page, "black", "dark" or "light".</summary>
    public string PageBackground { get; set; } = ReadingPreferenceValues.PageBackgroundBlack;

    /// <summary>Page reader: show bookmarks on the page slider.</summary>
    public bool ShowBookmarksOnBar { get; set; }

    /// <summary>Page reader layout chosen per title: asset id to "auto", "one", "two" or "scroll".</summary>
    public Dictionary<string, string> PageLayouts { get; set; } = [];

    /// <summary>Page reader direction chosen per Series: the Series name, lower case, to "ltr" or "rtl".</summary>
    public Dictionary<string, string> ComicDirections { get; set; } = [];
}

/// <summary>Values and ranges for the book reader fields of <see cref="ReadingSettingsDto"/>; the reader's own names.</summary>
public static class ReadingPreferenceValues
{
    public const string ThemeLight = "light";
    public const string ThemeSepia = "sepia";
    public const string ThemeDark = "dark";
    public const string ThemeSystem = "system";
    public const string FontBook = "book";
    public const string FontSerif = "serif";
    public const string FontSans = "sans";
    public const string PageWidthNarrow = "narrow";
    public const string PageWidthStandard = "standard";
    public const string PageWidthWide = "wide";
    public const string PageFitPage = "page";
    public const string PageFitWidth = "width";
    public const string PageBackgroundBlack = "black";
    public const string PageBackgroundDark = "dark";
    public const string PageBackgroundLight = "light";
    public const string LayoutAuto = "auto";
    public const string LayoutOne = "one";
    public const string LayoutTwo = "two";
    public const string LayoutScroll = "scroll";
    public const string DirectionLtr = "ltr";
    public const string DirectionRtl = "rtl";
    /// <summary>Most per-title or per-Series page reader choices kept on a profile.</summary>
    public const int MaxPageChoices = 300;
    public const int MinFontSizePx = 12;
    public const int MaxFontSizePx = 32;
    public const int DefaultFontSizePx = 18;
    public const decimal MinLineHeight = 1.2m;
    public const decimal MaxLineHeight = 2.4m;
    public const decimal DefaultLineHeight = 1.5m;
}

public sealed class SubtitleLanguageSettingsDto
{
    /// <summary>The subtitle language the player looks for first.</summary>
    public string DefaultSubtitleLanguage { get; set; } = "English";

    /// <summary>
    /// Second and third choices, in order, used when a title has no subtitle in <see cref="DefaultSubtitleLanguage"/>.
    /// At most two; empty by default.
    /// </summary>
    public List<string> AlternateSubtitleLanguages { get; set; } = [];

    /// <summary>
    /// The language synced lyrics should be shown in when a song has lyrics in more than one. Empty means no preference
    /// (the track chosen for the song, or the first one, plays).
    /// </summary>
    public string LyricsLanguage { get; set; } = string.Empty;

    /// <summary>
    /// When subtitles show. A profile that has never touched subtitles starts with them off (<c>Never</c>); turning them on in the player
    /// saves <c>Always</c> with the track's language, and turning them off saves <c>Never</c>, so the choice follows the person to the next title.
    /// </summary>
    public string ForcedSubtitlesMode { get; set; } = PlaybackPreferenceValues.Never;
    public string AudioLanguage { get; set; } = "English";
    public string SubtitleSize { get; set; } = PlaybackPreferenceValues.Medium;
    public bool SubtitleBackground { get; set; } = true;
    public string SubtitlePosition { get; set; } = PlaybackPreferenceValues.Bottom;
    public string SubtitleStyle { get; set; } = PlaybackPreferenceValues.Clean;

    /// <summary>Subtitle typeface in the player (player controls v3 D4): <c>Default</c>, <c>Serif</c> or <c>Mono</c>.</summary>
    public string SubtitleFont { get; set; } = PlaybackPreferenceValues.FontDefault;

    /// <summary>A soft shadow behind the subtitle text. It is also drawn whenever the background is off.</summary>
    public bool SubtitleShadow { get; set; }

    /// <summary>
    /// Subtitle text colour (unified player D12): one of <see cref="PlaybackPreferenceValues.SubtitleColors"/>
    /// (<c>White</c>, <c>Black</c>, <c>Blue</c>, <c>Teal</c>, <c>Green</c>, <c>Yellow</c>, <c>Red</c> or <c>Magenta</c>).
    /// </summary>
    public string SubtitleColor { get; set; } = PlaybackPreferenceValues.ColorWhite;

    /// <summary>How solid the subtitle text is, as a percent from 20 to 100. 100 is fully solid.</summary>
    public int SubtitleTextOpacity { get; set; } = PlaybackPreferenceValues.DefaultTextOpacity;

    /// <summary>The colour behind the subtitle text; one of <see cref="PlaybackPreferenceValues.SubtitleColors"/>. Black by default.</summary>
    public string SubtitleBackgroundColor { get; set; } = PlaybackPreferenceValues.ColorBlack;

    /// <summary>
    /// How solid the colour behind the text is, as a percent from 0 to 100 (0 is none, 100 is solid). It is used while
    /// <see cref="SubtitleBackground"/> is on; choosing 0 on the slider turns <see cref="SubtitleBackground"/> off.
    /// </summary>
    public int SubtitleBackgroundOpacity { get; set; } = PlaybackPreferenceValues.DefaultBackgroundOpacity;
}

public static class PlaybackPreferenceValues
{
    /// <summary>The places a profile can keep song table columns for, keys of <see cref="ListeningSettingsDto.SongTableColumns"/>.</summary>
    public static readonly IReadOnlyList<string> SongTablePlaces = ["songs", "albums", "albumpage", "playlist"];
    /// <summary>The key the phone Songs sort is kept under in <see cref="ListeningSettingsDto.SongTableColumns"/>, as text like <c>song:asc</c>.</summary>
    public const string SongsSortKey = "songssort";
    /// <summary>Every key <see cref="ListeningSettingsDto.SongTableColumns"/> keeps: the places plus <see cref="SongsSortKey"/>.</summary>
    public static readonly IReadOnlyList<string> SongTableKeys = [.. SongTablePlaces, SongsSortKey];
    /// <summary>Longest song table columns text kept for one place.</summary>
    public const int MaxSongTableColumnsLength = 400;
    public const string Auto = "Auto";
    public const string All = "All";
    public const string Mine = "Mine";
    public const string Global = "Global";
    public const string Everyones = "Everyones";
    public const string FontDefault = "Default";
    public const string FontSerif = "Serif";
    public const string FontMono = "Mono";
    public const string ColorWhite = "White";
    public const string ColorYellow = "Yellow";
    public const string ColorGreen = "Green";
    public const string ColorBlack = "Black";
    public const string ColorBlue = "Blue";
    public const string ColorTeal = "Teal";
    public const string ColorRed = "Red";
    public const string ColorMagenta = "Magenta";

    /// <summary>The eight subtitle colours, in the order the swatch row shows them (unified player D12).</summary>
    public static readonly IReadOnlyList<string> SubtitleColors =
        [ColorWhite, ColorBlack, ColorBlue, ColorTeal, ColorGreen, ColorYellow, ColorRed, ColorMagenta];

    /// <summary>The stops on the subtitle text opacity slider, in percent.</summary>
    public static readonly IReadOnlyList<int> TextOpacityStops = [20, 40, 60, 80, 100];

    /// <summary>The stops on the subtitle background opacity slider, in percent. 0 means no background.</summary>
    public static readonly IReadOnlyList<int> BackgroundOpacityStops = [0, 20, 40, 60, 80, 100];

    public const int DefaultTextOpacity = 100;
    public const int MinTextOpacity = 20;

    /// <summary>The background keeps the look it had before the slider existed (a 60 percent black backing).</summary>
    public const int DefaultBackgroundOpacity = 60;
    public const string Original = "Original";
    public const string High = "High";
    public const string Balanced = "Balanced";
    public const string DataSaver = "DataSaver";
    public const string Headphones = "Headphones";
    public const string Speakers = "Speakers";
    public const string Bluetooth = "Bluetooth";
    public const string Off = "Off";
    public const string EndOfChapter = "EndOfChapter";
    public const string EndOfEpisode = "EndOfEpisode";
    public const string Paginated = "Paginated";
    public const string Scroll = "Scroll";
    public const string Compact = "Compact";
    public const string Comfortable = "Comfortable";
    public const string Spacious = "Spacious";
    public const string Narrow = "Narrow";
    public const string Medium = "Medium";
    public const string Wide = "Wide";
    public const string Page = "Page";
    public const string Webtoon = "Webtoon";
    public const string DoublePage = "DoublePage";
    public const string FitWidth = "FitWidth";
    public const string Always = "Always";
    public const string Never = "Never";

    /// <summary>"Show subtitles": only when the audio that plays is not in one of the profile's subtitle languages.</summary>
    public const string ForeignAudioOnly = "ForeignAudioOnly";
    public const string Small = "Small";
    public const string Large = "Large";
    public const string ExtraLarge = "ExtraLarge";
    public const string Bottom = "Bottom";
    public const string Top = "Top";
    public const string Clean = "Clean";
    public const string HighContrast = "HighContrast";
    public const string Shadowed = "Shadowed";
}

public static class PlaybackDeliveryModes
{
    public const string DirectStream = "direct-stream";
    public const string Hls = "hls";
    public const string OfflineVariant = "offline-variant";
    public const string Reader = "reader";
}

public static class PlayerPlaybackStates
{
    public const string Stopped = "stopped";
    public const string Playing = "playing";
    public const string Paused = "paused";
}

public static class PlayerExperienceModes
{
    public const string Music = "music";
    public const string Audiobook = "audiobook";
    public const string Video = "video";
}

public static class PlayerRepeatModes
{
    public const string Off = "off";
    public const string One = "one";
    public const string All = "all";
}

public static class PlayerCommands
{
    public const string Play = "play";
    public const string Pause = "pause";
    public const string Stop = "stop";
    public const string Next = "next";
    public const string Previous = "previous";
    public const string Seek = "seek";
    public const string RelativeSeek = "relative-seek";
    public const string Volume = "volume";
    public const string Mute = "mute";
    public const string Speed = "speed";
    public const string Shuffle = "shuffle";
    public const string Repeat = "repeat";
    public const string ScanStart = "scan-start";
    public const string ScanStop = "scan-stop";
    public const string SleepTimer = "sleep-timer";
}

public static class PlayerQueueMutationModes
{
    public const string Replace = "replace";
    public const string AddNext = "add-next";
    public const string AddEnd = "add-end";
    public const string Reorder = "reorder";
    public const string Remove = "remove";
    public const string Clear = "clear";
}

public static class EncodeJobStatuses
{
    public const string Queued = "queued";
    public const string Scheduled = "scheduled";
    public const string Running = "running";
    public const string Complete = "complete";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
}

public static class OfflineVariantStatuses
{
    public const string Pending = "pending";
    public const string Ready = "ready";
    public const string Expired = "expired";
    public const string Failed = "failed";
}
