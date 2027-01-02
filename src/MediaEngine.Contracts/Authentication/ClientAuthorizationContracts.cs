using System.Text.Json.Serialization;
using MediaEngine.Domain.Authorization;

namespace MediaEngine.Contracts.Authentication;

public static class ClientApiScopes
{
    public static readonly string LibraryRead = ApplicationPermissionIds.LibraryRead.Value;
    public static readonly string ArtworkRead = ApplicationPermissionIds.ArtworkRead.Value;
    public static readonly string ProgressRead = ApplicationPermissionIds.ProgressRead.Value;
    public static readonly string ProgressWrite = ApplicationPermissionIds.ProgressWrite.Value;
    public static readonly string QueueRead = ApplicationPermissionIds.QueueRead.Value;
    public static readonly string PlaylistsWrite = ApplicationPermissionIds.PlaylistsWrite.Value;
    public static readonly string QueueWrite = ApplicationPermissionIds.QueueWrite.Value;
    public static readonly string PlaybackRead = ApplicationPermissionIds.PlaybackRead.Value;
    public static readonly string PlaybackWrite = ApplicationPermissionIds.PlaybackWrite.Value;
    public static readonly string DownloadsRead = ApplicationPermissionIds.DownloadsRead.Value;
    public static readonly string DownloadsWrite = ApplicationPermissionIds.DownloadsWrite.Value;

    public static readonly string ViewUpload = ApplicationPermissionIds.ViewUpload.Value;
    public static readonly string ViewPersonalRead = ApplicationPermissionIds.ViewPersonalRead.Value;
    public static readonly string ViewOriginalsRead = ApplicationPermissionIds.ViewOriginalsRead.Value;
    public static readonly string ViewGalleriesRead = ApplicationPermissionIds.ViewGalleriesRead.Value;

    /// <summary>
    /// The three scopes the pairing screen offers as the single "Photos and personal videos" item. Apps may request
    /// them, but they are never defaults and are granted only when the person ticks that item.
    /// </summary>
    public static readonly IReadOnlyList<string> Photos = Array.AsReadOnly(
        ApplicationPermissionIds.NativeClientPhotos.Select(id => id.Value).ToArray());

    /// <summary>Every scope a paired app may request: the player scopes, then the opt-in <see cref="Photos"/> scopes.</summary>
    public static readonly IReadOnlyList<string> Consumer = Array.AsReadOnly(
        ApplicationPermissionIds.NativeClient.Concat(ApplicationPermissionIds.NativeClientPhotos).Append(ApplicationPermissionIds.ViewUpload).Append(ApplicationPermissionIds.PlaylistsWrite).Select(id => id.Value).ToArray());

    public static readonly IReadOnlyList<string> Default = Array.AsReadOnly<string>(
    [
        LibraryRead,
        ArtworkRead,
        ProgressRead,
        ProgressWrite,
        QueueRead,
        QueueWrite,
        PlaybackRead,
        PlaybackWrite,
    ]);
}

public sealed class ReaderPairingRequest
{
    [JsonPropertyName("koreader_notes")] public bool KoReaderNotes { get; init; }
    [JsonPropertyName("koreader_deletions")] public bool KoReaderDeletions { get; init; }
    [JsonPropertyName("readest_deletions")] public bool ReadestDeletions { get; init; }
    [JsonPropertyName("readest_notes")] public bool ReadestNotes { get; init; }
    [JsonPropertyName("kobo_deletions")] public bool KoboDeletions { get; init; }
    [JsonPropertyName("kobo_highlights")] public bool KoboHighlights { get; init; }
    [JsonPropertyName("kobo_sync")] public bool KoboSync { get; init; }
    [JsonPropertyName("koreader_progress")] public bool KoReaderProgress { get; init; }
    [JsonPropertyName("enriched_epub")] public bool EnrichedEpub { get; init; }
    [JsonPropertyName("device_name")] public string DeviceName { get; init; } = string.Empty;
}

public sealed class ReaderPairingResponse
{
    [JsonPropertyName("device_id")] public Guid DeviceId { get; init; }
    [JsonPropertyName("password")] public string Password { get; init; } = string.Empty;
    [JsonPropertyName("expires_at")] public DateTimeOffset ExpiresAt { get; init; }
}

public sealed class DeviceAuthorizationRequest
{
    [JsonPropertyName("request_playlist_editing")] public bool RequestPlaylistEditing { get; init; }
    [JsonPropertyName("client_id")] public string ClientId { get; init; } = string.Empty;
    [JsonPropertyName("client_name")] public string ClientName { get; init; } = string.Empty;
    [JsonPropertyName("client_version")] public string ClientVersion { get; init; } = string.Empty;
    [JsonPropertyName("device_name")] public string DeviceName { get; init; } = string.Empty;
    [JsonPropertyName("device_class")] public string DeviceClass { get; init; } = "television";
    [JsonPropertyName("scope")] public string Scope { get; init; } = string.Empty;
    [JsonPropertyName("capabilities")] public ClientCapabilitiesDto Capabilities { get; init; } = new();
}

