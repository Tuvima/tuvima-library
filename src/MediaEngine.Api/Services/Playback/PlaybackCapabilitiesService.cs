using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using MediaEngine.Api.Security;
using MediaEngine.Application.Playback;
using MediaEngine.Application.Playback.MobileVersions;
using MediaEngine.Application.PlayerConveniences;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Playback;
using static MediaEngine.Application.Playback.PlaybackStreamFacts;

namespace MediaEngine.Api.Services.Playback;

public sealed class PlaybackCapabilitiesService
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mkv", ".webm", ".avi",
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".m4a", ".m4b", ".aac", ".flac", ".ogg", ".wav",
    };

    private readonly IMediaAssetRepository _assets;
    private readonly IFFmpegService _ffmpeg;
    private readonly IDatabaseConnection _db;
    private readonly PlaybackStateRepository _playbackState;
    private readonly IPlaybackSegmentRepository _segments;
    private readonly ITextTrackRepository _textTracks;
    private readonly AudiobookChapterTitleOverrideRepository _chapterTitleOverrides;
    private readonly IMediaTypeExtensionCatalog _extensionCatalog;
    private readonly IConfigurationLoader _configuration;
    private readonly AdaptiveHlsService _adaptiveHls;
    private readonly HlsAccessGrantService _hlsGrants;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ILogger<PlaybackCapabilitiesService> _logger;
    private readonly FilmVersionPlayback _filmVersions;
    private readonly ScrubPreviewCache? _scrubPreviews;

    public PlaybackCapabilitiesService(
        IMediaAssetRepository assets,
        IFFmpegService ffmpeg,
        IDatabaseConnection db,
        PlaybackStateRepository playbackState,
        IPlaybackSegmentRepository segments,
        ITextTrackRepository textTracks,
        AudiobookChapterTitleOverrideRepository chapterTitleOverrides,
        IMediaTypeExtensionCatalog extensionCatalog,
        IConfigurationLoader configuration,
        AdaptiveHlsService adaptiveHls,
        HlsAccessGrantService hlsGrants,
        IHttpContextAccessor httpContextAccessor,
        ILogger<PlaybackCapabilitiesService> logger,
        FilmVersionPlayback filmVersions,
        ScrubPreviewCache? scrubPreviews = null)
    {
        _filmVersions = filmVersions;
        _scrubPreviews = scrubPreviews;
        _assets = assets;
        _ffmpeg = ffmpeg;
        _db = db;
        _playbackState = playbackState;
        _segments = segments;
        _textTracks = textTracks;
        _chapterTitleOverrides = chapterTitleOverrides;
        _extensionCatalog = extensionCatalog;
        _configuration = configuration;
        _adaptiveHls = adaptiveHls;
        _hlsGrants = hlsGrants;
        _httpContextAccessor = httpContextAccessor;
        _logger = logger;
    }

    public async Task<PlaybackManifestDto?> BuildManifestAsync(
        Guid assetId,
        string? client,
        Guid? profileId = null,
        CancellationToken ct = default,
        PlaybackConnectionContextDto? connection = null,
        ClientCapabilitiesDto? negotiatedCapabilities = null,
        Guid? deviceId = null,
        bool forceAdaptive = false,
        PlaybackChoices? choices = null,
        int? burnSubtitleStream = null,
        double? startSeconds = null,
        bool describeOnly = false)
    {
        var asset = await _assets.FindByIdAsync(assetId, ct);
        if (asset is null)
        {
            return null;
        }

        var normalizedClient = NormalizeClient(client);
        // The person's and the device's "Video quality and devices" choices (playback-path spec D15); none means every option automatic.
        choices ??= PlaybackChoices.Automatic;
        var profile = ResolveProfile(normalizedClient, negotiatedCapabilities);
        // The device's Maximum resolution lowers the player's own limit, so every picture-size decision below uses the lower one.
        profile = profile with { MaxHeight = PlaybackChoiceRules.CapPlayerHeight(profile.MaxHeight, choices) };
        var extension = Path.GetExtension(asset.FilePathRoot);
        var mediaType = await ResolveMediaTypeAsync(asset, extension, ct);
        var warnings = new List<string>();
        connection = NormalizeConnection(connection);
        var sourceHash = BuildSourceHash(asset);

        // Ingestion owns inspection. Request-time playback consumes durable facts only.
        MediaProbeResult? probe = null;
        var preparationTimer = System.Diagnostics.Stopwatch.StartNew();
        var stored = await _playbackState.GetInspectionMetadataAsync(assetId, sourceHash, ct);
        if (!string.IsNullOrWhiteSpace(stored))
        {
            try { probe = JsonSerializer.Deserialize<MediaProbeResult>(stored); }
            catch (JsonException) { warnings.Add("Stored inspection needs an ingestion refresh."); }
        }
        if (probe is null)
        {
            warnings.Add("Technical inspection has not completed during ingestion.");
        }

        var directPlay = IsDirectPlaySupported(extension, profile, probe);
        var recommendedDelivery = GetRecommendedDelivery(mediaType, normalizedClient, directPlay);
        string? conversionReason = directPlay
            ? null
            : GetConversionReason(extension, profile, probe);

        var variants = await _playbackState.ListOfflineVariantsAsync(assetId, sourceHash, profileId, deviceId, ct);
        var chapters = await BuildChaptersAsync(assetId, probe, profileId, ct);
        var durationSeconds = ResolveManifestDurationSeconds(chapters, probe);
        var sourceBitrateKbps = (durationSeconds is > 0 && probe?.FileSizeBytes > 0 ? (int?)Math.Min(int.MaxValue, probe.FileSizeBytes * 8d / durationSeconds.Value / 1000d) : null);
        var technical = BuildTechnicalInfo(extension, probe, asset.FilePathRoot);
        var warningsBeforeChoices = warnings.Count;
        if (ShouldUseAdaptiveRemoteDelivery(
            mediaType,
            connection,
            technical.Height,
            sourceBitrateKbps,
            _configuration.LoadNetwork().Streaming,
            out var networkReason,
            out var networkCap))
        {
            recommendedDelivery = PlaybackDeliveryModes.Hls;
            conversionReason = networkReason;
            warnings.Add(networkReason);
        }

        // Video quality (or Quality on mobile data) caps the picture the same way a remote connection does; the lower cap wins.
        var isVideoFile = VideoExtensions.Contains(extension);
        if (isVideoFile && PlaybackChoiceRules.QualityCap(choices, connection, technical.Height) is { } qualityCap)
        {
            if (networkCap is null)
            {
                recommendedDelivery = PlaybackDeliveryModes.Hls;
                conversionReason = qualityCap.Reason;
                warnings.Add(qualityCap.Reason);
                networkCap = new NetworkCap(qualityCap.Height, null, OfferLowerQuality: false);
            }
            else
            {
                networkCap = networkCap with { MaxHeight = Math.Min(networkCap.MaxHeight ?? qualityCap.Height, qualityCap.Height) };
            }
        }

        // Allow HDR off: an HDR picture is converted (the encode tone-maps it) instead of being played or copied as it is.
        var hdrOffReason = isVideoFile && !choices.AllowHdr && PlaybackChoiceRules.IsHdr(probe)
            ? "HDR is turned off for this profile, so the picture is converted"
            : null;
        if (hdrOffReason is not null && networkCap is null)
        {
            recommendedDelivery = PlaybackDeliveryModes.Hls;
            conversionReason = hdrOffReason;
            warnings.Add(hdrOffReason);
        }

        // A screen that cannot show the picture's HDR range gets the colours converted to SDR (hdr-and-surround spec D2): HDR off for the profile
        // converts them whatever the screen shows, and a screen that did not measure itself is never assumed to lack HDR.
        var toneMap = !isVideoFile ? null
            : choices.AllowHdr ? HdrScreen.Need(probe, negotiatedCapabilities) : HdrScreen.TurnedOff(probe);
        if (toneMap is { TurnedOff: false } && networkCap is null)
        {
            recommendedDelivery = PlaybackDeliveryModes.Hls;
            conversionReason = toneMap.Reason(profile.DisplayName);
        }

        // A viewer's browser cannot switch audio tracks of a direct-play file, so the player asks for the adaptive stream, which carries
        // every audio track as a selectable rendition (video-player-controls-and-bookmarks D10).
        var forceStreamableCopy = false;
        if (forceAdaptive && recommendedDelivery != PlaybackDeliveryModes.Hls
            && !mediaType.Equals("Books", StringComparison.OrdinalIgnoreCase) && !mediaType.Equals("Comics", StringComparison.OrdinalIgnoreCase))
        {
            recommendedDelivery = PlaybackDeliveryModes.Hls;
            forceStreamableCopy = true;
            conversionReason ??= "The viewer chose an audio track the browser cannot switch itself.";
        }

        // Convert only when needed off: a video the player could play as it is gets a prepared (copied) stream instead.
        string? streamableCopyReason = null;
        if (!choices.ConvertOnlyWhenNeeded && !forceStreamableCopy && recommendedDelivery != PlaybackDeliveryModes.Hls && isVideoFile)
        {
            recommendedDelivery = PlaybackDeliveryModes.Hls;
            forceStreamableCopy = true;
            streamableCopyReason = "Convert only when needed is off for this profile";
            conversionReason ??= streamableCopyReason;
        }

        // The ladder decides the lightest way to play this title (playback-path D1 to D3); direct play is the first rung.
        PlaybackDecision? decision = null;
        if (VideoExtensions.Contains(extension) && probe?.Height is > 0 && recommendedDelivery is PlaybackDeliveryModes.DirectStream or PlaybackDeliveryModes.Hls)
        {
            // What the player measured about itself and what it failed on before decide the rung (playback-path D12, D13).
            var learnedMinimum = negotiatedCapabilities is null
                ? null
                : LearnedPlaybackLimits.MinimumRung(negotiatedCapabilities.LearnedLimits, extension, probe);
            var tenBitCodecs = negotiatedCapabilities is { SchemaVersion: >= 2 } ? negotiatedCapabilities.TenBitVideoCodecs : null;
            decision = PlaybackLadder.Decide(new PlaybackLadderInput(
                extension, profile, probe, forceStreamableCopy, networkCap is not null || hdrOffReason is not null,
                networkCap is not null ? conversionReason : hdrOffReason, learnedMinimum, tenBitCodecs,
                choices.StereoOnly, streamableCopyReason, negotiatedCapabilities?.MaxAudioChannels, toneMap));
            recommendedDelivery = decision.Rung == PlaybackRungs.Direct ? PlaybackDeliveryModes.DirectStream : PlaybackDeliveryModes.Hls;
        }

        // A picture subtitle the viewer chose is burned into the video, which needs the picture re-encoded: no direct play, no copying (issue 1058).
        var burn = burnSubtitleStream is { } wantedStream && probe?.SubtitleStreams.FirstOrDefault(stream => stream.StreamIndex == wantedStream && stream.IsPicture) is not null
            ? burnSubtitleStream
            : null;

        // A film with a ready version the device and connection can use streams that before any live conversion (mobile-versions-of-films D17,
        // D18). A picture subtitle to burn in or an audio track the version does not hold needs the original, so those keep the ladder's answer.
        FilmVersionPlan? versionPlan = null;
        if (isVideoFile && burn is null && !forceAdaptive && mediaType.Equals("Movies", StringComparison.OrdinalIgnoreCase))
        {
            versionPlan = await _filmVersions.PlanAsync(new FilmVersionRequest(
                assetId, profileId, profile, probe, asset.FilePathRoot, choices, connection, negotiatedCapabilities,
                OriginalPlaysWithoutPictureEncode: decision is { } ladderAnswer && ladderAnswer.Rung != PlaybackRungs.EncodePicture,
                MaxHeight: networkCap?.MaxHeight, MaxBitrateKbps: networkCap?.MaxBitrateKbps,
                PreferStream: !choices.ConvertOnlyWhenNeeded, Record: !describeOnly), ct);
        }

        if (versionPlan is not null)
        {
            // The reasons the live conversion would have had (a remote cap, HDR off, a screen without HDR) no longer apply to this start.
            warnings.RemoveRange(warningsBeforeChoices, warnings.Count - warningsBeforeChoices);
            conversionReason = versionPlan.Reason;
            decision = versionPlan.Delivery == FilmVersionDelivery.DirectFile
                ? new PlaybackDecision(PlaybackRungs.Direct, versionPlan.Reason, CopyVideo: false, [], "film-version")
                : new PlaybackDecision(PlaybackRungs.Repackage, versionPlan.Reason, CopyVideo: true, FilmVersionRules.CopyAudioFor(profile), "film-version");
            recommendedDelivery = versionPlan.Delivery == FilmVersionDelivery.DirectFile ? PlaybackDeliveryModes.DirectStream : PlaybackDeliveryModes.Hls;
        }

        if (burn is not null && isVideoFile)
        {
            decision = new PlaybackDecision(PlaybackRungs.EncodePicture, "A picture subtitle was chosen, so it is burned into the video", false,
                decision?.CopyAudioCodecs ?? [], "burn-subtitle", decision?.AudioConversionPlan, decision?.ToneMap);
            recommendedDelivery = PlaybackDeliveryModes.Hls;
            conversionReason = "A picture subtitle was chosen, so it is burned into the video";
        }

        // One line for every playback decision, so a stream that behaves oddly can be explained from the log (issue 1053): what the file is,
        // what the player was told to do and why.
        _logger.LogInformation(
            "Play decision for asset {AssetId}: {Delivery}, rung {Rung}, because {Code}; file {Extension} video {VideoCodec} {Height}p {HdrFormat} audio {AudioCodec}; picture subtitle burned: {Burned}; colours converted for the screen: {ToneMap}",
            assetId, recommendedDelivery, decision?.Rung ?? "none", decision?.Code ?? "no ladder", extension.TrimStart('.'),
            probe?.VideoCodec ?? "none", probe?.Height ?? 0, MediaFormatDetection.HdrFormatOf(probe) ?? "unknown range", probe?.AudioCodec ?? "none", burn is not null,
            decision?.ToneMap?.Describe ?? "no");

        // The film's own sound, then any audio files that sit beside the video with its name (spec player-conveniences D7).
        var audioTracks = WithExternalAudio(BuildAudioTracks(probe), probe, asset.FilePathRoot);
        string? hlsUrl = null;
        string? hlsStatus = null;
        DateTimeOffset? hlsExpiresAt = null;
        PlaybackPathDto? playbackPath = decision is { Rung: PlaybackRungs.Direct } ? PlaybackPathBuilder.ForDirect(decision) : null;
        var resume = NormalizeResumePosition(await LoadResumeAsync(assetId, profileId, ct), durationSeconds);
        double? streamStartSeconds = null;
        // A read that only describes the title (the player asking again while subtitles are being read out of the file, the Engine's own player
        // state, chapter lists) never starts or looks at a conversion. Only the player's own request for a manifest starts one: a second
        // start made without what the browser reported chose another method and replaced the viewer's conversion every few seconds
        // (issues 1475, 1476, 1479).
        if (recommendedDelivery == PlaybackDeliveryModes.Hls && !describeOnly)
        {
            if (!_ffmpeg.HardwareCapabilities.AdaptiveHlsReady)
            {
                hlsStatus = "unavailable";
                warnings.Add("Adaptive delivery is unavailable because FFmpeg lacks a required HLS, H.264, or AAC capability.");
            }
            else
            {
                var streamDecision = decision ?? new PlaybackDecision(PlaybackRungs.EncodePicture, conversionReason ?? "The player needs a prepared stream", false, []);
                var maxHeight = profile.MaxHeight;
                // A player that already failed on the picture encode for this kind of file gets a smaller picture next time (issue 1181).
                if (streamDecision.Rung == PlaybackRungs.EncodePicture && negotiatedCapabilities is not null
                    && LearnedPlaybackLimits.EncodeFailedBefore(negotiatedCapabilities.LearnedLimits, extension, probe))
                {
                    maxHeight = maxHeight is { } ownHeight
                        ? Math.Min(ownHeight, LearnedPlaybackLimits.FallbackEncodeHeight)
                        : LearnedPlaybackLimits.FallbackEncodeHeight;
                }
                if (networkCap?.MaxHeight is { } cappedHeight)
                {
                    maxHeight = maxHeight is { } own ? Math.Min(own, cappedHeight) : cappedHeight;
                }
                // A converted film starts where the viewer is going (seek-past-prepared-stream D1): the point they asked for, or where they left off
                // when none was asked for. A start inside the first segment is the beginning.
                var plan = new HlsStartPlan(streamDecision, maxHeight, networkCap?.MaxBitrateKbps, networkCap?.OfferLowerQuality ?? false, burn is null ? null : probe!.SubtitleStreams.OrderBy(stream => stream.StreamIndex).ToList().FindIndex(stream => stream.StreamIndex == burn), burn,
                    StreamStartFor(startSeconds ?? resume?.PositionSeconds, durationSeconds, _configuration.LoadTranscoding().AdaptiveHls.SegmentSeconds),
                    profileId is null && deviceId is null ? null : $"{profileId:D}:{deviceId:D}");
                if (versionPlan is not null)
                {
                    // The pictures are cut as they are, so the limits of a live conversion mean nothing to this stream and it can be shared by every device.
                    plan = plan with { MaxHeight = null, MaxBitrateKbps = null, OfferLowerQuality = false, Versions = versionPlan.Streams };
                }
                streamStartSeconds = plan.StartSeconds > 0 ? plan.StartSeconds : null;
                var preparation = await _adaptiveHls.EnsurePackageAsync(assetId, sourceHash, audioTracks, ct, plan);
                hlsStatus = preparation.Status;
                playbackPath = PlaybackPathBuilder.ForStream(streamDecision, preparation.Status, preparation.Run, preparation.Error);
                if (preparation.Status is "ready" or "streaming")
                {
                    var request = _httpContextAccessor.HttpContext;
                    var authority = request is null
                        ? null
                        : await request.RequestServices.GetRequiredService<IRequestAuthorityResolver>()
                            .ResolveAsync(request, ct).ConfigureAwait(false);
                    if (authority is null)
                    {
                        hlsStatus = "unavailable";
                        warnings.Add("Adaptive playback requires a live request authority.");
                    }
                    else
                    {
                        var tokenId = ClaimGuid(request!.User, TuvimaClaimTypes.TokenId);
                        var scopes = request.User.FindAll(TuvimaClaimTypes.Scope)
                            .Select(claim => claim.Value)
                            .ToArray();
                        var grant = _hlsGrants.Create(assetId, preparation.PackageId, authority, tokenId, scopes);
                        hlsExpiresAt = grant.ExpiresAt;
                        hlsUrl = $"/stream/hls/{Uri.EscapeDataString(grant.Value)}/{preparation.PackageId:D}/master.m3u8";
                    }
                }
                else if (preparation.Status == "preparing")
                {
                    warnings.Add("Adaptive playback is being prepared. Retry playback when preparation completes.");
                }
                else
                {
                    warnings.Add(string.IsNullOrWhiteSpace(preparation.Error)
                        ? "Adaptive playback preparation failed."
                        : $"Adaptive playback preparation failed: {preparation.Error}");
                }
            }
        }

        var (subtitleTracks, subtitlesPreparing) = await BuildSubtitleTracksAsync(assetId, probe, ct);
        _logger.LogDebug("Manifest for {AssetId} in {ElapsedMs} ms, delivery {Delivery}, HLS {HlsStatus}, describe only {DescribeOnly}, embedded streams {StreamCount}, extracting {Extracting}",
            assetId, preparationTimer.ElapsedMilliseconds, recommendedDelivery, hlsStatus, describeOnly, probe?.SubtitleStreams.Count, subtitlesPreparing);
        return new PlaybackManifestDto
        {
            DurationSeconds = durationSeconds,
            StreamStartSeconds = streamStartSeconds,
            AssetId = assetId,
            IsVault = IsVaultAsset(assetId),
            Client = normalizedClient,
            MediaType = mediaType,
            SourceExtension = extension,
            RecommendedDelivery = recommendedDelivery,
            DirectPlaySupported = directPlay || versionPlan is { Delivery: FilmVersionDelivery.DirectFile },
            DirectStreamUrl = versionPlan is { Delivery: FilmVersionDelivery.DirectFile } direct
                ? $"/stream/{assetId}/version/{direct.ChosenLabel}"
                : $"/stream/{assetId}",
            HlsUrl = hlsUrl,
            HlsStatus = hlsStatus,
            HlsExpiresAt = hlsExpiresAt,
            Profile = profile,
            AudioTracks = audioTracks,
            SubtitleTracks = subtitleTracks,
            SubtitlesPreparing = subtitlesPreparing,
            SubtitleIssue = probe is null ? "InspectionPending"
                : !subtitlesPreparing && probe.SubtitleStreams.Count > subtitleTracks.Count ? "ExtractionFailed" : null,
            Chapters = chapters,
            TrackGainDb = probe?.TrackGainDb,
            AlbumGainDb = probe?.AlbumGainDb,
            OfflineVariants = variants,
            Resume = resume,
            Segments = (await _segments.ListByAssetAsync(assetId, ct)).Select(ToSegmentDto).ToList(),
            Technical = technical,
            Warnings = warnings,
            ConversionReason = conversionReason,
            SourceBitrateKbps = sourceBitrateKbps,
            Connection = connection,
            ScrubPreviewIndexUrl = ScrubPreviewIndexUrlFor(assetId, extension),
            PlaybackPath = playbackPath,
        };
    }

    /// <summary>
    /// The stored technical facts of a title's file (its extension and inspection), for turning a player's failure report into the kind
    /// of file to remember. Null when the asset is unknown; the facts are null when ingestion has not inspected the file.
    /// </summary>
    public async Task<(string Extension, MediaProbeResult? Probe)?> GetStoredFileFactsAsync(Guid assetId, CancellationToken ct = default)
    {
        var asset = await _assets.FindByIdAsync(assetId, ct).ConfigureAwait(false);
        if (asset is null)
        {
            return null;
        }

        var stored = await _playbackState.GetInspectionMetadataAsync(assetId, BuildSourceHash(asset), ct).ConfigureAwait(false);
        MediaProbeResult? probe = null;
        if (!string.IsNullOrWhiteSpace(stored))
        {
            try { probe = JsonSerializer.Deserialize<MediaProbeResult>(stored); }
            catch (JsonException) { probe = null; }
        }

        return (Path.GetExtension(asset.FilePathRoot), probe);
    }

    /// <summary>The address of the file's scrub-preview index, only for a video that has a complete set and while the switch is on.</summary>
    private string? ScrubPreviewIndexUrlFor(Guid assetId, string extension) =>
        _scrubPreviews is not null
        && VideoExtensions.Contains(extension)
        && _configuration.LoadTranscoding().ScrubPreviews.Enabled
        && _scrubPreviews.TryReadComplete(assetId) is not null
            ? $"/stream/{assetId:D}/scrub/{ScrubPreviewCache.IndexFileName}"
            : null;

    private static Guid? ClaimGuid(ClaimsPrincipal principal, string claimType) =>
        Guid.TryParse(principal.FindFirstValue(claimType), out var value) && value != Guid.Empty
            ? value
            : null;

    /// <summary>
    /// What a cast session needs to know about a title, from the durable inspection facts only (no request authority, no HLS
    /// grant): whether the file can be sent as it is to the cast receiver, its audio tracks (for the HLS package), its length
    /// and where the person left off. The caller decides what to do with it; this never mints a grant of any kind.
    /// </summary>
    public async Task<CastMediaPlan?> PlanCastAsync(Guid assetId, Guid? profileId, CancellationToken ct = default)
    {
        var asset = await _assets.FindByIdAsync(assetId, ct).ConfigureAwait(false);
        if (asset is null)
        {
            return null;
        }

        var extension = Path.GetExtension(asset.FilePathRoot);
        var mediaType = await ResolveMediaTypeAsync(asset, extension, ct).ConfigureAwait(false);
        var sourceHash = BuildSourceHash(asset);
        MediaProbeResult? probe = null;
        var stored = await _playbackState.GetInspectionMetadataAsync(assetId, sourceHash, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(stored))
        {
            try { probe = JsonSerializer.Deserialize<MediaProbeResult>(stored); }
            catch (JsonException) { probe = null; }
        }

        var directPlay = probe is not null && IsDirectPlaySupported(extension, ProfileFor("cast"), probe);
        var duration = probe?.Duration.TotalSeconds is > 0 ? probe.Duration.TotalSeconds : (double?)null;
        var resume = NormalizeResumePosition(await LoadResumeAsync(assetId, profileId, ct).ConfigureAwait(false), duration);
        return new CastMediaPlan(
            asset,
            mediaType,
            extension,
            sourceHash,
            VideoExtensions.Contains(extension),
            probe is not null,
            directPlay,
            BuildAudioTracks(probe),
            duration,
            resume?.PositionSeconds,
            AudioExtensions.Contains(extension),
            IsVaultAsset(assetId));
    }

    /// <summary>
    /// A paired device's stored capabilities decide its profile; the keyed profiles in <see cref="ProfileFor"/> are only
    /// for callers with no stored capabilities (unpaired or legacy callers).
    /// </summary>
    internal static PlaybackProfileDto ResolveProfile(string normalizedClient, ClientCapabilitiesDto? negotiatedCapabilities) =>
        negotiatedCapabilities is null
            ? ProfileFor(normalizedClient)
            : ProfileForCapabilities(normalizedClient, negotiatedCapabilities);

    private static PlaybackProfileDto ProfileForCapabilities(string client, ClientCapabilitiesDto capabilities) => new()
    {
        Key = client,
        DisplayName = client,
        PreferredDelivery = PlaybackDeliveryModes.DirectStream,
        SupportedContainers = capabilities.Containers,
        SupportedVideoCodecs = capabilities.VideoCodecs,
        SupportedAudioCodecs = capabilities.AudioCodecs,
        SupportedSubtitleFormats = capabilities.SubtitleFormats,
        MaxHeight = capabilities.MaxHeight,
        MaxBitrateKbps = capabilities.MaxBitrateKbps,
        SupportsPlaybackSpeed = capabilities.SupportsPlaybackSpeed,
        SupportsAlternateAudio = capabilities.MaxAudioChannels is > 1,
        SupportsSubtitles = capabilities.SubtitleFormats.Count > 0,
        SupportsOfflineDownloads = capabilities.SupportsOfflineDownloads,
    };

    private static PlaybackConnectionContextDto NormalizeConnection(PlaybackConnectionContextDto? connection)
    {
        if (connection is null || !PlaybackConnectionPaths.IsKnown(connection.ConnectionPath))
        {
            return new PlaybackConnectionContextDto();
        }

        return connection with
        {
            RemoteConnectivityProvider = string.IsNullOrWhiteSpace(connection.RemoteConnectivityProvider)
                ? null
                : connection.RemoteConnectivityProvider.Trim(),
            EstimatedBandwidthMbps = connection.EstimatedBandwidthMbps is > 0
                ? Math.Min(connection.EstimatedBandwidthMbps.Value, 100_000)
                : null,
            LatencyMs = connection.LatencyMs is >= 0
                ? Math.Min(connection.LatencyMs.Value, 120_000)
                : null,
        };
    }

    /// <summary>What a remote or slow connection allows: the tallest picture, the most video bitrate, and whether a second lower quality is needed.</summary>
    private sealed record NetworkCap(int? MaxHeight, int? MaxBitrateKbps, bool OfferLowerQuality);

    private static bool ShouldUseAdaptiveRemoteDelivery(
        string mediaType,
        PlaybackConnectionContextDto connection,
        int? sourceHeight,
        int? sourceBitrateKbps,
        NetworkStreamingSettings settings,
        out string reason,
        out NetworkCap? cap)
    {
        reason = string.Empty;
        cap = null;
        if (mediaType.Equals("Books", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("Comics", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (connection.ConnectionPath == PlaybackConnectionPaths.Local)
        {
            // At home nothing is capped by a setting, but a link the player itself measured as too slow for the file (weak Wi-Fi, a
            // powerline adapter) still gets a picture it can carry, instead of pausing again and again at full size (issue 1489).
            if (sourceBitrateKbps.HasValue && connection.EstimatedBandwidthMbps is > 0 and var measuredMbps
                && sourceBitrateKbps.Value > measuredMbps * 800d)
            {
                reason = $"This connection is slower than the video ({measuredMbps:0.#} Mbps), so a smaller picture is sent.";
                cap = new NetworkCap(null, (int)(measuredMbps * 800d), OfferLowerQuality: false);
                return true;
            }

            return false;
        }

        if (settings.RemoteQuality == RemoteStreamingQualities.Original)
        {
            return false;
        }

        var maxHeight = settings.RemoteQuality switch
        {
            RemoteStreamingQualities.Hd1080 => 1080,
            RemoteStreamingQualities.Hd720 => 720,
            RemoteStreamingQualities.DataSaver => 480,
            _ => (int?)null,
        };
        if (maxHeight.HasValue && sourceHeight > maxHeight.Value)
        {
            reason = $"Remote streaming quality is capped at {maxHeight.Value}p for this connection.";
            cap = new NetworkCap(maxHeight.Value, null, OfferLowerQuality: true);
            return true;
        }

        var estimatedMbps = connection.EstimatedBandwidthMbps;
        if (settings.UploadProtectionEnabled && estimatedMbps.HasValue)
        {
            estimatedMbps = Math.Max(0.5d, estimatedMbps.Value - settings.ReservedUploadMbps);
        }

        if (sourceBitrateKbps.HasValue && estimatedMbps.HasValue
            && sourceBitrateKbps.Value > estimatedMbps.Value * 800d)
        {
            reason = $"The source bitrate exceeds the protected remote bandwidth budget ({estimatedMbps.Value:0.#} Mbps).";
            cap = new NetworkCap(null, (int)(estimatedMbps.Value * 800d), OfferLowerQuality: true);
            return true;
        }

        if (settings.RemoteQuality == RemoteStreamingQualities.DataSaver && sourceBitrateKbps is > 2_000)
        {
            reason = "Data Saver is enabled for remote streaming.";
            cap = new NetworkCap(480, null, OfferLowerQuality: false);
            return true;
        }

        return false;
    }

    public async Task<EncodeJobDto?> QueueEncodeAsync(
        Guid assetId,
        QueueEncodeRequestDto request,
        Guid? ownerProfileId = null,
        Guid? ownerDeviceId = null,
        CancellationToken ct = default)
    {
        var asset = await _assets.FindByIdAsync(assetId, ct);
        if (asset is null)
        {
            return null;
        }

        // The two retired film keys become "mobile" here, the one place a request's key is mapped.
        var profileKey = string.IsNullOrWhiteSpace(request.ProfileKey)
            ? EncodeProfiles.Mobile
            : EncodeProfiles.Normalize(request.ProfileKey);

        var job = await _playbackState.QueueEncodeJobAsync(
            assetId,
            profileKey,
            BuildSourceHash(asset),
            request.ScheduledFor,
            ownerProfileId,
            ownerDeviceId,
            ct);
        if (profileKey != EncodeProfiles.Mobile || job.Status is not (EncodeJobStatuses.Queued or EncodeJobStatuses.Scheduled))
        {
            return job;
        }

        // A film that has its own Mobile version hands that out instead of converting it a second time: ready now, the download is complete at once;
        // still being made, it stays queued (the app shows it as preparing) and the queue hands it out the moment the version is ready.
        var handedOut = await _playbackState.CompleteJobsFromReadyFilmVersionsAsync(job.Id, ct);
        if (handedOut.Count == 0)
        {
            await _filmVersions.AskForMobileNowAsync(assetId, ct);
            return job;
        }

        // The version counts as used when the phone really downloads it (NoteOfflineDownloadAsync), not when it is handed out.
        return (await _playbackState.ListEncodeJobsAsync(ownerProfileId, ownerDeviceId, ct)).FirstOrDefault(listed => listed.Id == job.Id) ?? job;
    }

    /// <summary>A prepared copy was downloaded: when it is a film's version, that version counts as used (clean-up leaves recently used copies alone).</summary>
    public Task NoteOfflineDownloadAsync(string outputPath, CancellationToken ct = default) =>
        _filmVersions.NoteDownloadedAsync(outputPath, ct);

    public Task<IReadOnlyList<EncodeJobDto>> ListEncodeJobsAsync(
        Guid? ownerProfileId = null,
        Guid? ownerDeviceId = null,
        CancellationToken ct = default) =>
        _playbackState.ListEncodeJobsAsync(ownerProfileId, ownerDeviceId, ct);

    public Task<bool> CancelEncodeJobAsync(
        Guid jobId,
        Guid? ownerProfileId = null,
        Guid? ownerDeviceId = null,
        CancellationToken ct = default) =>
        _playbackState.CancelEncodeJobAsync(jobId, ownerProfileId, ownerDeviceId, ct);

    public async Task<PlaybackDiagnosticsDto> GetDiagnosticsAsync(CancellationToken ct = default)
    {
        var activeJobs = await _playbackState.ListActiveEncodeJobsAsync(ct);
        var warnings = new List<string>();
        string? ffmpegVersion = null;
        if (!_ffmpeg.IsAvailable)
        {
            warnings.Add("FFmpeg is not available. Direct file streaming can work, but HLS, transcoding, thumbnails, and offline variants cannot be generated.");
        }
        else
        {
            try
            {
                var versionResult = await _ffmpeg.RunAsync("-version", ct).ConfigureAwait(false);
                ffmpegVersion = versionResult.Output
                    .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings.Add($"FFmpeg was located but its version probe failed: {ex.Message}");
            }
            if (!_ffmpeg.HardwareCapabilities.AdaptiveHlsReady)
            {
                warnings.Add("FFmpeg is present but does not provide every HLS, H.264, and AAC capability required for adaptive delivery.");
            }
        }

        return new PlaybackDiagnosticsDto
        {
            FFmpegAvailable = _ffmpeg.IsAvailable,
            FFmpegVersion = ffmpegVersion,
            HlsMuxerAvailable = _ffmpeg.HardwareCapabilities.HasHlsMuxer,
            H264EncoderAvailable = _ffmpeg.HardwareCapabilities.HasH264Encoder,
            AacEncoderAvailable = _ffmpeg.HardwareCapabilities.HasAacEncoder,
            WebVttEncoderAvailable = _ffmpeg.HardwareCapabilities.HasWebVttEncoder,
            PreferredHardwareEncoder = _ffmpeg.HardwareCapabilities.PreferredEncoder,
            ActiveJobs = activeJobs,
            Warnings = warnings,
        };
    }

    public Task<OfflineVariantFile?> GetOfflineVariantFileAsync(
        Guid assetId,
        Guid variantId,
        Guid? ownerProfileId = null,
        Guid? ownerDeviceId = null,
        CancellationToken ct = default) =>
        _playbackState.GetOfflineVariantFileAsync(assetId, variantId, ownerProfileId, ownerDeviceId, ct);

    /// <summary>
    /// True when the file sits in a Vault library. The manifest tells the player so it can show a generic title in the browser
    /// tab and in the phone or computer's media controls, and keep the Vault mode idle timer alive while the video plays (Videos spec D33).
    /// </summary>
    private bool IsVaultAsset(Guid assetId)
    {
        using var conn = _db.CreateConnection();
        return PlaybackManifestReadRepository.IsVaultAsset(conn, assetId);
    }

    private async Task<string> ResolveMediaTypeAsync(MediaAsset asset, string extension, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var mediaType = PlaybackManifestReadRepository.QueryMediaType(conn, asset.Id);

        if (!string.IsNullOrWhiteSpace(mediaType))
        {
            return mediaType;
        }

        return _extensionCatalog.ResolveMediaTypeFromExtension(extension).ToString();
    }

    /// <summary>
    /// Resume is per profile: <c>user_states</c> is keyed by (profile, asset), so a shared asset never resumes from another
    /// profile's position. With no active profile there is nothing to resume.
    /// </summary>
    private async Task<PlaybackResumeDto?> LoadResumeAsync(Guid assetId, Guid? profileId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (profileId is not { } activeProfileId || activeProfileId == Guid.Empty)
        {
            return null;
        }

        using var conn = _db.CreateConnection();
        var row = PlaybackManifestReadRepository.QueryResume(conn, activeProfileId, assetId);

        await Task.CompletedTask;
        if (row is null)
        {
            return null;
        }

        return new PlaybackResumeDto
        {
            ProgressPct = row.ProgressPct,
            PositionSeconds = TryGetPositionSeconds(row.ExtendedProperties),
            LastAccessed = DateTimeOffset.TryParse(row.LastAccessed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed
                : null,
        };
    }

    private static double? ResolveManifestDurationSeconds(
        IReadOnlyList<PlaybackChapterDto> chapters,
        MediaProbeResult? probe)
    {
        var chapterEnd = chapters
            .Where(chapter => chapter.EndSeconds is > 0)
            .Select(chapter => chapter.EndSeconds!.Value)
            .DefaultIfEmpty()
            .Max();
        if (chapterEnd > 0)
        {
            return chapterEnd;
        }

        return probe?.Duration.TotalSeconds is > 0
            ? probe.Duration.TotalSeconds
            : null;
    }

    /// <summary>
    /// The second a converted stream starts at: the wanted point rounded down to a whole segment, never inside the last segment of the film.
    /// Zero (convert from the beginning) for no wanted point or one inside the first segment.
    /// </summary>
    internal static double StreamStartFor(double? wantedSeconds, double? durationSeconds, int segmentSeconds)
    {
        if (wantedSeconds is not { } wanted || !double.IsFinite(wanted) || segmentSeconds <= 0)
        {
            return 0;
        }

        var latest = durationSeconds is > 0 ? Math.Max(0, durationSeconds.Value - segmentSeconds) : wanted;
        var start = Math.Floor(Math.Min(Math.Max(0, wanted), latest) / segmentSeconds) * segmentSeconds;
        return start < segmentSeconds ? 0 : start;
    }

    private static PlaybackResumeDto? NormalizeResumePosition(PlaybackResumeDto? resume, double? durationSeconds)
    {
        if (resume is null)
        {
            return null;
        }

        var duration = durationSeconds is > 0 ? durationSeconds.Value : (double?)null;
        var progress = Math.Clamp(resume.ProgressPct, 0, 100);
        var position = resume.PositionSeconds;
        if (!position.HasValue && progress is > 0 and < 100 && duration.HasValue)
        {
            position = duration.Value * progress / 100d;
        }

        if (position.HasValue)
        {
            position = duration.HasValue
                ? Math.Clamp(position.Value, 0, duration.Value)
                : Math.Max(0, position.Value);

            if (duration.HasValue && progress <= 0)
            {
                progress = Math.Clamp(position.Value / duration.Value * 100d, 0, 100);
            }
        }

        return resume with
        {
            PositionSeconds = position,
            ProgressPct = progress,
        };
    }

    private static double? TryGetPositionSeconds(string? extendedProperties)
    {
        if (string.IsNullOrWhiteSpace(extendedProperties))
        {
            return null;
        }

        try
        {
            var properties = JsonSerializer.Deserialize<Dictionary<string, string>>(extendedProperties);
            if (properties is not null
                && properties.TryGetValue("position_seconds", out var position)
                && double.TryParse(position, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
            {
                return seconds;
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    private static string BuildSourceHash(MediaAsset asset) => asset.ContentHash;

    private static bool IsDirectPlaySupported(string extension, PlaybackProfileDto profile, MediaProbeResult? probe)
    {
        var container = extension.TrimStart('.').ToLowerInvariant();
        if (!profile.SupportedContainers.Contains(container, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        var videoCodec = NormalizeCodecName(probe?.VideoCodec);
        var audioCodec = NormalizeCodecName(probe?.AudioCodec);
        var height = probe?.Height;

        if (!string.IsNullOrWhiteSpace(videoCodec)
            && profile.SupportedVideoCodecs.Count > 0
            && !profile.SupportedVideoCodecs.Contains(videoCodec, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(audioCodec)
            && profile.SupportedAudioCodecs.Count > 0
            && !profile.SupportedAudioCodecs.Contains(audioCodec, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (profile.MaxHeight.HasValue && height > profile.MaxHeight.Value)
        {
            return false;
        }

        return true;
    }

    private static string GetRecommendedDelivery(string mediaType, string client, bool directPlay)
    {
        if (mediaType.Equals("Books", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("Comics", StringComparison.OrdinalIgnoreCase))
        {
            return PlaybackDeliveryModes.Reader;
        }

        if (client.Equals("mobile-download", StringComparison.OrdinalIgnoreCase))
        {
            return PlaybackDeliveryModes.OfflineVariant;
        }

        return directPlay ? PlaybackDeliveryModes.DirectStream : PlaybackDeliveryModes.Hls;
    }

    private static string GetConversionReason(string extension, PlaybackProfileDto profile, MediaProbeResult? probe)
    {
        var container = extension.TrimStart('.').ToLowerInvariant();
        var videoCodec = NormalizeCodecName(probe?.VideoCodec);
        var audioCodec = NormalizeCodecName(probe?.AudioCodec);
        var height = probe?.Height;

        if (!profile.SupportedContainers.Contains(container, StringComparer.OrdinalIgnoreCase))
        {
            return $"{profile.DisplayName} does not direct-play .{container} containers.";
        }

        if (!string.IsNullOrWhiteSpace(videoCodec)
            && !profile.SupportedVideoCodecs.Contains(videoCodec, StringComparer.OrdinalIgnoreCase))
        {
            return $"{profile.DisplayName} does not direct-play {videoCodec} video.";
        }

        if (!string.IsNullOrWhiteSpace(audioCodec)
            && !profile.SupportedAudioCodecs.Contains(audioCodec, StringComparer.OrdinalIgnoreCase))
        {
            return $"{profile.DisplayName} does not direct-play {audioCodec} audio.";
        }

        if (profile.MaxHeight.HasValue && height > profile.MaxHeight.Value)
        {
            return $"{profile.DisplayName} profile is capped at {profile.MaxHeight.Value}p.";
        }

        return "The client profile requires a compatible HLS or offline variant.";
    }

    internal static IReadOnlyList<PlaybackTrackDto> BuildAudioTracks(MediaProbeResult? probe)
    {
        if (probe?.AudioStreams.Count > 0)
        {
            // The probe records the channel layout and bitrate of the first sound track only (its per-stream list carries the format, language and
            // default flag), so those two facts go on the first track and the others stay without them rather than borrow a guess. The panel then
            // tells two tracks of the same format apart by "5.1" or the bitrate when it has them.
            return probe.AudioStreams.Select(s => new PlaybackTrackDto
            {
                Index = s.Index,
                Kind = "audio",
                Language = s.Language,
                Codec = s.Codec,
                // A name the file gives the track ("Director's Commentary") is kept, so the player can tell what it is for.
                DisplayName = !string.IsNullOrWhiteSpace(s.Title) ? s.Title : string.IsNullOrWhiteSpace(s.Language) ? $"Audio {s.Index + 1}" : $"Audio ({s.Language})",
                Role = TrackNaming.RoleOf(s.Title, s.IsCommentary, s.IsDescriptive),
                Key = $"a:{s.Index}",
                Channels = s.Channels is > 0 ? s.Channels : s.Index == 0 && probe.Channels is > 0 ? probe.Channels : null,
                IsDefault = s.IsDefault,
                BitrateKbps = s.Index == 0 && probe.AudioBitrate is > 0 ? probe.AudioBitrate : null,
            }).ToList();
        }
        if (probe is null || string.IsNullOrWhiteSpace(probe.AudioCodec))
        {
            return [];
        }

        return
        [
            new PlaybackTrackDto
            {
                Index = 0,
                Kind = "audio",
                Language = probe.AudioLanguage,
                Codec = NormalizeCodecName(probe.AudioCodec),
                DisplayName = string.IsNullOrWhiteSpace(probe.AudioLanguage) ? "Default audio" : $"Audio ({probe.AudioLanguage})",
                IsDefault = true,
                Channels = probe.Channels,
                BitrateKbps = probe.AudioBitrate,
            }
        ];
    }

    /// <summary>
    /// Adds an audio file found beside the video as an extra audio track (spec player-conveniences D7). Only a video with its own sound is given
    /// extra tracks, and at most the finder's limit. The file's name is the track's key; its path never leaves the Engine.
    /// </summary>
    internal static IReadOnlyList<PlaybackTrackDto> WithExternalAudio(IReadOnlyList<PlaybackTrackDto> own, MediaProbeResult? probe, string? videoPath)
    {
        if (own.Count == 0 || probe is null || string.IsNullOrWhiteSpace(probe.VideoCodec) || ExternalAudioFinder.Find(videoPath) is not { Count: > 0 } found)
        {
            return own;
        }

        var tracks = own.ToList();
        foreach (var file in found)
        {
            tracks.Add(new PlaybackTrackDto
            {
                Index = tracks.Count,
                Kind = "audio",
                Language = file.Language,
                Codec = file.Codec,
                DisplayName = TrackNaming.AudioName(file.Language, null, file.Role, isExternal: true, tracks.Count),
                Role = file.Role,
                IsExternal = true,
                Key = $"x:{file.FileName}",
            });
        }

        return tracks;
    }

    internal static PlaybackTechnicalInfoDto BuildTechnicalInfo(
        string extension,
        MediaProbeResult? probe,
        string? filePath = null)
    {
        var width = probe?.Width;
        var height = probe?.Height;
        return new PlaybackTechnicalInfoDto
        {
            Container = extension.TrimStart('.').ToLowerInvariant(),
            VideoCodec = NormalizeCodecName(probe?.VideoCodec),
            Width = width is > 0 ? width : null,
            Height = height is > 0 ? height : null,
            FrameRate = probe?.FrameRate is > 0 ? probe.FrameRate : null,
            AudioCodec = NormalizeCodecName(probe?.AudioCodec),
            AudioBitrateKbps = probe?.AudioBitrate is > 0 ? probe.AudioBitrate : null,
            SampleRateHz = probe?.SampleRate is > 0 ? probe.SampleRate : null,
            Channels = probe?.Channels is > 0 ? probe.Channels : null,
            FileName = FileNameOnly(filePath),
            FileSizeBytes = probe?.FileSizeBytes is > 0 ? probe.FileSizeBytes : null,
            ColorFormat = MediaFormatDetection.HdrFormatOf(probe),
            AudioFormat = string.IsNullOrWhiteSpace(probe?.AudioFormat) ? null : probe.AudioFormat,
            ChannelLayout = string.IsNullOrWhiteSpace(probe?.AudioChannelLayout) ? null : probe.AudioChannelLayout,
            VideoProfile = string.IsNullOrWhiteSpace(probe?.VideoProfile) ? null : probe.VideoProfile.Trim(),
        };
    }

    /// <summary>The file's name with its extension and nothing of the folder it lives in (Playback information, video-player follow-ups D13).</summary>
    internal static string? FileNameOnly(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        // Both separators are cut so a Windows path read on another system still loses its folder.
        var name = filePath.Trim();
        var cut = name.LastIndexOfAny(['\\', '/']);
        if (cut >= 0)
        {
            name = name[(cut + 1)..];
        }

        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    /// <summary>SDR, HDR10 or HLG from the video stream's transfer characteristic; null when it is missing or not one the player can name. Dolby Vision and HDR10+ need the stream's side data and come from the stored range.</summary>
    internal static string? ColorFormatFor(string? colorTransfer) => MediaFormatDetection.ClassifyHdr(colorTransfer, hasDolbyVision: false, hasHdr10Plus: false);

    private async Task<(IReadOnlyList<PlaybackSubtitleTrackDto> Tracks, bool Preparing)> BuildSubtitleTracksAsync(
        Guid assetId,
        MediaProbeResult? probe,
        CancellationToken ct)
    {
        // Every subtitle track inside the file is listed with its own name and flags, never reduced to one per language (issue 1058). Text tracks
        // can be shown by the browser once the Engine has read them out of the file; picture tracks (PGS, DVD) are listed too and are burned
        // into the video when chosen.
        if (probe?.SubtitleStreams.Count is > 0)
        {
            return await BuildEmbeddedSubtitleTracksWhenReadyAsync(assetId, probe.SubtitleStreams, ct);
        }

        return (await BuildOtherSubtitleTracksAsync(assetId, probe, ct), false);
    }

    /// <summary>
    /// A text subtitle is offered only once its words have been read out of the file (issue 1166): reading takes the whole file, so all the
    /// text streams are read together in the background starting now, and the player is told to ask again while that runs. A stream that
    /// cannot be read as text is never offered, so every listed subtitle shows something when chosen.
    /// </summary>
    private async Task<(IReadOnlyList<PlaybackSubtitleTrackDto> Tracks, bool Preparing)> BuildEmbeddedSubtitleTracksWhenReadyAsync(
        Guid assetId, IReadOnlyList<EmbeddedSubtitleStream> streams, CancellationToken ct)
    {
        var all = BuildEmbeddedSubtitleTracks(assetId, streams);
        var asset = streams.Any(stream => stream.IsText) ? await _assets.FindByIdAsync(assetId, ct).ConfigureAwait(false) : null;
        var path = asset?.FilePathRoot;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || !_ffmpeg.IsAvailable)
        {
            // Nothing to read the words from: offer only the picture tracks, which the Engine draws itself.
            return (all.Where(track => track.IsPicture).ToList(), false);
        }

        var textStreams = streams.Where(stream => stream.IsText).Select(stream => stream.StreamIndex).ToList();
        var preparing = false;
        var offered = new List<PlaybackSubtitleTrackDto>();
        foreach (var track in all)
        {
            if (track.IsPicture)
            {
                offered.Add(track);
            }
            else if (track.StreamIndex is { } index && EmbeddedSubtitleCache.TryGetReady(assetId, path, index) is not null)
            {
                offered.Add(track);
            }
            else if (track.StreamIndex is { } pending && !EmbeddedSubtitleCache.IsUnreadable(assetId, path, pending))
            {
                preparing = true;
            }
        }

        if (preparing)
        {
            _ = EmbeddedSubtitleCache.EnsureStarted(_ffmpeg, _logger, assetId, path, textStreams);
        }

        return (offered, preparing);
    }

    private async Task<IReadOnlyList<PlaybackSubtitleTrackDto>> BuildOtherSubtitleTracksAsync(
        Guid assetId,
        MediaProbeResult? probe,
        CancellationToken ct)
    {

        var managedTracks = await _textTracks.GetByAssetAsync(assetId, TextTrackKind.Subtitles, ct);
        if (managedTracks.Count > 0)
        {
            return managedTracks.Select((track, index) => new PlaybackSubtitleTrackDto
            {
                Index = index,
                Language = track.Language,
                Codec = StringHelpers.FirstNonBlank(track.NormalizedFormat, track.SourceFormat),
                DisplayName = string.Equals(track.Language, "und", StringComparison.OrdinalIgnoreCase)
                    ? "Subtitles"
                    : $"Subtitles ({track.Language.ToUpperInvariant()})",
                IsDefault = track.IsPreferred,
                IsForced = false,
                DeliveryUrl = $"/stream/{assetId}/subtitles?language={Uri.EscapeDataString(track.Language)}",
            }).ToList();
        }

        if (probe?.SubtitleLanguages.Count is not > 0)
        {
            return [];
        }

        return probe.SubtitleLanguages.Select((language, index) => new PlaybackSubtitleTrackDto
        {
            Index = index,
            Language = language,
            DisplayName = $"Subtitles ({language})",
            IsDefault = index == 0,
        }).ToList();
    }

    private async Task<IReadOnlyList<PlaybackChapterDto>> BuildChaptersAsync(
        Guid assetId,
        MediaProbeResult? probe,
        Guid? profileId,
        CancellationToken ct)
    {
        var chapters = BuildRawChapters(probe);
        if (chapters.Count == 0)
        {
            return [];
        }

        var overrides = (await _chapterTitleOverrides.GetByAssetAsync(assetId, ct))
            .GroupBy(item => item.ChapterIndex)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(item => item.UpdatedAt).First());
        return AudiobookChapterNormalizer.Normalize(chapters, overrides);
    }

    private static IReadOnlyList<PlaybackChapterDto> BuildRawChapters(MediaProbeResult? probe)
    {
        if (probe?.Chapters.Count > 0)
        {
            return CompleteChapterRanges(
                probe.Chapters.Select(chapter => new PlaybackChapterDto
                {
                    Index = chapter.Index,
                    Title = chapter.Title?.Trim() ?? string.Empty,
                    OriginalTitle = chapter.Title,
                    StartSeconds = chapter.StartSeconds,
                    EndSeconds = chapter.EndSeconds,
                }),
                probe.Duration.TotalSeconds);
        }

        return [];
    }

    private static IReadOnlyList<PlaybackChapterDto> CompleteChapterRanges(
        IEnumerable<PlaybackChapterDto> chapters,
        double? totalDurationSeconds)
    {
        var ordered = chapters
            .Where(chapter => chapter.StartSeconds >= 0)
            .OrderBy(chapter => chapter.StartSeconds)
            .ThenBy(chapter => chapter.Index)
            .ToList();
        if (ordered.Count == 0)
        {
            return [];
        }

        var result = new List<PlaybackChapterDto>(ordered.Count);
        for (var i = 0; i < ordered.Count; i++)
        {
            var chapter = ordered[i];
            var nextStart = i + 1 < ordered.Count ? ordered[i + 1].StartSeconds : (double?)null;
            var endSeconds = chapter.EndSeconds;
            if (!endSeconds.HasValue || endSeconds.Value <= chapter.StartSeconds)
            {
                endSeconds = nextStart is > 0 && nextStart.Value > chapter.StartSeconds
                    ? nextStart
                    : totalDurationSeconds is > 0 && totalDurationSeconds.Value > chapter.StartSeconds
                        ? totalDurationSeconds
                        : null;
            }

            result.Add(chapter with { EndSeconds = endSeconds });
        }

        return result;
    }

    private static string NormalizeClient(string? client) =>
        string.IsNullOrWhiteSpace(client) ? "web" : client.Trim().ToLowerInvariant();

    private static PlaybackSegmentDto ToSegmentDto(MediaEngine.Domain.Entities.PlaybackSegment segment) => new()
    {
        Id = segment.Id,
        AssetId = segment.AssetId,
        Kind = segment.Kind,
        StartSeconds = segment.StartSeconds,
        EndSeconds = segment.EndSeconds,
        Confidence = segment.Confidence,
        Source = segment.Source,
        PluginId = segment.PluginId,
        IsSkippable = segment.IsSkippable,
        ReviewStatus = segment.ReviewStatus,
    };

    internal static PlaybackProfileDto ProfileFor(string client) => client switch
    {
        "android" => new PlaybackProfileDto
        {
            Key = "android",
            DisplayName = "Android",
            PreferredDelivery = PlaybackDeliveryModes.DirectStream,
            SupportedContainers = ["mp4", "m4v", "webm", "mp3", "m4a", "m4b", "aac", "ogg", "wav", "epub", "pdf", "cbz"],
            SupportedVideoCodecs = ["h264", "hevc", "vp8", "vp9", "av1"],
            SupportedAudioCodecs = ["aac", "mp3", "opus", "vorbis", "flac", "pcm_s16le"],
            SupportedSubtitleFormats = ["vtt", "srt"],
            SupportsPlaybackSpeed = true,
            SupportsAlternateAudio = true,
            SupportsSubtitles = true,
            SupportsOfflineDownloads = true,
        },
        "ios" => new PlaybackProfileDto
        {
            Key = "ios",
            DisplayName = "iOS",
            PreferredDelivery = PlaybackDeliveryModes.DirectStream,
            SupportedContainers = ["mp4", "m4v", "mp3", "m4a", "m4b", "aac", "epub", "pdf", "cbz"],
            SupportedVideoCodecs = ["h264", "hevc"],
            SupportedAudioCodecs = ["aac", "mp3", "alac"],
            SupportedSubtitleFormats = ["vtt"],
            MaxHeight = 2160,
            SupportsPlaybackSpeed = true,
            SupportsAlternateAudio = true,
            SupportsSubtitles = true,
            SupportsOfflineDownloads = true,
        },
        "android-tv" => new PlaybackProfileDto
        {
            Key = "android-tv",
            DisplayName = "Android TV",
            PreferredDelivery = PlaybackDeliveryModes.Hls,
            SupportedContainers = ["mp4", "m4v", "webm", "mp3", "m4a", "m4b", "aac", "ogg", "wav"],
            SupportedVideoCodecs = ["h264", "hevc", "vp9", "av1"],
            SupportedAudioCodecs = ["aac", "mp3", "opus", "vorbis", "flac"],
            SupportedSubtitleFormats = ["vtt", "srt"],
            MaxHeight = 2160,
            SupportsPlaybackSpeed = true,
            SupportsAlternateAudio = true,
            SupportsSubtitles = true,
        },
        "apple-tv" => new PlaybackProfileDto
        {
            Key = "apple-tv",
            DisplayName = "Apple TV",
            PreferredDelivery = PlaybackDeliveryModes.Hls,
            SupportedContainers = ["mp4", "m4v", "mp3", "m4a", "m4b", "aac"],
            SupportedVideoCodecs = ["h264", "hevc"],
            SupportedAudioCodecs = ["aac", "mp3", "alac"],
            SupportedSubtitleFormats = ["vtt"],
            MaxHeight = 2160,
            SupportsPlaybackSpeed = true,
            SupportsAlternateAudio = true,
            SupportsSubtitles = true,
        },
        "roku" => new PlaybackProfileDto
        {
            Key = "roku",
            DisplayName = "Roku",
            PreferredDelivery = PlaybackDeliveryModes.Hls,
            SupportedContainers = ["mp4", "m4v", "mp3", "m4a", "m4b", "aac"],
            SupportedVideoCodecs = ["h264", "hevc"],
            SupportedAudioCodecs = ["aac", "mp3"],
            SupportedSubtitleFormats = ["vtt", "srt"],
            MaxHeight = 2160,
            SupportsAlternateAudio = true,
            SupportsSubtitles = true,
        },
        // The shared TV web client (Tizen, webOS and any TV browser). These keyed profiles apply to unpaired or legacy
        // callers only: a paired TV's token carries its client id (tuvima-tv), which overrides ?client=, and its stored
        // capabilities (containers [], h264, plus hevc when the HEVC setting is on) then pick the profile instead. A browser's video element cannot send the app's
        // bearer token, so every title is served as adaptive HLS (H.264/AAC) that the client plays through hls.js,
        // which does send it. No direct-play containers are listed on purpose: that forces HLS for every title.
        "tv-web" => TvWebProfile("tv-web", "TV web", ["h264"]),
        "tv-web-hevc" => TvWebProfile("tv-web-hevc", "TV web (HEVC)", ["h264", "hevc"]),
        // A conservative profile for the Google Cast Default Media Receiver (a Chromecast or Google TV): what every cast
        // device plays without conversion. Everything else (MKV, HEVC, AC3/DTS, 4K) is served as the prepared HLS package.
        "cast" => new PlaybackProfileDto
        {
            Key = "cast",
            DisplayName = "Cast",
            PreferredDelivery = PlaybackDeliveryModes.DirectStream,
            SupportedContainers = ["mp4", "m4v", "webm"],
            SupportedVideoCodecs = ["h264", "vp8"],
            SupportedAudioCodecs = ["aac", "mp3", "opus"],
            SupportedSubtitleFormats = ["vtt"],
            MaxHeight = 1080,
            SupportsPlaybackSpeed = false,
            SupportsAlternateAudio = false,
            SupportsSubtitles = true,
        },
        "mobile-download" => new PlaybackProfileDto
        {
            Key = "mobile-download",
            DisplayName = "Mobile Download",
            PreferredDelivery = PlaybackDeliveryModes.OfflineVariant,
            SupportedContainers = ["mp4", "m4v", "mp3", "m4a", "m4b", "aac", "epub", "pdf", "cbz"],
            SupportedVideoCodecs = ["h264"],
            SupportedAudioCodecs = ["aac", "mp3"],
            SupportedSubtitleFormats = ["vtt"],
            MaxHeight = 720,
            SupportsPlaybackSpeed = true,
            SupportsAlternateAudio = true,
            SupportsSubtitles = true,
            SupportsOfflineDownloads = true,
        },
        _ => new PlaybackProfileDto
        {
            Key = "web",
            DisplayName = "Web",
            PreferredDelivery = PlaybackDeliveryModes.DirectStream,
            SupportedContainers = ["mp4", "m4v", "webm", "mp3", "m4a", "m4b", "aac", "ogg", "wav", "epub", "pdf", "cbz"],
            SupportedVideoCodecs = ["h264", "vp8", "vp9", "av1"],
            SupportedAudioCodecs = ["aac", "mp3", "opus", "vorbis", "flac", "pcm_s16le"],
            SupportedSubtitleFormats = ["vtt"],
            SupportsPlaybackSpeed = true,
            SupportsAlternateAudio = true,
            SupportsSubtitles = true,
            SupportsOfflineDownloads = true,
        },
    };

    private static PlaybackProfileDto TvWebProfile(string key, string displayName, IReadOnlyList<string> videoCodecs) => new()
    {
        Key = key,
        DisplayName = displayName,
        PreferredDelivery = PlaybackDeliveryModes.Hls,
        SupportedContainers = [],
        SupportedVideoCodecs = videoCodecs,
        SupportedAudioCodecs = ["aac"],
        SupportedSubtitleFormats = ["vtt"],
        MaxHeight = 1080,
        SupportsAlternateAudio = false,
        SupportsSubtitles = true,
    };

}

/// <summary>The durable facts about a title that a cast session is built from.</summary>
public sealed record CastMediaPlan(
    MediaAsset Asset,
    string MediaType,
    string Extension,
    string SourceHash,
    bool IsVideo,
    bool Inspected,
    bool DirectPlay,
    IReadOnlyList<PlaybackTrackDto> AudioTracks,
    double? DurationSeconds,
    double? ResumeSeconds,
    bool IsAudio = false,
    bool IsVault = false);
