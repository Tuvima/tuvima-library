using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaEngine.Application.PlayerConveniences;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback;

public sealed class AdaptiveHlsService
{
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".m3u8", ".ts", ".vtt", ".m4s", ".mp4", ".json",
    };

    private readonly AdaptiveHlsPackageRepository _packages;
    private readonly IMediaAssetRepository _assets;
    private readonly ITextTrackRepository _textTracks;
    private readonly IFFmpegService _ffmpeg;
    private readonly IConfigurationLoader _configuration;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<AdaptiveHlsService> _logger;
    private readonly ConcurrentDictionary<Guid, Lazy<Task>> _preparations = new();
    private readonly ConcurrentDictionary<Guid, int> _activeReaders = new();
    private long _lastServedTicks;
    private readonly EncodeSlotGate _encodeSlots;
    /// <summary>
    /// Starts that copy the picture (repackaging, converting the sound only) use almost no processor, so they do not wait in line behind
    /// picture conversions for one of the "Maximum active encodes" slots (issue 1488). They have their own generous limit.
    /// </summary>
    private readonly EncodeSlotGate _copySlots = new(() => MaxCopyStarts);
    internal const int MaxCopyStarts = 8;
    private readonly ConcurrentDictionary<Guid, AdaptiveHlsRunInfo> _runs = new();
    /// <summary>Starts that are running now, so a jump to another point can drop the one the same viewer had (seek-past-prepared-stream D3).</summary>
    private readonly ConcurrentDictionary<Guid, RunningStart> _running = new();
    // Unlike IsServing, this excludes viewers reading finished segments and jobs waiting for a slot.
    private readonly ConcurrentDictionary<Guid, bool> _pictureEncodes = new();
    internal bool[] PictureEncodes => _pictureEncodes.Values.ToArray();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _stopTokens = new();
    private readonly PlaybackStateRepository? _inspection;
    private readonly PlaybackActivityRegistry? _activity;

    public AdaptiveHlsService(
        AdaptiveHlsPackageRepository packages,
        IMediaAssetRepository assets,
        ITextTrackRepository textTracks,
        IFFmpegService ffmpeg,
        IConfigurationLoader configuration,
        IHostApplicationLifetime lifetime,
        ILogger<AdaptiveHlsService> logger,
        PlaybackStateRepository? inspection = null,
        PlaybackActivityRegistry? activity = null,
        EncodeSlotGate? slots = null)
    {
        _inspection = inspection;
        _activity = activity;
        _packages = packages;
        _assets = assets;
        _textTracks = textTracks;
        _ffmpeg = ffmpeg;
        _configuration = configuration;
        _lifetime = lifetime;
        _logger = logger;
        // The limit is read each time a start asks for a slot, so changing "Maximum active encodes" applies at once (playback-path D9).
        // One gate for playback and offline encodes, so the Streaming limit covers both (playing-now spec D8).
        _encodeSlots = slots ?? new EncodeSlotGate(() => Math.Clamp(configuration.LoadTranscoding().MaxConcurrentTranscodes, 1, 8));
    }

    public async Task<AdaptiveHlsPreparation> EnsurePackageAsync(
        Guid assetId,
        string sourceHash,
        IReadOnlyList<PlaybackTrackDto> audioTracks,
        CancellationToken ct = default,
        HlsStartPlan? plan = null)
    {
        var settings = _configuration.LoadTranscoding();
        plan ??= HlsStartPlan.EncodeDefault;
        // Only multi-track packages need a new cache key for the corrected audio group.
        var profileKey = BuildProfileKey(settings.AdaptiveHls, plan, audioTracks.Count);
        var existing = await _packages.FindAsync(assetId, sourceHash, profileKey, ct).ConfigureAwait(false);
        // A conversion that was stopped (Stop in Playing now, a jump, a cancel in Activity) is still tidying up for a moment: its folder is being
        // removed and its record deleted. A start that asks in that moment used to be handed that doomed stream and failed (resume after a
        // cancel, issue 1183). It now waits for the tidy-up to finish and then starts a fresh conversion.
        if (existing is not null && _stopTokens.TryGetValue(existing.Id, out var stopping) && stopping.IsCancellationRequested
            && _preparations.TryGetValue(existing.Id, out var tidying))
        {
            try
            {
                await tidying.Value.WaitAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _logger.LogWarning("A stopped conversion of asset {AssetId} was still tidying up after 30 seconds", assetId);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // The stopped conversion ended by being cancelled, which is the expected way for it to end.
            }

            existing = await _packages.FindAsync(assetId, sourceHash, profileKey, ct).ConfigureAwait(false);
        }
        // A failed package is reported for a minute (so a player that keeps asking is not made to wait), then the next Play tries again:
        // a failure that came from a stopped graphics card, a busy machine or a moved file must not make the title unplayable for good (issue 1166).
        if (existing is { Status: "failed" } && !FailureIsOldEnoughToRetry(existing))
        {
            return new AdaptiveHlsPreparation(existing.Id, "failed", existing.LastError, RunFor(existing.Id, existing.RootPath, settings.AdaptiveHls.SegmentSeconds));
        }
        if (existing is not null)
        {
            // A player that asks again for a stream that is still being made (or is waiting for a slot) is still there.
            _activity?.NoteInterest(existing.Id);
        }
        if (existing is not null && _preparations.ContainsKey(existing.Id)
            && File.Exists(Path.Combine(existing.RootPath, "master.m3u8")))
        {
            return new AdaptiveHlsPreparation(existing.Id, "streaming", null, RunFor(existing.Id, existing.RootPath, settings.AdaptiveHls.SegmentSeconds));
        }
        if (existing is { Status: "ready" } && File.Exists(Path.Combine(existing.RootPath, "master.m3u8")))
        {
            await _packages.TouchAsync(existing.Id, ct).ConfigureAwait(false);
            return new AdaptiveHlsPreparation(existing.Id, "ready", null);
        }

        var root = ResolveCacheRoot(settings);
        Directory.CreateDirectory(Path.Combine(root, "hls"));
        var provisionalRoot = existing?.RootPath ?? Path.Combine(root, "hls", Guid.NewGuid().ToString("N"));
        var package = existing ?? await _packages.GetOrCreateAsync(
            assetId,
            sourceHash,
            profileKey,
            provisionalRoot,
            ct).ConfigureAwait(false);
        await _packages.MarkPreparingAsync(package.Id, ct).ConfigureAwait(false);

        await DropOtherStartsAsync(package.Id, assetId, plan.Owner).ConfigureAwait(false);
        if (existing is null)
        {
            await RemoveEarlierCopiesAsync(package.Id, assetId, ct).ConfigureAwait(false);
        }
        var task = _preparations.GetOrAdd(
            package.Id,
            _ => new Lazy<Task>(() => PreparePackageAsync(package, audioTracks, plan, _lifetime.ApplicationStopping))).Value;
        var wait = TimeSpan.FromSeconds(1); // Report preparing promptly; the player retains start intent.
        try
        {
            var deadline = DateTimeOffset.UtcNow + wait;
            while (!task.IsCompleted && DateTimeOffset.UtcNow < deadline)
            {
                if (File.Exists(Path.Combine(package.RootPath, "master.m3u8")))
                {
                    return new AdaptiveHlsPreparation(package.Id, "streaming", null, RunFor(package.Id, package.RootPath, settings.AdaptiveHls.SegmentSeconds));
                }
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
            if (!task.IsCompleted)
            {
                return new AdaptiveHlsPreparation(package.Id, "preparing", null, RunFor(package.Id, package.RootPath, settings.AdaptiveHls.SegmentSeconds));
            }
            await task.ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return new AdaptiveHlsPreparation(package.Id, "preparing", null, RunFor(package.Id, package.RootPath, settings.AdaptiveHls.SegmentSeconds));
        }

        var refreshed = await _packages.FindByIdAsync(package.Id, ct).ConfigureAwait(false);
        return new AdaptiveHlsPreparation(
            package.Id,
            refreshed?.Status ?? "failed",
            refreshed?.LastError,
            RunFor(package.Id, package.RootPath, settings.AdaptiveHls.SegmentSeconds));
    }

    /// <summary>
    /// One conversion per viewer and film (seek-past-prepared-stream D3): a jump that starts a new one stops the viewer's earlier one for the same
    /// film at once, the same way Stop in Playing now does. Starts that belong to nobody (a cast session) are left alone.
    /// </summary>
    private async Task DropOtherStartsAsync(Guid keepPackageId, Guid assetId, string? owner)
    {
        if (string.IsNullOrEmpty(owner))
        {
            return;
        }

        foreach (var (packageId, running) in _running)
        {
            if (packageId != keepPackageId && running.AssetId == assetId && string.Equals(running.Owner, owner, StringComparison.Ordinal))
            {
                _logger.LogInformation("Jump: stopping the earlier conversion {PackageId} of asset {AssetId} that started at {Start}s", packageId, assetId, running.StartSeconds);
                await running.Cancel().ConfigureAwait(false);
            }
        }
    }

    /// <summary>A finished streaming copy that was read this recently may belong to a paused viewer, so a new start leaves it alone.</summary>
    internal static readonly TimeSpan EarlierCopyKeptFor = TimeSpan.FromMinutes(15);

    /// <summary>
    /// One film keeps one streaming copy: when a new one is started, the film's earlier copies that nobody is reading (an earlier start
    /// point, an earlier method) are removed, so plays and jumps no longer pile up full-size copies on disk (issue 1478). The copy is only a
    /// cache; a failure to remove one is logged and the hourly cleanup tries again.
    /// </summary>
    private async Task RemoveEarlierCopiesAsync(Guid keepPackageId, Guid assetId, CancellationToken ct)
    {
        try
        {
            // With two or more players open on the film (one may be paused for a long time), an earlier copy can still be somebody's: it is
            // left for the daily cleanup.
            if (_activity is { } activity && activity.OpenPlayers(assetId, DateTimeOffset.UtcNow) > 1)
            {
                return;
            }

            var recent = DateTimeOffset.UtcNow - EarlierCopyKeptFor;
            foreach (var row in await _packages.ListAsync(ct).ConfigureAwait(false))
            {
                if (row.AssetId != assetId || row.Id == keepPackageId || row.Status != "ready" || IsActive(row.Id)
                    || (DateTimeOffset.TryParse(row.LastAccessed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var accessed) && accessed > recent))
                {
                    continue;
                }

                DeleteDirectory(row.RootPath);
                await _packages.DeleteAsync(row.Id, ct).ConfigureAwait(false);
                _logger.LogInformation("Removed the earlier streaming copy {PackageId} of asset {AssetId} ({Bytes} bytes) because a new one is being made", row.Id, assetId, row.TotalBytes);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Tidying up is best effort and must never fail the Play that asked for the new copy.
            _logger.LogWarning(ex, "An earlier streaming copy of asset {AssetId} could not be removed; the cleanup pass will try again", assetId);
        }
    }

    private static readonly TimeSpan FailureRetryAfter = TimeSpan.FromMinutes(1);

    private static bool FailureIsOldEnoughToRetry(AdaptiveHlsPackageRecord failed) =>
        DateTimeOffset.TryParse(failed.CompletedAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var at)
        && DateTimeOffset.UtcNow - at >= FailureRetryAfter;

    /// <summary>What the packager is doing for a package right now, with how much is ready; null when it was never started here.</summary>
    private AdaptiveHlsRunInfo? RunFor(Guid packageId, string root, int segmentSeconds)
    {
        if (!_runs.TryGetValue(packageId, out var run))
        {
            return null;
        }

        int? percent = null;
        try
        {
            var directory = Path.Combine(root, "v0");
            if (run.DurationSeconds > 0 && Directory.Exists(directory))
            {
                var segments = Directory.EnumerateFiles(directory, "segment_*").Count(IsSegment);
                percent = segments == 0
                    ? null
                    : (int)Math.Clamp(segments * (double)segmentSeconds / run.DurationSeconds * 100d, 1, 100);
            }
        }
        catch (IOException)
        {
            // The folder was being rewritten while we counted; the next question gets the number.
            percent = null;
        }

        return run.Snapshot(percent);
    }

    public async Task<HlsResourceLease?> OpenResourceAsync(
        Guid packageId,
        Guid assetId,
        string resourcePath,
        CancellationToken ct = default,
        MediaEngine.Domain.Authorization.RequestAuthority? reader = null)
    {
        var package = await _packages.FindByIdAsync(packageId, ct).ConfigureAwait(false);
        if (package is null || package.AssetId != assetId
            || (package.Status != "ready" && !(package.Status == "preparing" && _preparations.ContainsKey(packageId))))
        {
            return null;
        }

        var normalized = resourcePath.Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrWhiteSpace(normalized)
            || normalized.Split('/').Any(segment => segment is ".." or "." || string.IsNullOrWhiteSpace(segment))
            || !AllowedExtensions.Contains(Path.GetExtension(normalized)))
        {
            return null;
        }

        var root = Path.GetFullPath(package.RootPath);
        var path = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || !File.Exists(path))
        {
            return null;
        }

        _activeReaders.AddOrUpdate(packageId, 1, (_, current) => current + 1);
        Interlocked.Exchange(ref _lastServedTicks, DateTime.UtcNow.Ticks);
        _activity?.NoteRead(assetId, packageId, reader);
        await _packages.TouchAsync(packageId, ct).ConfigureAwait(false);
        try
        {
            var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            return new HlsResourceLease(stream, ContentTypeFor(path), () => Release(packageId));
        }
        catch
        {
            Release(packageId);
            throw;
        }
    }

    /// <summary>
    /// True while any adaptive package is being prepared or read, or one was read within <paramref name="quietFor"/>. A read-only signal
    /// that lets low-priority background work (scrub previews) stay out of the way of a transcode that is being served.
    /// </summary>
    public bool IsServing(TimeSpan quietFor)
    {
        if (!_preparations.IsEmpty || _activeReaders.Values.Any(count => count > 0))
        {
            return true;
        }

        var last = Interlocked.Read(ref _lastServedTicks);
        return last != 0 && DateTime.UtcNow - new DateTime(last, DateTimeKind.Utc) < quietFor;
    }

    public bool IsActive(Guid packageId) => _preparations.ContainsKey(packageId) || (_activeReaders.TryGetValue(packageId, out var count) && count > 0);

    private async Task PreparePackageAsync(
        AdaptiveHlsPackageRecord package,
        IReadOnlyList<PlaybackTrackDto> audioTracks,
        HlsStartPlan plan,
        CancellationToken ct)
    {
        var run = _runs.AddOrUpdate(
            package.Id,
            _ => new AdaptiveHlsRunInfo { WaitingForSlot = true },
            (_, _) => new AdaptiveHlsRunInfo { WaitingForSlot = true });
        // Every encode owns its own cancel handle, so Stop in Playing now ends this one alone (playing-now spec WP1).
        using var preparationCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _stopTokens[package.Id] = preparationCancellation;
        ct = preparationCancellation.Token;
        _running[package.Id] = new RunningStart(package.AssetId, plan.Owner, plan.StartSeconds, () => preparationCancellation.CancelAsync());
        var tracked = _activity?.BeginEncode(
            package.Id, PlayingNowKinds.PlaybackEncode, package.AssetId, () => preparationCancellation.CancelAsync());
        if (tracked is not null)
        {
            tracked.Step = EncodeHeaviness.StepFor(plan.Decision.Rung);
            tracked.Percent = () => RunFor(package.Id, package.RootPath, _configuration.LoadTranscoding().AdaptiveHls.SegmentSeconds)?.PercentPrepared;
        }
        var staging = package.RootPath;
        Task<(int ExitCode, string Output, string Error)>? firstAudio = null;
        Task<IReadOnlyList<HlsCaption>>? captionTask = null;
        var slotHeld = false;
        var slots = plan.Decision.CopyVideo ? _copySlots : _encodeSlots;
        try
        {
            await slots.WaitAsync(ct).ConfigureAwait(false);
            slotHeld = true;
            run.WaitingForSlot = false;
            if (tracked is not null)
            {
                tracked.WaitingForSlot = false;
            }

            if (!_ffmpeg.IsAvailable || !_ffmpeg.HardwareCapabilities.AdaptiveHlsReady)
            {
                throw new InvalidOperationException("FFmpeg does not provide the HLS, H.264, and AAC capabilities required for adaptive delivery.");
            }

            var asset = await _assets.FindByIdAsync(package.AssetId, ct).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The source asset no longer exists.");
            if (!File.Exists(asset.FilePathRoot))
            {
                throw new FileNotFoundException("The source media file is missing.", asset.FilePathRoot);
            }

            DeleteDirectory(staging);
            Directory.CreateDirectory(staging);
            var settings = _configuration.LoadTranscoding();
            var metadata = _inspection is null ? null : await _inspection.GetInspectionMetadataAsync(asset.Id, asset.ContentHash, ct);
            var probe = metadata is null ? null : JsonSerializer.Deserialize<MediaEngine.Domain.Models.MediaProbeResult>(metadata);
            if (probe?.Height is not > 0)
            {
                throw new InvalidOperationException("The source video dimensions could not be inspected.");
            }

            var copyVideo = plan.Decision.CopyVideo;
            var startSeconds = plan.StartSeconds;
            // A start at a point converts only what is left of the film, so the percent counts that.
            run.DurationSeconds = Math.Max(1, probe.Duration.TotalSeconds - startSeconds);
            var renditions = (copyVideo
                    ? [SourceRendition(probe)]
                    : PickRenditions(settings.AdaptiveHls, probe.Height.Value, plan))
                .OrderBy(r => r.Height).ToArray();
            // Captions can require reading the entire source. Publish video independently.
            captionTask = PrepareCaptionsAsync(package.AssetId, asset.FilePathRoot, staging, probe, startSeconds, ct);
            if (plan.Versions is { } versionStreams)
            {
                // A film streaming from its ready versions: one stream across them, built here, never a second packaging stack.
                await PrepareVersionedStreamsAsync(package, staging, versionStreams, startSeconds, settings, run, captionTask, ct).ConfigureAwait(false);
                return;
            }
            // A copied HEVC picture travels in fragmented MP4: Apple players show no picture for HEVC in transport stream pieces and
            // Android's stalls (issue 1502). The sound goes the same way, so one package uses one kind of piece.
            var fragmented = copyVideo && PlaybackStreamFacts.NormalizeCodecName(probe.VideoCodec) == "hevc";
            // Every sound track a viewer can pick is named in the stream list, so a player knows it can play the group.
            // A track that is converted is named by what it is converted to (Dolby Digital Plus keeps surround), not always AAC.
            var soundLabels = (audioTracks.Count > 0 ? audioTracks.Select(track => track.Codec) : [probe.AudioCodec])
                .Select((codec, index) => (Codec: PlaybackStreamFacts.NormalizeCodecName(codec), Index: index))
                .Select(track => plan.Decision.CopyAudioCodecs.Contains(track.Codec, StringComparer.OrdinalIgnoreCase)
                    ? HevcStreamInfo.SoundLabel(track.Codec, copied: true)
                    : HevcStreamInfo.SoundLabel(plan.Decision.Conversion.ForTrack(AudioConversion.SourceChannels(probe, track.Index)).Codec, copied: true))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var copiedFacts = fragmented
                ? new CopiedPictureFacts(Path.Combine(staging, "v0", "init.mp4"), probe.Width, probe.Height, probe.FrameRate, HevcStreamInfo.VideoRange(probe.ColorTransfer), soundLabels)
                : null;
            var choice = copyVideo
                ? new HlsEncoderChoice("copy", PlaybackEncodePlaces.None, null)
                : ChooseEncoder(settings.HardwareAcceleration, _ffmpeg.HardwareCapabilities);
            var encoder = choice.Encoder;
            run.Encoder = encoder;
            run.RanOn = choice.RanOn;
            run.FallbackReason = choice.FallbackReason;
            if (tracked is not null)
            {
                tracked.RanOn = choice.RanOn;
                tracked.Source = $"{probe.Width}×{probe.Height} · {probe.VideoCodec} · {probe.AudioCodec}";
                tracked.Target = $"{(fragmented ? "fMP4" : "MPEG-TS")} · {(copyVideo ? probe.VideoCodec : "H.264")} · {string.Join(", ", renditions.Select(r => $"{r.Height}p"))} · {string.Join(", ", soundLabels)}";
                tracked.Encoder = encoder;
                tracked.Reason = choice.FallbackReason ?? plan.Decision.Code;
            }
            // An HDR picture that is encoded is converted to SDR. The graphics card does it when the encoder has a matching filter and no picture
            // subtitle is drawn over the picture; otherwise the processor does, which is slow and is said so (hdr-and-surround spec D2, D6).
            var toneMapping = !copyVideo && HdrToneMap.AppliesTo(probe);
            var hardwareToneMap = toneMapping && plan.BurnSubtitleRelativeIndex is null && HdrToneMap.CanUseGraphicsCard(encoder, _ffmpeg.HardwareCapabilities);
            SetToneMapPlace(run, tracked, toneMapping ? hardwareToneMap ? PlaybackEncodePlaces.GraphicsCard : PlaybackEncodePlaces.Processor : PlaybackEncodePlaces.None);
            _logger.LogInformation(
                "Play: {Rung}, because {Code}; encoder {Encoder}, runs on {RanOn}{Fallback}; colours {ToneMap} (asset {AssetId})",
                plan.Decision.Rung, plan.Decision.Code, encoder, choice.RanOn,
                choice.FallbackReason is null ? string.Empty : $" ({choice.FallbackReason})", HdrToneMap.LogWords(run.ToneMapRanOn), package.AssetId);
            if (audioTracks.Count == 0 && !string.IsNullOrWhiteSpace(probe.AudioCodec))
            {
                audioTracks = [new PlaybackTrackDto { Index = 0, Codec = probe.AudioCodec, Language = probe.AudioLanguage, DisplayName = "Audio", IsDefault = true }];
            }
            if (audioTracks.Count > 0)
            {
                Directory.CreateDirectory(Path.Combine(staging, "a0"));
                firstAudio = EncodeAudioAsync(asset.FilePathRoot, Path.Combine(staging, "a0"), 0, settings.AdaptiveHls.SegmentSeconds, plan.Decision.CopyAudioCodecs, audioTracks[0].Codec, plan.Decision.Conversion.ForTrack(AudioConversion.SourceChannels(probe, 0)), AudioConversion.SourceChannels(probe, 0), startSeconds, fragmented, ct);
            }
            for (var index = 0; index < renditions.Length; index++)
            {
                if (!copyVideo)
                {
                    _pictureEncodes[package.Id] = false;
                }

                var rendition = renditions[index];
                var directory = Path.Combine(staging, $"v{index}");
                Directory.CreateDirectory(directory);
                var firstRendition = index == 0;
                async Task Publish()
                {
                    await WriteMasterPlaylistAsync(staging, [rendition], audioTracks.Take(1).ToArray(),
                    captionTask.IsCompletedSuccessfully ? captionTask.Result : [], copyVideo, fragmented, copiedFacts, ct);
                    if (!copyVideo && encoder != "libx264" && hardwareToneMap == toneMapping &&
                        plan.BurnSubtitleRelativeIndex is null && run.RanOn == PlaybackEncodePlaces.GraphicsCard)
                    {
                        _pictureEncodes[package.Id] = true;
                    }
                }
                bool AudioReady() => firstAudio is null || HasPublishedSegment(Path.Combine(staging, "a0"));

                var result = await RunVideoAsync(
                    token => copyVideo
                        ? CopyVideoAsync(asset.FilePathRoot, directory, settings.AdaptiveHls.SegmentSeconds, startSeconds, fragmented, token)
                        : EncodeVideoAsync(asset.FilePathRoot, directory, rendition, encoder, settings.AdaptiveHls.SegmentSeconds, probe, plan.BurnSubtitleRelativeIndex, startSeconds,
                            hardwareToneMap ? HdrToneMap.HardwareFor(encoder, _ffmpeg.HardwareCapabilities, rendition.Height) : null, token),
                    directory, watchStart: !copyVideo && encoder != "libx264",
                    firstRendition ? AudioReady : null, firstRendition ? Publish : null, ct).ConfigureAwait(false);
                if (result.ExitCode != 0 && !copyVideo && !string.Equals(encoder, "libx264", StringComparison.Ordinal))
                {
                    // Restart this start on the processor at once, and say why (playback-path D5).
                    var reason = HardwareReasons.Plain(result.Error);
                    _logger.LogWarning("Graphics card encode failed for {AssetId} ({Reason}); restarting on the processor: {Error}",
                        package.AssetId, reason, Tail(result.Error));
                    encoder = "libx264";
                    _pictureEncodes[package.Id] = false;
                    run.Encoder = encoder;
                    run.RanOn = PlaybackEncodePlaces.Processor;
                    if (tracked is not null)
                    {
                        tracked.RanOn = PlaybackEncodePlaces.Processor;
                        tracked.Encoder = encoder;
                        tracked.Reason = reason;
                    }
                    run.FallbackReason = reason;
                    hardwareToneMap = false;
                    SetToneMapPlace(run, tracked, toneMapping ? PlaybackEncodePlaces.Processor : PlaybackEncodePlaces.None);
                    DeleteDirectory(directory);
                    Directory.CreateDirectory(directory);
                    result = await RunVideoAsync(
                        token => EncodeVideoAsync(asset.FilePathRoot, directory, rendition, encoder, settings.AdaptiveHls.SegmentSeconds, probe, plan.BurnSubtitleRelativeIndex, startSeconds, null, token),
                        directory, watchStart: false,
                        firstRendition ? AudioReady : null, firstRendition ? Publish : null, ct).ConfigureAwait(false);
                }
                if (result.ExitCode != 0)
                {
                    throw new InvalidOperationException($"FFmpeg video rendition failed: {Tail(result.Error)}");
                }

                NormalizePlaylist(Path.Combine(directory, "index.m3u8"));
            }

            _pictureEncodes.TryRemove(package.Id, out _);
            var generatedAudio = new List<PlaybackTrackDto>();
            // Audio files beside the video (spec player-conveniences D7) are read from their own file; the film's own tracks from the film.
            var separateAudio = audioTracks.Any(track => track.IsExternal) ? ExternalAudioFinder.Find(asset.FilePathRoot) : [];
            for (var index = 0; index < audioTracks.Count; index++)
            {
                var directory = Path.Combine(staging, $"a{index}");
                Directory.CreateDirectory(directory);
                var separate = audioTracks[index].IsExternal
                    ? separateAudio.FirstOrDefault(file => string.Equals($"x:{file.FileName}", audioTracks[index].Key, StringComparison.Ordinal))
                    : null;
                if (audioTracks[index].IsExternal && separate is null)
                {
                    DeleteDirectory(directory);
                    continue;
                }

                var sourceChannels = separate is null ? AudioConversion.SourceChannels(probe, index) : null;
                var result = await (index == 0 && firstAudio is not null
                        ? firstAudio
                        : EncodeAudioAsync(separate?.Path ?? asset.FilePathRoot, directory, separate is null ? index : 0, settings.AdaptiveHls.SegmentSeconds, plan.Decision.CopyAudioCodecs, audioTracks[index].Codec, plan.Decision.Conversion.ForTrack(sourceChannels), sourceChannels, startSeconds, fragmented, ct))
                    .ConfigureAwait(false);
                if (result.ExitCode != 0)
                {
                    if (index == 0)
                    {
                        throw new InvalidOperationException($"FFmpeg audio rendition failed: {Tail(result.Error)}");
                    }

                    DeleteDirectory(directory);
                    continue;
                }
                NormalizePlaylist(Path.Combine(directory, "index.m3u8"));
                generatedAudio.Add(audioTracks[index]);
            }

            var captions = await captionTask.ConfigureAwait(false);
            await WriteMasterPlaylistAsync(staging, renditions, generatedAudio, captions, copyVideo, fragmented, copiedFacts, ct).ConfigureAwait(false);
            ValidatePackage(staging);

            var bytes = Directory.EnumerateFiles(package.RootPath, "*", SearchOption.AllDirectories)
                .Sum(path => new FileInfo(path).Length);
            await _packages.MarkReadyAsync(package.Id, package.RootPath, bytes, ct).ConfigureAwait(false);
            _logger.LogInformation("Adaptive HLS package {PackageId} is ready for asset {AssetId} ({Bytes} bytes)", package.Id, package.AssetId, bytes);
            _runs.TryRemove(package.Id, out _);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await preparationCancellation.CancelAsync();
            if (firstAudio is not null) { try { await firstAudio; } catch (OperationCanceledException) { } }
            if (captionTask is not null) { try { await captionTask; } catch (Exception captionError) { _logger.LogDebug(captionError, "Caption preparation stopped"); } }
            DeleteDirectory(staging);
            _runs.TryRemove(package.Id, out _);
            // A stopped start leaves nothing half-built behind: the streaming copy is only a cache, and the next Play builds it afresh.
            await _packages.DeleteAsync(package.Id, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await preparationCancellation.CancelAsync();
            if (firstAudio is not null) { try { await firstAudio; } catch (Exception audioError) { _logger.LogDebug(audioError, "Audio preparation stopped"); } }
            if (captionTask is not null) { try { await captionTask; } catch (Exception captionError) { _logger.LogDebug(captionError, "Caption preparation stopped"); } }
            DeleteDirectory(staging);
            await _packages.MarkFailedAsync(package.Id, ex.Message, CancellationToken.None).ConfigureAwait(false);
            _logger.LogError(ex, "Adaptive HLS package {PackageId} failed", package.Id);
        }
        finally
        {
            _preparations.TryRemove(package.Id, out _);
            _pictureEncodes.TryRemove(package.Id, out _);
            _running.TryRemove(package.Id, out _);
            _stopTokens.TryRemove(package.Id, out _);
            _activity?.EndEncode(package.Id);
            if (slotHeld)
            {
                slots.Release();
            }
        }
    }

    /// <summary>
    /// Builds one stream for a film that plays from its ready versions (mobile-versions-of-films D18): every picture (original, High, Mobile) is cut as
    /// it is into its own folder, and one sound track is cut once into <c>a0</c>. The pieces are a whole number of the two-second keyframe beat long,
    /// every version is made with a keyframe on that beat, and the stream list names all the pictures, so a player moves down and up among them as the
    /// connection changes and the film never restarts. Nothing is converted, so this takes a light "copy" slot.
    /// </summary>
    private async Task PrepareVersionedStreamsAsync(
        AdaptiveHlsPackageRecord package,
        string staging,
        HlsVersionStreams versions,
        double startSeconds,
        TranscodingSettings settings,
        AdaptiveHlsRunInfo run,
        Task<IReadOnlyList<HlsCaption>> captionTask,
        CancellationToken ct)
    {
        const int beat = EncodeQueueService.KeyframeSeconds;
        var segmentSeconds = Math.Max(beat, settings.AdaptiveHls.SegmentSeconds / beat * beat);
        run.Encoder = "copy";
        run.RanOn = PlaybackEncodePlaces.None;
        var renditions = versions.Pictures.Select(picture => new HlsRenditionProfile
        {
            Name = picture.Name,
            Height = picture.HeightPx,
            VideoBitrateKbps = picture.BitrateKbps,
            MaxRateKbps = picture.BitrateKbps,
            BufferSizeKbps = picture.BitrateKbps * 2,
        }).ToArray();
        var sound = versions.Sound;
        var soundTrack = new PlaybackTrackDto
        {
            Index = 0,
            Kind = "audio",
            Codec = sound.Codec,
            Language = sound.Language,
            DisplayName = sound.Name,
            IsDefault = true,
        };
        Task Publish(IReadOnlyList<HlsCaption> captions) =>
            WriteMasterPlaylistAsync(staging, renditions, [soundTrack], captions, copiedVideo: true, fragmented: false, copied: null, ct);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var work = new List<Task<(int ExitCode, string Output, string Error)>>();
        try
        {
            var audioDirectory = Path.Combine(staging, "a0");
            Directory.CreateDirectory(audioDirectory);
            work.Add(EncodeAudioAsync(
                sound.Path, audioDirectory, sound.StreamIndex, segmentSeconds, sound.CopyCodecs, sound.Codec, sound.Conversion, sound.SourceChannels,
                startSeconds, fragmented: false, stop.Token));
            for (var index = 0; index < versions.Pictures.Count; index++)
            {
                var directory = Path.Combine(staging, $"v{index}");
                Directory.CreateDirectory(directory);
                work.Add(CopyVideoAsync(versions.Pictures[index].Path, directory, segmentSeconds, startSeconds, fragmented: false, stop.Token));
            }

            // The stream list goes out once every picture and the sound have their first piece, so a player never sees a step that has nothing yet.
            bool EveryStepStarted() => HasPublishedSegment(audioDirectory)
                && Enumerable.Range(0, versions.Pictures.Count).All(index => HasPublishedSegment(Path.Combine(staging, $"v{index}")));
            var published = false;
            while (!work.All(task => task.IsCompleted))
            {
                if (!published && EveryStepStarted())
                {
                    await Publish(captionTask.IsCompletedSuccessfully ? captionTask.Result : []).ConfigureAwait(false);
                    published = true;
                }

                await Task.Delay(250, ct).ConfigureAwait(false);
            }

            foreach (var result in await Task.WhenAll(work).ConfigureAwait(false))
            {
                if (result.ExitCode != 0)
                {
                    throw new InvalidOperationException($"FFmpeg version stream failed: {Tail(result.Error)}");
                }
            }
        }
        catch
        {
            // Stop what is still running and let it finish unwinding before the folder is removed by the caller.
            await stop.CancelAsync().ConfigureAwait(false);
            foreach (var task in work)
            {
                try { await task.ConfigureAwait(false); }
                catch (Exception stopped) when (stopped is OperationCanceledException or InvalidOperationException)
                {
                    _logger.LogDebug(stopped, "A version stream piece stopped after another one failed");
                }
            }

            throw;
        }

        for (var index = 0; index < versions.Pictures.Count; index++)
        {
            NormalizePlaylist(Path.Combine(staging, $"v{index}", "index.m3u8"));
        }

        NormalizePlaylist(Path.Combine(staging, "a0", "index.m3u8"));
        await Publish(await captionTask.ConfigureAwait(false)).ConfigureAwait(false);
        ValidatePackage(staging);

        var bytes = Directory.EnumerateFiles(package.RootPath, "*", SearchOption.AllDirectories).Sum(path => new FileInfo(path).Length);
        await _packages.MarkReadyAsync(package.Id, package.RootPath, bytes, ct).ConfigureAwait(false);
        _logger.LogInformation(
            "Version stream {PackageId} is ready for asset {AssetId}: {Pictures} ({Bytes} bytes)",
            package.Id, package.AssetId, string.Join(", ", versions.Pictures.Select(picture => picture.Name)), bytes);
        _runs.TryRemove(package.Id, out _);
    }

    /// <summary>How long a graphics encoder gets to write its first segment before the start moves to the processor.</summary>
    private static readonly TimeSpan HardwareStartDeadline = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Runs one video encode or copy. Publishes the master playlist as soon as the first segment (and first audio segment) exist, and
    /// when <paramref name="watchStart"/> is set, stops an encoder that has not written a segment within the deadline.
    /// </summary>
    private static async Task<(int ExitCode, string Output, string Error)> RunVideoAsync(
        Func<CancellationToken, Task<(int ExitCode, string Output, string Error)>> start,
        string directory,
        bool watchStart,
        Func<bool>? readyToPublish,
        Func<Task>? publish,
        CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var task = start(stop.Token);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var segmentSeen = false;
        while (!task.IsCompleted)
        {
            var segment = HasPublishedSegment(directory);
            segmentSeen |= segment;
            if (publish is not null && segment && (readyToPublish?.Invoke() ?? true))
            {
                await publish().ConfigureAwait(false);
                publish = null;
            }
            if (watchStart && !segmentSeen && clock.Elapsed > HardwareStartDeadline)
            {
                await stop.CancelAsync().ConfigureAwait(false);
                try { await task.ConfigureAwait(false); }
                catch (OperationCanceledException) { /* Stopped on purpose: the caller restarts on the processor. */ }
                return (-1, string.Empty, "The graphics encoder did not produce its first segment in time (did not finish starting).");
            }
            await Task.Delay(250, ct).ConfigureAwait(false);
        }
        return await task.ConfigureAwait(false);
    }

    private Task<(int ExitCode, string Output, string Error)> CopyVideoAsync(
        string input,
        string directory,
        int segmentSeconds,
        double startSeconds,
        bool fragmented,
        CancellationToken ct) => _ffmpeg.RunAsync(
        [
            "-y", "-hide_banner", "-loglevel", "warning", ..StartArguments(startSeconds), "-i", input,
            "-map", "0:v:0", "-an", "-sn", "-c:v", "copy",
            // "hvc1" is the HEVC label Apple players accept.
            ..(fragmented ? new[] { "-tag:v", "hvc1" } : []),
            "-f", "hls", "-hls_time", segmentSeconds.ToString(CultureInfo.InvariantCulture),
            "-hls_playlist_type", "event", "-hls_flags", "independent_segments+temp_file",
            ..SegmentArguments(directory, fragmented), Path.Combine(directory, "index.m3u8"),
        ], ct);

    /// <summary>How the pieces of a stream are written: transport stream pieces, or fragmented MP4 pieces with their one setup file.</summary>
    private static string[] SegmentArguments(string directory, bool fragmented) => fragmented
        ? ["-hls_segment_type", "fmp4", "-hls_fmp4_init_filename", "init.mp4", "-hls_segment_filename", Path.Combine(directory, "segment_%05d.m4s")]
        : ["-hls_segment_filename", Path.Combine(directory, "segment_%05d.ts")];

    /// <summary>A stand-in rendition for a copied picture: the source's own size and bitrate, never re-encoded.</summary>
    private static HlsRenditionProfile SourceRendition(MediaEngine.Domain.Models.MediaProbeResult probe)
    {
        // High-bitrate remuxes can average over 100 Mbps. Bound only for the doubled buffer below.
        // This is still a source estimate, available before all the segments have been written.
        var kbps = probe.Duration.TotalSeconds > 0 && probe.FileSizeBytes > 0
            ? (int)Math.Clamp(probe.FileSizeBytes * 8d / probe.Duration.TotalSeconds / 1000d, 500, int.MaxValue / 2)
            : 8000;
        return new HlsRenditionProfile
        {
            Name = "source",
            Height = probe.Height ?? 0,
            VideoBitrateKbps = kbps,
            MaxRateKbps = kbps,
            BufferSizeKbps = kbps * 2,
        };
    }

    private async Task<(int ExitCode, string Output, string Error)> EncodeVideoAsync(
        string input,
        string directory,
        HlsRenditionProfile rendition,
        string encoder,
        int segmentSeconds,
        MediaEngine.Domain.Models.MediaProbeResult probe,
        int? burnSubtitleRelativeIndex,
        double startSeconds,
        HardwareToneMapPipeline? hardwareToneMap,
        CancellationToken ct)
    {
        var playlist = Path.Combine(directory, "index.m3u8");
        var segmentPattern = Path.Combine(directory, "segment_%05d.ts");
        var arguments = new List<string>
        {
            "-y", "-hide_banner", "-loglevel", "warning", "-i", input,
            "-map", "0:v:0", "-an", "-sn", "-vf", BuildVideoFilter(rendition.Height, probe.ColorTransfer),
            "-c:v", encoder, "-b:v", $"{rendition.VideoBitrateKbps}k",
            "-maxrate", $"{rendition.MaxRateKbps}k", "-bufsize", $"{rendition.BufferSizeKbps}k",
            "-sc_threshold", "0", "-force_key_frames", $"expr:gte(t,n_forced*{segmentSeconds})",
            "-f", "hls", "-hls_time", segmentSeconds.ToString(CultureInfo.InvariantCulture),
            "-hls_playlist_type", "event", "-hls_flags", "independent_segments+temp_file",
            "-hls_segment_filename", segmentPattern, playlist,
        };
        arguments.InsertRange(arguments.IndexOf("-i"), StartArguments(startSeconds));
        if (burnSubtitleRelativeIndex is { } burn)
        {
            // The chosen picture subtitle is drawn over the video before it is scaled, so it keeps its place at every size.
            var filterIndex = arguments.IndexOf("-vf");
            var chain = arguments[filterIndex + 1];
            arguments.RemoveRange(filterIndex, 2);
            var mapIndex = arguments.IndexOf("-map");
            arguments.RemoveRange(mapIndex, 2);
            arguments.InsertRange(mapIndex, ["-filter_complex", $"[0:v:0][0:s:{burn.ToString(CultureInfo.InvariantCulture)}]overlay=eof_action=pass,{chain}[v]", "-map", "[v]"]);
        }

        if (encoder == "libx264")
        {
            // The level is set to the one the master playlist announces, so a phone's decoder is told the truth about the picture (issue 1181).
            arguments.InsertRange(arguments.IndexOf("-c:v") + 2, ["-preset", "veryfast", "-profile:v", "main", "-level:v", AvcLevelFor(rendition.Height)]);
        }
        else
        {
            // When the graphics card encodes it also decodes (frames are copied back for the scaling step), so the processor
            // is not left decoding the source. FFmpeg falls back to software decoding by itself when the card cannot (issue 1082).
            // A graphics-card colour conversion keeps the picture on the card from decoding to encoding, so it names its own decoder setup and filter.
            if (hardwareToneMap is not null)
            {
                var filterIndex = arguments.IndexOf("-vf");
                arguments[filterIndex + 1] = hardwareToneMap.Filter;
                arguments.InsertRange(arguments.IndexOf("-i"), hardwareToneMap.InputArguments);
            }
            else
            {
                arguments.InsertRange(arguments.IndexOf("-i"), ["-hwaccel", "auto"]);
            }
            if (encoder == "h264_videotoolbox")
            {
                // The Mac's encoder takes the bitrate settings above; Main profile is what phones decode. No "-allow_sw": if the Mac's
                // encoder cannot start, the run must fail so the restart on the processor happens.
                arguments.InsertRange(arguments.IndexOf("-c:v") + 2, ["-profile:v", "main"]);
            }
        }

        return await _ffmpeg.RunAsync(arguments, ct).ConfigureAwait(false);
    }

    private static void SetToneMapPlace(AdaptiveHlsRunInfo run, EncodeEntry? tracked, string ranOn)
    {
        run.ToneMapRanOn = ranOn;
        if (tracked is not null)
        {
            tracked.ToneMapRanOn = EncodeHeaviness.PlaceWords(ranOn);
        }
    }

    /// <summary>
    /// The H.264 level (as ffmpeg writes it) an output of this height is encoded at and announced at. Each step has room for 60 frames a
    /// second, because announcing less than the stream really uses is what makes strict players refuse it; graphics encoders choose their
    /// own level, which is never above these.
    /// </summary>
    internal static string AvcLevelFor(int height) => height switch
    {
        <= 576 => "3.1",
        <= 720 => "3.2",
        <= 1080 => "4.2",
        _ => "5.1",
    };

    /// <summary>
    /// The CODECS value announced for the converted picture: Main profile and the level it is encoded at. A fixed level 3.1 was announced for
    /// every size, which is wrong for a 1080p picture, and strict phone players refuse a stream that exceeds what it declared (issue 1181).
    /// </summary>
    internal static string AvcCodecFor(int height)
    {
        var levelByte = AvcLevelFor(height) switch { "3.1" => 0x1f, "3.2" => 0x20, "4.2" => 0x2a, _ => 0x33 };
        return $"avc1.4d40{levelByte:x2}";
    }

    /// <summary>
    /// "-ss" before the input: FFmpeg jumps to the point first, so only the rest of the film is converted and every new file's clock starts at
    /// zero (the Dashboard adds the start back; seek-past-prepared-stream D1). Nothing for a start at the beginning.
    /// </summary>
    internal static string[] StartArguments(double startSeconds) =>
        startSeconds > 0 ? ["-ss", startSeconds.ToString("0.###", CultureInfo.InvariantCulture)] : [];

    internal static string BuildVideoFilter(int height, string? transfer) =>
        transfer is "smpte2084" or "arib-std-b67"
            ? $"zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,scale=-2:{height},format=yuv420p"
            : $"scale=-2:{height},format=yuv420p";

    private Task<(int ExitCode, string Output, string Error)> EncodeAudioAsync(
        string input,
        string directory,
        int streamIndex,
        int segmentSeconds,
        IReadOnlyList<string> copyCodecs,
        string? sourceCodec,
        AudioConversion conversion,
        int? sourceChannels,
        double startSeconds,
        bool fragmented,
        CancellationToken ct) => _ffmpeg.RunAsync(
        [
            "-y", "-hide_banner", "-loglevel", "warning", ..StartArguments(startSeconds), "-i", input,
            "-map", $"0:a:{streamIndex}", "-vn", "-sn",
            ..(copyCodecs.Contains(PlaybackStreamFacts.NormalizeCodecName(sourceCodec), StringComparer.OrdinalIgnoreCase)
                ? new[] { "-c:a", "copy" }
                : conversion.Arguments(sourceChannels)),
            "-f", "hls", "-hls_time", segmentSeconds.ToString(CultureInfo.InvariantCulture),
            "-hls_playlist_type", "event", "-hls_flags", "temp_file", ..SegmentArguments(directory, fragmented),
            Path.Combine(directory, "index.m3u8"),
        ], ct);

    private async Task<IReadOnlyList<HlsCaption>> PrepareCaptionsAsync(
        Guid assetId,
        string sourcePath,
        string root,
        MediaEngine.Domain.Models.MediaProbeResult probe,
        double startSeconds,
        CancellationToken ct)
    {
        var captionSeconds = Math.Max(1, probe.Duration.TotalSeconds - startSeconds);
        var tracks = await _textTracks.GetByAssetAsync(assetId, TextTrackKind.Subtitles, ct).ConfigureAwait(false);
        var captions = new List<HlsCaption>();
        foreach (var track in tracks.Where(track => File.Exists(track.LocalPath)))
        {
            var index = captions.Count;
            var directory = Path.Combine(root, $"s{index}");
            Directory.CreateDirectory(directory);
            var target = Path.Combine(directory, "caption.vtt");
            if (startSeconds <= 0 && string.Equals(Path.GetExtension(track.LocalPath), ".vtt", StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(track.LocalPath, target, overwrite: true);
            }
            else
            {
                var conversion = await ConvertCaptionAsync(track.LocalPath, "0:s:0", target, startSeconds, ct).ConfigureAwait(false);
                if (conversion.ExitCode != 0)
                {
                    _logger.LogWarning("Managed caption conversion failed for asset {AssetId}: {Error}", assetId, Tail(conversion.Error));
                    DeleteDirectory(directory);
                    continue;
                }
            }
            await WriteCaptionPlaylistAsync(directory, captionSeconds, ct).ConfigureAwait(false);
            captions.Add(new HlsCaption(track.Language, track.IsPreferred));
        }

        // Every subtitle stream of the file, each under its own name (the same one the player's menu shows). Picture streams (PGS, DVD) cannot
        // become text, so they are not listed here; they are burned into the picture when a person chooses one.
        var embedded = PlaybackStreamFacts.BuildEmbeddedSubtitleTracks(assetId, probe.SubtitleStreams);
        var ordered = probe.SubtitleStreams.OrderBy(stream => stream.StreamIndex).ToList();
        // The text streams are read out of the film once, together, in the background (EmbeddedSubtitleCache); the captions of this start are cut
        // from those saved copies, so a big film is no longer read once more for every caption (issue 1166).
        try
        {
            await EmbeddedSubtitleCache.EnsureStarted(_ffmpeg, _logger, assetId, sourcePath,
                ordered.Where(stream => stream.IsText).Select(stream => stream.StreamIndex).ToList()).WaitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Captions never stop a film from playing: without the saved subtitles the converted stream simply has none of its own.
            _logger.LogWarning(ex, "Embedded captions for asset {AssetId} could not be prepared", assetId);
        }
        for (var streamIndex = 0; streamIndex < ordered.Count; streamIndex++)
        {
            var stream = ordered[streamIndex];
            if (!stream.IsText)
            {
                _logger.LogInformation("Embedded caption {StreamIndex} of asset {AssetId} is a picture track ({Codec}); it is listed in the menu and burned in when chosen",
                    stream.StreamIndex, assetId, stream.Codec ?? "unknown");
                continue;
            }
            var saved = EmbeddedSubtitleCache.TryGetReady(assetId, sourcePath, stream.StreamIndex);
            if (saved is null)
            {
                _logger.LogInformation("Embedded caption {StreamIndex} of asset {AssetId} could not be read as text and is left out", stream.StreamIndex, assetId);
                continue;
            }
            var directory = Path.Combine(root, $"s{captions.Count}");
            Directory.CreateDirectory(directory);
            var target = Path.Combine(directory, "caption.vtt");
            if (startSeconds <= 0)
            {
                File.Copy(saved, target, overwrite: true);
            }
            else
            {
                var conversion = await ConvertCaptionAsync(saved, "0:s:0", target, startSeconds, ct).ConfigureAwait(false);
                if (conversion.ExitCode != 0)
                {
                    _logger.LogWarning("Embedded caption conversion failed for asset {AssetId} stream {StreamIndex}: {Error}", assetId, stream.StreamIndex, Tail(conversion.Error));
                    DeleteDirectory(directory);
                    continue;
                }
            }
            await WriteCaptionPlaylistAsync(directory, captionSeconds, ct).ConfigureAwait(false);
            var language = string.IsNullOrWhiteSpace(stream.Language) ? "und" : stream.Language;
            captions.Add(new HlsCaption(language, captions.Count == 0, embedded[streamIndex].DisplayName, stream.IsForced));
        }
        var manifest = Path.Combine(root, "captions.json");
        await File.WriteAllTextAsync(manifest + ".tmp", JsonSerializer.Serialize(captions.Select((caption, index) => new
        {
            language = caption.Language,
            isDefault = caption.IsDefault,
            path = $"s{index}/caption.vtt",
        })), ct).ConfigureAwait(false);
        File.Move(manifest + ".tmp", manifest, overwrite: true);
        return captions;
    }

    private Task<(int ExitCode, string Output, string Error)> ConvertCaptionAsync(
        string input,
        string map,
        string output,
        double startSeconds,
        CancellationToken ct) => _ffmpeg.RunAsync(
        [
            "-y", "-hide_banner", "-loglevel", "warning", ..StartArguments(startSeconds), "-i", input,
            "-map", map, "-c:s", "webvtt", output,
        ], ct);

    private static Task WriteCaptionPlaylistAsync(
        string directory,
        double durationSeconds,
        CancellationToken ct)
    {
        var duration = Math.Max(1, durationSeconds);
        return File.WriteAllTextAsync(Path.Combine(directory, "index.m3u8"), $"""
            #EXTM3U
            #EXT-X-VERSION:3
            #EXT-X-TARGETDURATION:{Math.Ceiling(duration).ToString(CultureInfo.InvariantCulture)}
            #EXT-X-MEDIA-SEQUENCE:0
            #EXTINF:{duration.ToString("0.###", CultureInfo.InvariantCulture)},
            caption.vtt
            #EXT-X-ENDLIST
            """, new UTF8Encoding(false), ct);
    }

    /// <summary>What the stream list says about a copied HEVC picture: where its setup file is, its size and colour range, and the label of its first sound track.</summary>
    private sealed record CopiedPictureFacts(string InitPath, int? Width, int? Height, double? FrameRate, string? VideoRange, IReadOnlyList<string> SoundLabels);

    private static async Task WriteMasterPlaylistAsync(
        string root,
        IReadOnlyList<HlsRenditionProfile> renditions,
        IReadOnlyList<PlaybackTrackDto> audioTracks,
        IReadOnlyList<HlsCaption> captions,
        bool copiedVideo,
        bool fragmented,
        CopiedPictureFacts? copied,
        CancellationToken ct)
    {
        // Pieces in fragmented MP4 need playlist version 7; Apple players refuse a master playlist that says less.
        var builder = new StringBuilder($"#EXTM3U\n#EXT-X-VERSION:{(fragmented ? 7 : 3)}\n#EXT-X-INDEPENDENT-SEGMENTS\n");
        var audioNames = UniqueNames([.. audioTracks.Select((track, index) => Escape(track.DisplayName ?? $"Audio {index + 1}"))]);
        // RFC 8216 section 4.3.4.1.1: one default, and only one automatic choice per language.
        // The first available track stands in until the file's preferred track is ready.
        var defaultAudio = Enumerable.Range(0, audioTracks.Count).FirstOrDefault(index => audioTracks[index].IsDefault);
        var automaticLanguages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (audioTracks.Count > 0)
        {
            automaticLanguages.Add(Escape(audioTracks[defaultAudio].Language ?? "und"));
        }
        for (var index = 0; index < audioTracks.Count; index++)
        {
            var track = audioTracks[index];
            var language = Escape(track.Language ?? "und");
            var isDefault = index == defaultAudio;
            var automatic = isDefault || automaticLanguages.Add(language);
            builder.Append("#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"audio\",NAME=\"")
                .Append(audioNames[index])
                .Append("\",LANGUAGE=\"").Append(language)
                .Append("\",DEFAULT=").Append(isDefault ? "YES" : "NO")
                .Append(",AUTOSELECT=").Append(automatic ? "YES" : "NO")
                .Append(",URI=\"a").Append(index).Append("/index.m3u8\"\n");
        }
        for (var index = 0; index < captions.Count; index++)
        {
            var track = captions[index];
            builder.Append("#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID=\"subs\",NAME=\"")
                .Append(Escape(track.Name ?? track.Language.ToUpperInvariant())).Append("\",LANGUAGE=\"")
                .Append(Escape(track.Language)).Append("\",DEFAULT=")
                .Append(track.IsDefault ? "YES" : "NO")
                .Append(",AUTOSELECT=YES,FORCED=").Append(track.Forced ? "YES" : "NO").Append(",URI=\"s").Append(index).Append("/index.m3u8\"\n");
        }
        for (var index = 0; index < renditions.Count; index++)
        {
            var rendition = renditions[index];
            var bandwidth = (rendition.VideoBitrateKbps + 160L) * 1000;
            builder.Append("#EXT-X-STREAM-INF:BANDWIDTH=").Append(bandwidth);
            // A copied picture keeps the file's own codec and level, which are not known here, so no CODECS guess is written for it.
            if (!copiedVideo)
            {
                var video = AvcCodecFor(rendition.Height);
                builder.Append(audioTracks.Count > 0
                    ? $",CODECS=\"{video},mp4a.40.2\""
                    : $",CODECS=\"{video}\"");
            }
            else if (copied is not null && HevcStreamInfo.CodecLabel(copied.InitPath) is { } hevc)
            {
                // A copied HEVC picture is described from its own setup file; Apple players refuse a 4K HDR one that is not (issue 1510).
                builder.Append(HevcStreamInfo.StreamAttributes(
                    hevc, copied.Width, copied.Height, copied.FrameRate, copied.VideoRange, audioTracks.Count > 0 ? copied.SoundLabels : []));
            }
            if (audioTracks.Count > 0)
            {
                builder.Append(",AUDIO=\"audio\"");
            }

            if (captions.Count > 0)
            {
                builder.Append(",SUBTITLES=\"subs\"");
            }

            builder.Append("\nv").Append(index).Append("/index.m3u8\n");
        }
        await File.WriteAllTextAsync(Path.Combine(root, "master.m3u8.tmp"), builder.ToString(), new UTF8Encoding(false), ct)
            .ConfigureAwait(false);
        File.Move(Path.Combine(root, "master.m3u8.tmp"), Path.Combine(root, "master.m3u8"), true);
    }

    /// <summary>
    /// The names with a number added to any repeat. A stream list that gives two tracks of one group the same name is refused whole by
    /// Apple players, and a film with two sound tracks in one language shows a black screen (issue 1503).
    /// </summary>
    internal static IReadOnlyList<string> UniqueNames(IReadOnlyList<string> names)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(names.Count);
        foreach (var name in names)
        {
            var candidate = name;
            for (var number = 2; !taken.Add(candidate); number++)
            {
                candidate = $"{name} {number}";
            }

            result.Add(candidate);
        }

        return result;
    }

    /// <summary>
    /// Picks the encoder for one start and says where it runs and, when the graphics card was expected but is not used, why not.
    /// Automatic tries the graphics card; the processor is the stated fallback (playback-path D5).
    /// </summary>
    internal static HlsEncoderChoice ChooseEncoder(string configured, HardwareCapabilities hardware)
    {
        var mode = configured.Trim().ToLowerInvariant();
        const string processor = PlaybackEncodePlaces.Processor;
        if (mode is "none" or "cpu")
        {
            return new HlsEncoderChoice("libx264", processor, "Processor only is chosen in Playback settings");
        }

        var wanted = mode switch
        {
            "nvenc" => "h264_nvenc",
            "quicksync" => "h264_qsv",
            "vaapi" => "h264_vaapi",
            "videotoolbox" => "h264_videotoolbox",
            _ => null,
        };
        var available = mode switch
        {
            "nvenc" => hardware.HasNvenc,
            "quicksync" => hardware.HasQuickSync,
            "vaapi" => hardware.HasVaapi,
            "videotoolbox" => hardware.HasVideoToolbox,
            _ => hardware.PreferredEncoder != "libx264",
        };
        if (available)
        {
            return new HlsEncoderChoice(wanted ?? hardware.PreferredEncoder, PlaybackEncodePlaces.GraphicsCard, null);
        }

        var failure = hardware.ProbeFailures.FirstOrDefault(pair => wanted is null || pair.Key == wanted);
        var reason = failure.Key is not null
            ? HardwareReasons.Plain(failure.Value)
            : "No graphics card encoding was found";
        return new HlsEncoderChoice("libx264", processor, reason);
    }

    /// <summary>
    /// One quality right-sized for the player (playback-path D4): the tallest configured quality that does not exceed the source, the
    /// player's own limit or the connection's cap. When a remote or slow connection asks, the next lower quality is added beside it.
    /// </summary>
    internal static IReadOnlyList<HlsRenditionProfile> PickRenditions(AdaptiveHlsSettings settings, int sourceHeight, HlsStartPlan plan)
    {
        var limit = sourceHeight;
        if (plan.MaxHeight is > 0)
        {
            limit = Math.Min(limit, plan.MaxHeight.Value);
        }

        var pool = SelectRenditions(settings, limit);
        if (plan.MaxBitrateKbps is > 0)
        {
            var affordable = pool.Where(r => r.VideoBitrateKbps <= plan.MaxBitrateKbps.Value).ToList();
            pool = affordable.Count > 0 ? affordable : [pool[^1]];
        }

        var chosen = pool[0];
        var picked = new List<HlsRenditionProfile> { chosen };
        if (plan.OfferLowerQuality)
        {
            var lower = pool.FirstOrDefault(r => r.Height < chosen.Height);
            if (lower is not null)
            {
                picked.Add(lower);
            }
        }

        return picked;
    }

    internal static IReadOnlyList<HlsRenditionProfile> SelectRenditions(AdaptiveHlsSettings settings, int sourceHeight)
    {
        var selected = settings.Renditions
            .Where(rendition => rendition.Height <= sourceHeight)
            .OrderByDescending(rendition => rendition.Height)
            .ToList();
        if (selected.Count == 0)
        {
            var height = Math.Max(144, sourceHeight / 2 * 2);
            selected.Add(new HlsRenditionProfile
            {
                Name = $"{height}p",
                Height = height,
                VideoBitrateKbps = 900,
                MaxRateKbps = 1000,
                BufferSizeKbps = 1800,
            });
        }
        return selected;
    }

    private static string BuildProfileKey(AdaptiveHlsSettings settings, HlsStartPlan plan, int audioTrackCount)
    {
        var json = JsonSerializer.Serialize(settings);
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..16];
        var audio = string.Join('+', plan.Decision.CopyAudioCodecs.Order(StringComparer.Ordinal)) + $">{plan.Decision.Conversion.Codec}{plan.Decision.Conversion.MaxChannels}";
        var versions = plan.Versions is { } streams ? $":vers{streams.Fingerprint()}" : string.Empty;
        var version = audioTrackCount > 1 && plan.Versions is null ? 6 : 5;
        return $"progressive-v{version}:{settings.ProfileName}:{plan.Decision.Rung}:h{plan.MaxHeight?.ToString() ?? "-"}:b{plan.MaxBitrateKbps?.ToString() ?? "-"}:{(plan.OfferLowerQuality ? "ladder" : "single")}:a{audio}:burn{plan.BurnSubtitleStreamIndex?.ToString() ?? "-"}:start{(long)plan.StartSeconds}{versions}:{fingerprint}";
    }

    private static bool HasPublishedSegment(string directory)
    {
        var playlist = Path.Combine(directory, "index.m3u8");
        if (!File.Exists(playlist))
        {
            return false;
        }
        try
        {
            return File.ReadLines(playlist).Any(line => !line.StartsWith('#') && !string.IsNullOrWhiteSpace(line)
                && File.Exists(Path.Combine(directory, Path.GetFileName(line.Trim()))));
        }
        catch (IOException) { return false; }
    }

    private string ResolveCacheRoot(TranscodingSettings settings)
    {
        var path = string.IsNullOrWhiteSpace(settings.VariantCachePath) ? ".data/variants" : settings.VariantCachePath;
        var libraryRoot = _configuration.LoadCore().LibraryRoot;
        if (string.IsNullOrWhiteSpace(libraryRoot))
        {
            libraryRoot = AppContext.BaseDirectory;
        }

        return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(libraryRoot, path));
    }

    private static void NormalizePlaylist(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("FFmpeg did not produce the expected HLS playlist.", path);
        }

        var lines = File.ReadAllLines(path);
        for (var index = 0; index < lines.Length; index++)
        {
            if (!string.IsNullOrWhiteSpace(lines[index]) && !lines[index].StartsWith('#'))
            {
                lines[index] = Path.GetFileName(lines[index].Replace('\\', '/'));
            }
        }
        File.WriteAllLines(path + ".normalized", lines, new UTF8Encoding(false));
        File.Move(path + ".normalized", path, true);
    }

    private static void ValidatePackage(string root)
    {
        var master = Path.Combine(root, "master.m3u8");
        if (!File.Exists(master))
        {
            throw new InvalidOperationException("The HLS master playlist was not generated.");
        }

        var playlists = Directory.EnumerateFiles(root, "*.m3u8", SearchOption.AllDirectories).ToList();
        if (playlists.Count < 2 || !Directory.EnumerateFiles(root, "segment_*", SearchOption.AllDirectories).Any(IsSegment))
        {
            throw new InvalidOperationException("The HLS package does not contain playable rendition segments.");
        }

        foreach (var playlist in playlists)
        {
            foreach (var rawLine in File.ReadLines(playlist).Where(line => !string.IsNullOrWhiteSpace(line)))
            {
                var line = rawLine.Trim();
                string? resource = null;
                if (!line.StartsWith('#'))
                {
                    resource = line;
                }
                else
                {
                    const string uriMarker = "URI=\"";
                    var uriStart = line.IndexOf(uriMarker, StringComparison.Ordinal);
                    if (uriStart >= 0)
                    {
                        uriStart += uriMarker.Length;
                        var uriEnd = line.IndexOf('"', uriStart);
                        if (uriEnd > uriStart)
                        {
                            resource = line[uriStart..uriEnd];
                        }
                    }
                }

                if (resource is null)
                {
                    continue;
                }

                var referenced = Path.GetFullPath(Path.Combine(
                    Path.GetDirectoryName(playlist)!,
                    resource.Replace('/', Path.DirectorySeparatorChar)));
                if (!referenced.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    || !File.Exists(referenced))
                {
                    throw new InvalidOperationException($"HLS playlist references missing resource '{resource}'.");
                }
            }
        }
    }

    private static bool IsSegment(string path) => Path.GetExtension(path) is ".ts" or ".m4s";

    private static string ContentTypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".m3u8" => "application/vnd.apple.mpegurl",
        ".ts" => "video/mp2t",
        ".vtt" => "text/vtt; charset=utf-8",
        ".m4s" => "video/iso.segment",
        ".mp4" => "video/mp4",
        ".json" => "application/json",
        _ => "application/octet-stream",
    };

    private void Release(Guid packageId) => _activeReaders.AddOrUpdate(packageId, 0, (_, current) => Math.Max(0, current - 1));

    private static string Escape(string value) => value.Replace("\\", string.Empty).Replace("\"", "'");
    private static string Tail(string value) => value.Length <= 1000 ? value : value[^1000..];
    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private sealed record HlsCaption(string Language, bool IsDefault, string? Name = null, bool Forced = false);
}