public sealed class DeviceAuthorizationResponse
{
    [JsonPropertyName("device_code")] public string DeviceCode { get; init; } = string.Empty;
    [JsonPropertyName("user_code")] public string UserCode { get; init; } = string.Empty;
    [JsonPropertyName("verification_uri")] public string VerificationUri { get; init; } = string.Empty;
    [JsonPropertyName("verification_uri_complete")] public string VerificationUriComplete { get; init; } = string.Empty;
    [JsonPropertyName("expires_in")] public int ExpiresIn { get; init; }
    [JsonPropertyName("interval")] public int Interval { get; init; }
}

public sealed class OAuthTokenRequest
{
    [JsonPropertyName("grant_type")] public string GrantType { get; init; } = string.Empty;
    [JsonPropertyName("client_id")] public string ClientId { get; init; } = string.Empty;
    [JsonPropertyName("device_code")] public string? DeviceCode { get; init; }
    [JsonPropertyName("refresh_token")] public string? RefreshToken { get; init; }
}

public sealed class OAuthTokenResponse
{
    [JsonPropertyName("access_token")] public string AccessToken { get; init; } = string.Empty;
    [JsonPropertyName("token_type")] public string TokenType { get; init; } = "Bearer";
    [JsonPropertyName("expires_in")] public int ExpiresIn { get; init; }
    [JsonPropertyName("refresh_token")] public string RefreshToken { get; init; } = string.Empty;
    [JsonPropertyName("scope")] public string Scope { get; init; } = string.Empty;
    [JsonPropertyName("device_id")] public Guid DeviceId { get; init; }
    [JsonPropertyName("profile_id")] public Guid ProfileId { get; init; }
}

public sealed class OAuthErrorResponse
{
    [JsonPropertyName("error")] public string Error { get; init; } = string.Empty;
    [JsonPropertyName("error_description")] public string? ErrorDescription { get; init; }
    [JsonPropertyName("interval")] public int? Interval { get; init; }
}

public sealed class PairingReviewResponse
{
    [JsonPropertyName("request_id")] public Guid RequestId { get; init; }
    [JsonPropertyName("client_id")] public string ClientId { get; init; } = string.Empty;
    [JsonPropertyName("client_name")] public string ClientName { get; init; } = string.Empty;
    [JsonPropertyName("client_version")] public string ClientVersion { get; init; } = string.Empty;
    [JsonPropertyName("device_name")] public string DeviceName { get; init; } = string.Empty;
    [JsonPropertyName("device_class")] public string DeviceClass { get; init; } = string.Empty;
    [JsonPropertyName("requested_scopes")] public IReadOnlyList<string> RequestedScopes { get; init; } = [];
    [JsonPropertyName("expires_at")] public DateTimeOffset ExpiresAt { get; init; }

    /// <summary>
    /// True when the requesting Application holds the effective photo permissions, so ticking photos on the pairing screen
    /// can work. The Dashboard shows the photo item only when this is true and the app asked for photo scopes.
    /// </summary>
    [JsonPropertyName("offers_photo_scopes")] public bool OffersPhotoScopes { get; init; }
    [JsonPropertyName("offers_backup")] public bool OffersBackup { get; init; }
}

public sealed class PairingDecisionRequest
{
    [JsonPropertyName("user_code")] public string UserCode { get; init; } = string.Empty;
    [JsonPropertyName("approved")] public bool Approved { get; init; }

    /// <summary>
    /// The access the person approves: exactly the listed scopes, within what the app requested (photo scopes only if
    /// listed, requested and held by the Application). An approval must name its scopes: omitted (null), an empty list, or
    /// a list that leaves nothing after the app's request is applied approves nothing and is refused. A denial needs none.
    /// </summary>
    [JsonPropertyName("scopes")] public IReadOnlyList<string>? Scopes { get; init; }
}

public sealed class ClientDeviceDto
{
    [JsonPropertyName("id")] public Guid Id { get; init; }
    [JsonPropertyName("profile_id")] public Guid ProfileId { get; init; }
    [JsonPropertyName("device_name")] public string DeviceName { get; init; } = string.Empty;
    [JsonPropertyName("device_class")] public string DeviceClass { get; init; } = string.Empty;
    [JsonPropertyName("client_id")] public string ClientId { get; init; } = string.Empty;
    [JsonPropertyName("client_name")] public string ClientName { get; init; } = string.Empty;
    [JsonPropertyName("client_version")] public string ClientVersion { get; init; } = string.Empty;
    [JsonPropertyName("scopes")] public IReadOnlyList<string> Scopes { get; init; } = [];
    [JsonPropertyName("created_at")] public DateTimeOffset CreatedAt { get; init; }
    [JsonPropertyName("last_seen_at")] public DateTimeOffset LastSeenAt { get; init; }
    [JsonPropertyName("revoked_at")] public DateTimeOffset? RevokedAt { get; init; }

