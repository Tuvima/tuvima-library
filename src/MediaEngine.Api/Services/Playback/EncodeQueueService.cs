using System.Text.Json;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Api.Services.Playback;

public sealed class EncodeQueueService : BackgroundService
{
    private readonly PlaybackStateRepository _state;
    private readonly IMediaAssetRepository _assets;
    private readonly IFFmpegService _ffmpeg;
    private readonly IConfigurationLoader _config;
    private readonly ILogger<EncodeQueueService> _logger;
    private int _encoding;
    private readonly PlaybackActivityRegistry? _activity;
    private readonly EncodeSlotGate? _slots;
    private readonly IProfileRepository? _profiles;
    private readonly INotificationPublisher _notifications;
    private int _failuresInARow;

    // Names this running Engine on the jobs it claims. A new process gets a new name, so a job still claimed under an old one was abandoned.
    private readonly string _leaseOwner = $"encode-{Guid.NewGuid():N}";

    /// <summary>The owner name this service records on the jobs it claims.</summary>
    internal string LeaseOwner => _leaseOwner;

    /// <summary>How long a claim lasts before it must be renewed. Shortened in tests.</summary>
    internal TimeSpan LeaseDuration { get; init; } = EncodeJobLease.Duration;

    /// <summary>How often a claim is renewed while its job runs. Shortened in tests.</summary>
    internal TimeSpan LeaseRenewInterval { get; init; } = EncodeJobLease.RenewInterval;

    /// <summary>How many prepared copies must fail one after another before an administrator is told.</summary>
    internal const int FailuresBeforeAlert = 3;