public sealed record AdaptiveHlsPreparation(Guid PackageId, string Status, string? Error, AdaptiveHlsRunInfo? Run = null);

/// <summary>How a stream is to be prepared: the ladder's decision plus the connection's limits (playback-path D1, D4).</summary>
/// <param name="Decision">Which rung, and whether picture and sound are copied.</param>
/// <param name="MaxHeight">The tallest picture the player or connection allows, or null for no limit.</param>
/// <param name="MaxBitrateKbps">The most video bitrate the connection can carry, or null.</param>
/// <param name="OfferLowerQuality">True when a remote or slow connection needs a second, lower quality beside the first.</param>
/// <param name="BurnSubtitleRelativeIndex">The picture subtitle to burn into the video, as its position among the file's subtitle streams (0:s:N); null for none.</param>
/// <param name="BurnSubtitleStreamIndex">The same stream by its number in the file; part of the package's identity so each choice keeps its own package.</param>
/// <param name="StartSeconds">Where in the film the conversion starts (a whole number of segments); 0 converts from the beginning. Part of the package's identity.</param>
/// <param name="Owner">Who is watching (profile and device), so a jump drops that viewer's earlier conversion and nobody else's; null for none.</param>
/// <param name="Versions">Set for a film that streams from its ready versions (mobile-versions-of-films D18): one stream across the original, High and Mobile with one sound track. The pictures are cut as they are, so the plan's decision copies the picture.</param>
public sealed record HlsStartPlan(PlaybackDecision Decision, int? MaxHeight = null, int? MaxBitrateKbps = null, bool OfferLowerQuality = false, int? BurnSubtitleRelativeIndex = null, int? BurnSubtitleStreamIndex = null, double StartSeconds = 0, string? Owner = null, HlsVersionStreams? Versions = null)
{
    /// <summary>What a caller with no ladder (an older cast path) gets: encode the picture, copy nothing.</summary>
    public static HlsStartPlan EncodeDefault { get; } = new(new PlaybackDecision(PlaybackRungs.EncodePicture, "The player needs a prepared stream", false, []));
}