    /// <summary>The person this phone backs its photos up to; null until one is chosen.</summary>
    [JsonPropertyName("backup_profile_id")] public Guid? BackupProfileId { get; init; }
}

/// <summary>One person a paired app may switch to without re-pairing.</summary>
public sealed class DeviceProfileDto
{
    [JsonPropertyName("profile_id")] public Guid ProfileId { get; init; }
    [JsonPropertyName("display_name")] public string DisplayName { get; init; } = string.Empty;

    /// <summary>Reserved. Always null today: avatar images are not served to paired apps, which draw the initial instead.</summary>
    [JsonPropertyName("avatar_url")] public string? AvatarUrl { get; init; }

    /// <summary>True for a Kids (restricted) profile.</summary>
    [JsonPropertyName("is_kids")] public bool IsKids { get; init; }

    /// <summary>True when switching to this person needs their PIN.</summary>
    [JsonPropertyName("requires_pin")] public bool RequiresPin { get; init; }

    /// <summary>True for the profile this device is using now.</summary>
    [JsonPropertyName("is_active")] public bool IsActive { get; init; }
}

/// <summary>The people the calling paired app may switch to (the profiles its account is granted), the active one included.</summary>
public sealed class DeviceProfileListDto
{
    [JsonPropertyName("profiles")] public IReadOnlyList<DeviceProfileDto> Profiles { get; init; } = [];
}

/// <summary>A paired app switching person without re-pairing. The person's PIN is needed when they have one.</summary>
public sealed class SwitchDeviceProfileRequest
{
    [JsonPropertyName("profile_id")] public Guid ProfileId { get; init; }
    [JsonPropertyName("pin")] public string? Pin { get; init; }
}

/// <summary>
/// What a player can decode and report: version 1 is a fixed list the app carries; version 2 is what the player measured on
/// itself (playback-path spec D12). The Engine tolerates missing version 2 fields, so older apps keep their fixed lists.
/// </summary>
public sealed class ClientCapabilitiesDto
{
    /// <summary>1 for a fixed list, 2 when the player measured itself and fills the version 2 fields.</summary>
    [JsonPropertyName("schema_version")] public int SchemaVersion { get; init; } = 1;
    [JsonPropertyName("containers")] public IReadOnlyList<string> Containers { get; init; } = [];
    [JsonPropertyName("video_codecs")] public IReadOnlyList<string> VideoCodecs { get; init; } = [];
    [JsonPropertyName("audio_codecs")] public IReadOnlyList<string> AudioCodecs { get; init; } = [];
    [JsonPropertyName("subtitle_formats")] public IReadOnlyList<string> SubtitleFormats { get; init; } = [];
    [JsonPropertyName("protocols")] public IReadOnlyList<string> Protocols { get; init; } = ["https", "http-range"];
    [JsonPropertyName("max_width")] public int? MaxWidth { get; init; }
    [JsonPropertyName("max_height")] public int? MaxHeight { get; init; }
    [JsonPropertyName("max_bitrate_kbps")] public int? MaxBitrateKbps { get; init; }
    [JsonPropertyName("max_audio_channels")] public int? MaxAudioChannels { get; init; }
    [JsonPropertyName("supports_hdr")] public bool SupportsHdr { get; init; }
    [JsonPropertyName("supports_playback_speed")] public bool SupportsPlaybackSpeed { get; init; }
    [JsonPropertyName("supports_offline_downloads")] public bool SupportsOfflineDownloads { get; init; }

    /// <summary>Version 2. Video codecs the device decodes in hardware (for example <c>hevc</c>); empty when none or not measured.</summary>
    [JsonPropertyName("hardware_decode_video_codecs")] public IReadOnlyList<string> HardwareDecodeVideoCodecs { get; init; } = [];

    /// <summary>Version 2. Video codecs the device plays at 10 bits per color. Only read when <see cref="SchemaVersion"/> is 2 or more; a version 1 list means "not known".</summary>
    [JsonPropertyName("ten_bit_video_codecs")] public IReadOnlyList<string> TenBitVideoCodecs { get; init; } = [];