    public EncodeQueueService(
        PlaybackStateRepository state,
        IMediaAssetRepository assets,
        IFFmpegService ffmpeg,
        IConfigurationLoader config,
        ILogger<EncodeQueueService> logger,
        PlaybackActivityRegistry? activity = null,
        EncodeSlotGate? slots = null,
        IProfileRepository? profiles = null,
        INotificationPublisher? notifications = null)
    {
        _notifications = notifications ?? NullNotificationPublisher.Instance;
        _activity = activity;
        _slots = slots;
        _profiles = profiles;
        _state = state;
        _assets = assets;
        _ffmpeg = ffmpeg;
        _config = config;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Conversions the previous Engine was part-way through are put back before the first one is claimed.
        try
        {
            await RecoverAbandonedJobsAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Encode queue recovery failed during startup");
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await ProcessNextJobAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Encode queue monitor failed");
            }
        }
    }

    // One bad file is not news; a run of them usually means the tool or the drive is the problem.
    private void NoteFailure()
    {
        if (Interlocked.Increment(ref _failuresInARow) == FailuresBeforeAlert)
        {
            _notifications.Publish(new NotificationRequest(
                NotificationEventIds.EncodeFailedRepeatedly,
                "encode",
                "Several videos in a row could not be prepared for playback. Check that FFmpeg and the drive are healthy."));
        }
    }

    /// <summary>True while an offline encode job is running. A read-only signal for low-priority background work.</summary>
    public bool IsEncoding => Volatile.Read(ref _encoding) != 0;

    /// <summary>
    /// Puts back running jobs nobody is working on (claimed by an Engine that has since stopped, or whose lease lapsed) and removes the
    /// half-written output of those attempts, so the next attempt starts clean.
    /// </summary>
    internal async Task RecoverAbandonedJobsAsync(CancellationToken ct)
    {
        var recovered = await _state.RecoverAbandonedEncodeJobsAsync(_leaseOwner, ct);
        foreach (var job in recovered)
        {
            DeleteJobFolder(job.Id, Path.Combine(ResolveVariantRoot(), job.AssetId.ToString("N"), SanitizeSegment(job.ProfileKey), job.Id.ToString("N")));
            if (job.Failed)
            {
                NoteFailure();
            }

            _logger.LogWarning(
                job.Failed
                    ? "Encode job {JobId} was interrupted too many times and was failed"
                    : "Encode job {JobId} was abandoned by an earlier run and was queued again",
                job.Id);
        }
    }

    internal async Task ProcessNextJobAsync(CancellationToken ct)
    {
        // The lease check on claim: nothing a worker still holds is offered again, and anything abandoned is offered before a new claim.
        await RecoverAbandonedJobsAsync(ct);

        var job = await _state.LeaseNextEncodeJobAsync(_leaseOwner, LeaseDuration, ct);
        if (job is null)
        {
            return;
        }

        // The claim is renewed while the job waits for a slot and runs, so a long conversion is never mistaken for an abandoned one.
        using var heartbeatStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var leaseLost = new CancellationTokenSource();
        var heartbeat = KeepLeaseAsync(job.Id, leaseLost, heartbeatStop.Token);
        try
        {
            await RunClaimedJobAsync(job, leaseLost.Token, ct);
        }
        finally
        {
            await heartbeatStop.CancelAsync();
            await heartbeat;
        }
    }

    private async Task KeepLeaseAsync(Guid jobId, CancellationTokenSource leaseLost, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(LeaseRenewInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                try
                {
                    if (!await _state.RenewEncodeJobLeaseAsync(jobId, _leaseOwner, LeaseDuration, stop))
                    {
                        // Someone else now owns the job (it was put back): stop working on it rather than racing the new attempt.
                        _logger.LogWarning("Encode job {JobId} is no longer held by this Engine; stopping its conversion", jobId);
                        await leaseLost.CancelAsync();
                        return;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Could not renew the claim on encode job {JobId}", jobId);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // The job finished or the Engine is stopping: nothing left to renew.
        }
    }

    private async Task RunClaimedJobAsync(LeasedEncodeJob job, CancellationToken leaseLost, CancellationToken ct)
    {
        if (!_ffmpeg.IsAvailable)
        {
            await _state.FailEncodeJobAsync(job.Id, "FFmpeg is not available on this Engine.", ct, _leaseOwner);
            return;
        }

        var asset = await _assets.FindByIdAsync(job.AssetId, ct);
        if (asset is null || !File.Exists(asset.FilePathRoot))
        {
            await _state.FailEncodeJobAsync(job.Id, "Source asset is missing.", ct, _leaseOwner);
            return;
        }

        var outputPath = BuildOutputPath(job, asset.FilePathRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

        var probe = await LoadProbeAsync(asset.Id, asset.ContentHash, asset.FilePathRoot, ct);
        var args = BuildArguments(asset.FilePathRoot, outputPath, job.ProfileKey, probe);
        _logger.LogInformation("Starting encode job {JobId} for asset {AssetId} with profile {ProfileKey}", job.Id, job.AssetId, job.ProfileKey);

        // Stop in Playing now cancels this one job; it goes back to "cancelled" and can be requested again (playing-now spec WP1, D8).
        using var stopSource = CancellationTokenSource.CreateLinkedTokenSource(ct, leaseLost);
        var requestedBy = job.OwnerProfileId is { } owner && _profiles is not null
            ? (await _profiles.GetByIdAsync(owner, ct))?.DisplayName
            : null;
        var tracked = _activity?.BeginEncode(
            job.Id, PlayingNowKinds.OfflineEncode, job.AssetId, () => stopSource.CancelAsync(),
            quality: QualityWords(job.ProfileKey), requestedBy: requestedBy, title: "A copy for a phone");
        var slotHeld = false;
        Interlocked.Exchange(ref _encoding, 1);
        try
        {
            if (_slots is not null)
            {
                await _slots.WaitAsync(stopSource.Token);
                slotHeld = true;
            }

            if (tracked is not null)
            {
                tracked.WaitingForSlot = false;
                tracked.Step = job.ProfileKey.Equals("audio-mobile", StringComparison.OrdinalIgnoreCase) ? PlayingNowSteps.ConvertingAudio : PlayingNowSteps.EncodingPicture;
                tracked.Heaviness = null;
            }

            var result = await _ffmpeg.RunAsync(args, stopSource.Token);
            if (leaseLost.IsCancellationRequested)
            {
                throw new OperationCanceledException(leaseLost);
            }

            if (result.ExitCode != 0 || !File.Exists(outputPath))
            {
                await _state.FailEncodeJobAsync(job.Id, string.IsNullOrWhiteSpace(result.Error) ? "FFmpeg failed." : result.Error, ct, _leaseOwner);
                DeleteJobFolder(job, outputPath);
                NoteFailure();
                return;
            }

            Interlocked.Exchange(ref _failuresInARow, 0);

            var metadata = MetadataFor(job.ProfileKey, outputPath);
            var completed = await _state.CompleteEncodeJobAsync(
                job,
                outputPath,
                metadata.DisplayName,
                metadata.Container,
                metadata.VideoCodec,
                metadata.AudioCodec,
                metadata.Width,
                metadata.Height,
                metadata.BitrateKbps,
                // A prepared variant lives for variant_retention_days; the cleanup service removes it once this passes.
                DateTimeOffset.UtcNow.AddDays(Math.Max(1, _config.LoadTranscoding().VariantRetentionDays)),
                ct,
                _leaseOwner);
            if (!completed)
            {
                // Cancelled or put back while it ran: the job no longer wants this copy, and the cleanup pass sweeps the folder.
                _logger.LogWarning("Encode job {JobId} finished but is no longer held by this Engine; its copy was not recorded", job.Id);
                return;
            }
        }
        catch (OperationCanceledException) when (leaseLost.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // The job was handed to a newer attempt while this one ran. That attempt owns the job row and its folder now, so touch neither.
            _logger.LogWarning("Encode job {JobId} was taken over; this attempt was stopped", job.Id);
            return;
        }
        catch (OperationCanceledException) when (stopSource.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // Stopped by an administrator: the half-written copy goes, the job is cancelled, nothing else changes.
            DeleteJobFolder(job, outputPath);
            await _state.CancelEncodeJobAsync(job.Id, null, null, CancellationToken.None, _leaseOwner);
            _logger.LogInformation("Encode job {JobId} was stopped", job.Id);
            return;
        }
        catch
        {
            // Interrupted or crashed mid-encode: nothing owns the half-written folder, so remove it before the error moves on.
            DeleteJobFolder(job, outputPath);
            throw;
        }
        finally
        {
            Interlocked.Exchange(ref _encoding, 0);
            _activity?.EndEncode(job.Id);
            if (slotHeld)
            {
                _slots!.Release();
            }
        }

        _logger.LogInformation("Completed encode job {JobId} at {OutputPath}", job.Id, outputPath);
    }

    /// <summary>
    /// What is known about the source picture (bit depth and HDR), read the way live conversion reads it: the stored inspection first, then
    /// a fresh look at the file. Null when neither is available; the copy is then made as ordinary 8-bit video.
    /// </summary>
    private async Task<MediaProbeResult?> LoadProbeAsync(Guid assetId, string contentHash, string filePath, CancellationToken ct)
    {
        try
        {
            var stored = await _state.GetInspectionMetadataAsync(assetId, contentHash, ct);
            if (!string.IsNullOrWhiteSpace(stored) && JsonSerializer.Deserialize<MediaProbeResult>(stored) is { } probe)
            {
                return probe;
            }
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "The stored inspection of asset {AssetId} could not be read; the file is inspected again", assetId);
        }

        return await _ffmpeg.ProbeAsync(filePath, ct);
    }

    /// <summary>
    /// Removes the job's own output folder (<c>.../&lt;asset&gt;/&lt;profile&gt;/&lt;jobId&gt;</c>) after a failed or interrupted
    /// encode. Guarded: only a folder named for this job, inside the variant cache, is ever deleted.
    /// </summary>
    private void DeleteJobFolder(LeasedEncodeJob job, string outputPath) =>
        DeleteJobFolder(job.Id, Path.GetDirectoryName(outputPath)!);

    private void DeleteJobFolder(Guid jobId, string jobFolder)
    {
        try
        {
            var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(jobFolder));
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ResolveVariantRoot()));
            if (string.Equals(Path.GetFileName(folder), jobId.ToString("N"), StringComparison.OrdinalIgnoreCase)
                && folder.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the cleanup pass also sweeps job folders that nothing owns once they are old enough.
            _logger.LogWarning(ex, "Could not remove the output folder of failed encode job {JobId}", jobId);
        }
    }

    private static string QualityWords(string profileKey) => profileKey.ToLowerInvariant() switch
    {
        "mobile-small" => "Small",
        "mobile-standard" => "Standard",
        "audio-mobile" => "Audio",
        "tv-adaptive-hls" => "TV",
        _ => profileKey,
    };

    private string ResolveVariantRoot()
    {
        var transcoding = _config.LoadTranscoding();
        var root = _config.LoadCore().LibraryRoot;
        if (string.IsNullOrWhiteSpace(root))
        {
            root = AppContext.BaseDirectory;
        }

        return string.IsNullOrWhiteSpace(transcoding.VariantCachePath)
            ? Path.Combine(root, ".data", "variants")
            : Path.IsPathRooted(transcoding.VariantCachePath)
                ? transcoding.VariantCachePath
                : Path.Combine(root, transcoding.VariantCachePath);
    }

    private string BuildOutputPath(LeasedEncodeJob job, string sourcePath)
    {
        var profile = SanitizeSegment(job.ProfileKey);
        var extension = job.ProfileKey.Equals("audio-mobile", StringComparison.OrdinalIgnoreCase)
            ? ".m4a"
            : job.ProfileKey.Equals("tv-adaptive-hls", StringComparison.OrdinalIgnoreCase)
                ? ".m3u8"
                : ".mp4";

        var fileName = $"{Path.GetFileNameWithoutExtension(sourcePath)}.{profile}{extension}";
        var variantRoot = ResolveVariantRoot();

        // The job id keeps two people's variants of the same file (same asset and profile key) from sharing one path.
        return Path.Combine(variantRoot, job.AssetId.ToString("N"), profile, job.Id.ToString("N"), fileName);
    }

    /// <summary>
    /// The ffmpeg arguments for one offline copy. Every picture comes out as 8-bit H.264 with normal colour (issue 1490): the filter chain is
    /// the one live conversion uses, which also tone-maps an HDR source, and a tone-mapped picture is tagged as ordinary SDR so the HDR labels
    /// are not carried over. <paramref name="encoder"/> may also be <c>h264_videotoolbox</c>, which takes the same 8-bit input but is steered by
    /// a bitrate rather than a quality number.
    /// </summary>
    internal static string BuildArguments(string inputPath, string outputPath, string profileKey, MediaProbeResult? probe = null, string encoder = "libx264")
    {
        var input = Quote(inputPath);
        var output = Quote(outputPath);

        return profileKey.ToLowerInvariant() switch
        {
            "mobile-small" => $"-y -i {input} -map 0:v:0? -map 0:a:0? {VideoArguments(encoder, probe, 540, 29, 1200)} -c:a aac -b:a 128k -movflags +faststart {output}",
            "mobile-standard" => $"-y -i {input} -map 0:v:0? -map 0:a:0? {VideoArguments(encoder, probe, 720, 26, 2500)} -c:a aac -b:a 160k -movflags +faststart {output}",
            "audio-mobile" => $"-y -i {input} -vn -c:a aac -b:a 96k {output}",
            "tv-adaptive-hls" => $"-y -i {input} -map 0:v:0? -map 0:a:0? {VideoArguments(encoder, probe, null, 23, 6000)} -c:a aac -b:a 192k -f hls -hls_time 6 -hls_playlist_type vod {output}",
            _ => $"-y -i {input} -map 0:v:0? -map 0:a:0? {VideoArguments(encoder, probe, 720, 26, 2500)} -c:a aac -b:a 160k -movflags +faststart {output}",
        };
    }

    /// <summary>
    /// The picture half of an offline copy's arguments. A null height keeps the source size (the TV copy); the filter then only forces 8-bit,
    /// or, for an HDR source, tones it down at the source's own height.
    /// </summary>
    private static string VideoArguments(string encoder, MediaProbeResult? probe, int? height, int crf, int videoBitrateKbps)
    {
        var transfer = probe?.ColorTransfer?.Trim().ToLowerInvariant();
        var hdr = PlaybackChoiceRules.IsHdr(probe);
        var filterHeight = height ?? (hdr && probe?.Height is > 0 and var sourceHeight ? sourceHeight : (int?)null);
        var filter = filterHeight is { } h ? AdaptiveHlsService.BuildVideoFilter(h, transfer) : "format=yuv420p";

        var arguments = encoder == "libx264"
            ? $"-c:v libx264 -preset veryfast -crf {crf} -vf {filter}"
            : $"-c:v {encoder} -b:v {videoBitrateKbps}k -maxrate {videoBitrateKbps}k -bufsize {videoBitrateKbps * 2}k -profile:v main -vf {filter}";
        return hdr && filterHeight is not null
            ? $"{arguments} -color_primaries bt709 -color_trc bt709 -colorspace bt709"
            : arguments;
    }

    private static EncodeOutputMetadata MetadataFor(string profileKey, string outputPath) => profileKey.ToLowerInvariant() switch
    {
        "mobile-small" => new("Mobile small", "mp4", "h264", "aac", null, 540, null),
        "mobile-standard" => new("Mobile standard", "mp4", "h264", "aac", null, 720, null),
        "audio-mobile" => new("Audio mobile", "m4a", null, "aac", null, null, 96),
        "tv-adaptive-hls" => new("TV adaptive HLS", "hls", "h264", "aac", null, null, null),
        _ => new(profileKey, Path.GetExtension(outputPath).TrimStart('.'), "h264", "aac", null, null, null),
    };

    private static string Quote(string value) => $"\"{value.Replace("\"", "\\\"")}\"";

    private static string SanitizeSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = value.Select(ch => invalid.Contains(ch) ? '-' : ch).ToArray();
        return new string(chars);
    }

    private sealed record EncodeOutputMetadata(
        string DisplayName,
        string Container,
        string? VideoCodec,
        string? AudioCodec,
        int? Width,
        int? Height,
        int? BitrateKbps);
}