/// <summary>One conversion that is running now: whose it is, where it started and how to stop it.</summary>
internal sealed record RunningStart(Guid AssetId, string? Owner, double StartSeconds, Func<Task> Cancel);

/// <summary>The encoder one start uses, where it runs, and why the graphics card was not used when it was expected.</summary>
public sealed record HlsEncoderChoice(string Encoder, string RanOn, string? FallbackReason);

/// <summary>A live view of one package being prepared. Written by the packager, read (as a snapshot) for the manifest.</summary>
public sealed class AdaptiveHlsRunInfo
{
    public bool WaitingForSlot { get; set; }
    public string Encoder { get; set; } = "libx264";
    public string RanOn { get; set; } = PlaybackEncodePlaces.Processor;
    public string? FallbackReason { get; set; }

    /// <summary>Where the HDR-to-SDR colour conversion runs (a <see cref="PlaybackEncodePlaces"/> value); <see cref="PlaybackEncodePlaces.None"/> when the colours are not converted.</summary>
    public string ToneMapRanOn { get; set; } = PlaybackEncodePlaces.None;
    public int? PercentPrepared { get; init; }
    internal double DurationSeconds { get; set; }

    internal AdaptiveHlsRunInfo Snapshot(int? percent) => new()
    {
        WaitingForSlot = WaitingForSlot,
        Encoder = Encoder,
        RanOn = RanOn,
        FallbackReason = FallbackReason,
        ToneMapRanOn = ToneMapRanOn,
        PercentPrepared = percent,
        DurationSeconds = DurationSeconds,
    };
}