    /// <summary>
    /// Version 2. The picture ranges the screen can show: "hdr10", "hdr10+", "hlg" and "dolby-vision" (hdr-and-surround spec WP2). Only read when <see cref="SchemaVersion"/> is 2 or more.
    /// Empty with <see cref="SupportsHdr"/> set means an HDR screen that did not say which (read as HDR10 and HLG); empty without it means no HDR.
    /// </summary>
    [JsonPropertyName("hdr_formats")] public IReadOnlyList<string> HdrFormats { get; init; } = [];

    /// <summary>
    /// Limits the Engine learned from a failed start on this device (playback-path spec D13). The Engine owns this list: an app's own
    /// value is ignored when it reports, and an administrator clears it on the Devices page.
    /// </summary>
    [JsonPropertyName("learned_limits")] public IReadOnlyList<LearnedPlaybackLimitDto> LearnedLimits { get; init; } = [];

    /// <summary>
    /// The per-device "Video quality and devices" choices (playback-path spec D15). For a paired app the Engine owns this: an app's own
    /// value is ignored when it reports, and it changes through the video options action. The Dashboard's browser keeps its own in
    /// local storage and sends them with its report.
    /// </summary>
    [JsonPropertyName("video_options")] public DeviceVideoOptionsDto VideoOptions { get; init; } = new();
}

/// <summary>The per-device video playback choices (playback-path spec D15). Every value defaults to automatic.</summary>
public sealed class DeviceVideoOptionsDto
{
    /// <summary><c>auto</c> or a picture height cap such as <c>2160</c>, <c>1440</c>, <c>1080</c>, <c>720</c> or <c>480</c>.</summary>
    [JsonPropertyName("max_resolution")] public string MaxResolution { get; init; } = "auto";

    /// <summary><c>auto</c>, <c>on</c> or <c>off</c>. The player itself applies this; the Engine only keeps and serves it.</summary>
    [JsonPropertyName("hardware_decoding")] public string HardwareDecoding { get; init; } = "auto";

    /// <summary><c>auto</c>, <c>passthrough</c> or <c>stereo</c>.</summary>
    [JsonPropertyName("surround_sound")] public string SurroundSound { get; init; } = "auto";
}

/// <summary>One thing the Engine learned a device cannot play: a kind of file that failed in a rung (playback-path spec D13).</summary>
public sealed class LearnedPlaybackLimitDto
{
    /// <summary>Normalized video codec name, for example <c>hevc</c>.</summary>
    [JsonPropertyName("video_codec")] public string VideoCodec { get; init; } = string.Empty;

    /// <summary>The file's container, for example <c>mkv</c>.</summary>
    [JsonPropertyName("container")] public string Container { get; init; } = string.Empty;

    /// <summary>True when the failed file's picture is 10 bits per color.</summary>
    [JsonPropertyName("ten_bit")] public bool TenBit { get; init; }

    /// <summary>The rung that failed (one of the playback rungs); the next start uses a heavier one.</summary>
    [JsonPropertyName("failed_rung")] public string FailedRung { get; init; } = string.Empty;

    /// <summary>Plain words for the Devices page, for example "cannot play HEVC 10-bit MKV as it is".</summary>
    [JsonPropertyName("summary")] public string Summary { get; init; } = string.Empty;

    [JsonPropertyName("learned_at")] public DateTimeOffset LearnedAt { get; init; }
}

public sealed class TuvimaDiscoveryResponse
{
    [JsonPropertyName("product")] public string Product { get; init; } = "Tuvima Library";
    [JsonPropertyName("server_id")] public string ServerId { get; init; } = string.Empty;
    [JsonPropertyName("server_name")] public string ServerName { get; init; } = string.Empty;
    [JsonPropertyName("api_base_url")] public string ApiBaseUrl { get; init; } = string.Empty;
    [JsonPropertyName("supported_api_versions")] public IReadOnlyList<string> SupportedApiVersions { get; init; } = ["1"];
    [JsonPropertyName("device_authorization_endpoint")] public string DeviceAuthorizationEndpoint { get; init; } = "/api/v1/oauth/device_authorization";
    [JsonPropertyName("token_endpoint")] public string TokenEndpoint { get; init; } = "/api/v1/oauth/token";
    [JsonPropertyName("verification_uri")] public string VerificationUri { get; init; } = "/pair";
    /// <summary>
    /// Optional. The origin apps use away from home (for example <c>https://tuvima.example.com</c> or a Tailscale
    /// <c>https://host.tailnet.ts.net</c>), null when the owner has not set up a way in from the internet. The
    /// address the app was reached on is its home address, so it is not repeated here.
    /// </summary>
    [JsonPropertyName("outside_address")] public string? OutsideAddress { get; init; }
    [JsonPropertyName("capabilities")] public IReadOnlyList<string> Capabilities { get; init; } = ["browse", "search", "details", "artwork", "progress", "queues", "downloads", "playback"];
}