/// <summary>
/// Limits how many streams are prepared at once. Unlike a fixed semaphore, the limit is asked for again each time, so a change to
/// "Maximum active encodes" applies to the next start without restarting the Engine.
/// </summary>
public sealed class EncodeSlotGate(Func<int> limit)
{
    private readonly object _gate = new();
    private int _active;

    /// <summary>How many may run at once right now.</summary>
    public int Limit => Math.Max(1, limit());

    public async Task WaitAsync(CancellationToken ct)
    {
        while (true)
        {
            lock (_gate)
            {
                if (_active < Math.Max(1, limit()))
                {
                    _active++;
                    return;
                }
            }

            await Task.Delay(500, ct).ConfigureAwait(false);
        }
    }

    /// <summary>True when a slot is free right now.</summary>
    public bool HasFreeSlot
    {
        get
        {
            lock (_gate)
            {
                return _active < Math.Max(1, limit());
            }
        }
    }

    /// <summary>Takes a slot only when one is free right now; false when every slot is in use. Background work uses this so it never queues ahead of a viewer.</summary>
    public bool TryAcquire()
    {
        lock (_gate)
        {
            if (_active < Math.Max(1, limit()))
            {
                _active++;
                return true;
            }

            return false;
        }
    }

    public void Release()
    {
        lock (_gate)
        {
            _active = Math.Max(0, _active - 1);
        }
    }
}

public sealed class HlsResourceLease(Stream stream, string contentType, Action release) : IAsyncDisposable
{
    public Stream Stream { get; } = stream;
    public string ContentType { get; } = contentType;

    public async ValueTask DisposeAsync()
    {
        await Stream.DisposeAsync().ConfigureAwait(false);
        release();
    }
}
