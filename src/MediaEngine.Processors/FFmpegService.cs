using System.Diagnostics;
using System.Text.Json;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Processors;

/// <summary>
/// Locates FFmpeg binaries and exposes probing and command execution.
///
/// <para>
/// <b>Auto-detection order (first found wins):</b>
/// <list type="number">
///   <item>Explicit paths from <c>config/transcoding.json</c> — authoritative deployment configuration.</item>
///   <item><c>tools/ffmpeg/</c> in the Tuvima data folder — where a fetched copy lives.</item>
///   <item><c>tools/ffmpeg/</c> relative to the app base directory — self-contained deployment.</item>
///   <item>System PATH — user-managed system-wide installation.</item>
///   <item>The operating system's standard install folders.</item>
/// </list>
/// </para>
/// <para>
/// All detection state lives in one immutable snapshot that <see cref="Redetect"/> replaces atomically. Every
/// member reads the snapshot once per call, so a job already running keeps the paths it started with.
/// </para>
/// </summary>
public sealed class FFmpegService : IFFmpegService
{
    private readonly ILogger<FFmpegService> _logger;
    private readonly IConfigurationLoader _config;
    private readonly FFmpegEnvironment _environment;
    private readonly object _redetectGate = new();
    private FFmpegInstallation _installation;

    public string? FfmpegPath => Current.FfmpegPath;
    public string? FfprobePath => Current.FfprobePath;
    public bool IsAvailable => Current.IsAvailable;

    public HardwareCapabilities HardwareCapabilities => Current.Hardware;

    public FFmpegDetection Detection => Current.Detection;

    internal FFmpegInstallation Current => Volatile.Read(ref _installation);

    public FFmpegService(
        IConfigurationLoader config,
        TuvimaDataPaths dataPaths,
        ILogger<FFmpegService> logger,
        FFmpegEnvironment? environment = null)
    {
        _config = config;
        _logger = logger;
        _environment = environment ?? FFmpegEnvironment.Current(dataPaths.Root);
        if (_environment.IgnoreInstalled)
        {
            RemoveFetchedCopy();
        }

        _installation = Detect(config.LoadTranscoding(), previous: null);
        LogOutcome(_installation);
    }

    public bool Redetect()
    {
        lock (_redetectGate)
        {
            var previous = Current;
            var next = Detect(_config.LoadTranscoding(), previous);
            Volatile.Write(ref _installation, next);
            if (!string.Equals(previous.FfmpegPath, next.FfmpegPath, StringComparison.Ordinal)
                || !string.Equals(previous.FfprobePath, next.FfprobePath, StringComparison.Ordinal))
            {
                LogOutcome(next);
            }

            return next.IsAvailable;
        }
    }

    public HardwareCapabilities RetestHardware()
    {
        lock (_redetectGate)
        {
            var previous = Current;
            if (!previous.IsAvailable || previous.FfmpegPath is null)
            {
                return previous.Hardware;
            }

            var hardware = DetectHardware(previous.FfmpegPath, previous.HardwareMode);
            Volatile.Write(ref _installation, previous with { Hardware = hardware });
            _logger.LogInformation(
                "Hardware test: {Accel} (preferred encoder: {Enc}){Failures}",
                hardware.DetectedAccelerator ?? "none (software)",
                hardware.PreferredEncoder,
                hardware.ProbeFailures.Count == 0
                    ? string.Empty
                    : " Failed: " + string.Join("; ", hardware.ProbeFailures.Select(f => $"{f.Key}: {f.Value}")));
            return hardware;
        }
    }

    // ─────────────────────────────────────────────────────────────────────────

    public async Task<MediaProbeResult?> ProbeAsync(string filePath, CancellationToken ct = default)
    {
        var installation = Current;
        if (!installation.IsAvailable || !File.Exists(filePath))
        {
            return null;
        }

        string[] args = ["-v", "quiet", "-print_format", "json", "-show_format", "-show_streams", "-show_chapters", "-i", filePath];
        var (exit, stdout, _) = await RunProcessAsync(installation.FfprobePath!, args, ct).ConfigureAwait(false);
        if (exit != 0 || string.IsNullOrWhiteSpace(stdout))
        {
            return null;
        }

        return ParseProbeJson(stdout, filePath);
    }

    public async Task<(int ExitCode, string Output, string Error)> RunAsync(
        string arguments, CancellationToken ct = default)
    {
        var installation = Current;
        if (!installation.IsAvailable)
        {
            throw new InvalidOperationException("FFmpeg is not available. Check tools/ffmpeg/ or system PATH.");
        }

        return await RunProcessAsync(installation.FfmpegPath!, arguments, ct).ConfigureAwait(false);
    }

    public async Task<(int ExitCode, string Output, string Error)> RunAsync(
        IReadOnlyList<string> arguments, CancellationToken ct = default)
    {
        var installation = Current;
        if (!installation.IsAvailable)
        {
            throw new InvalidOperationException("FFmpeg is not available. Check tools/ffmpeg/ or system PATH.");
        }

        return await RunProcessAsync(installation.FfmpegPath!, arguments, ct).ConfigureAwait(false);
    }

    public Task<(int ExitCode, string Output, string Error)> RunBackgroundAsync(
        IReadOnlyList<string> arguments, CancellationToken ct = default)
    {
        var installation = Current;
        if (!installation.IsAvailable)
        {
            throw new InvalidOperationException("FFmpeg is not available.");
        }

        return RunProcessAsync(installation.FfmpegPath!, arguments, ct, background: true);
    }

    public async Task<(int ExitCode, string Output, string Error)> RunBackgroundAsync(
        string arguments, CancellationToken ct = default)
    {
        var installation = Current;
        if (!installation.IsAvailable)
        {
            throw new InvalidOperationException("FFmpeg is not available. Check tools/ffmpeg/ or system PATH.");
        }

        return await RunProcessAsync(installation.FfmpegPath!, arguments, ct, ProcessPriorityClass.BelowNormal).ConfigureAwait(false);
    }

    public async Task<(int ExitCode, string Output, string Error)> RunBackgroundAsync(
        string arguments, Action<BackgroundProcessStart> started, CancellationToken ct)
    {
        var installation = Current;
        if (!installation.IsAvailable)
        {
            throw new InvalidOperationException("FFmpeg is not available. Check tools/ffmpeg/ or system PATH.");
        }

        return await RunProcessAsync(installation.FfmpegPath!, arguments, ct, ProcessPriorityClass.BelowNormal, started).ConfigureAwait(false);
    }

    // ── Private helpers ───────────────────────────────────────────────────────

    /// <summary>
    /// The development switch asks for a fresh start: the copy the Library itself fetched earlier is removed so it has to be
    /// downloaded again. Only that one folder is touched.
    /// </summary>
    private void RemoveFetchedCopy()
    {
        if (string.IsNullOrWhiteSpace(_environment.DataRoot))
        {
            return;
        }

        var folder = Path.Combine(_environment.DataRoot, "tools", "ffmpeg");
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
                _logger.LogWarning("{Variable} is on, so the FFmpeg copy in {Folder} was removed to test a fresh download.",
                    FFmpegEnvironment.FreshToolsVariable, folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "{Variable} is on, but the FFmpeg copy in {Folder} could not be removed.",
                FFmpegEnvironment.FreshToolsVariable, folder);
        }
    }

    private FFmpegInstallation Detect(TranscodingSettings settings, FFmpegInstallation? previous)
    {
        var ffmpeg = ResolveBinary("ffmpeg", settings.FfmpegBinaryPath, _environment);
        var ffprobe = ResolveBinary("ffprobe", settings.FfprobeBinaryPath, _environment);
        var available = ffmpeg.Path is not null && ffprobe.Path is not null;
        var detection = new FFmpegDetection(
            available ? ffmpeg.Source : FFmpegDetectionSource.None,
            ffmpeg.ExplicitPathMissing || ffprobe.ExplicitPathMissing,
            Version: null);
        var mode = settings.HardwareAcceleration;

        // Hardware probing starts several processes, so keep the earlier answer while the tool has not moved. A new copy of FFmpeg
        // at the same place (an update) counts as moved, so the graphics test runs again after every install (playback-path spec D11).
        var stamp = available ? BinaryStamp(ffmpeg.Path!) : null;
        var hardware = !available
            ? new HardwareCapabilities()
            : KeepsHardwareAnswer(previous, ffmpeg.Path, mode, stamp)
                ? previous!.Hardware
                : DetectHardware(ffmpeg.Path!, mode);
        return new FFmpegInstallation(ffmpeg.Path, ffprobe.Path, hardware, mode, detection, stamp);
    }

    /// <summary>Whether the earlier hardware answer still stands: the same FFmpeg file (same place, size and write time) and the same hardware choice.</summary>
    internal static bool KeepsHardwareAnswer(FFmpegInstallation? previous, string? ffmpegPath, string mode, string? stamp) =>
        previous is { IsAvailable: true } && previous.FfmpegPath == ffmpegPath && previous.HardwareMode == mode && previous.BinaryStamp == stamp;

    /// <summary>A short fingerprint of the FFmpeg file (its size and last write time) so an update in place is noticed; null when it cannot be read.</summary>
    internal static string? BinaryStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? $"{info.Length}:{info.LastWriteTimeUtc.Ticks}" : null;
        }
        catch (IOException)
        {
            // A file that cannot be read has no fingerprint; the graphics test then simply runs again next time.
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            // Same as above: no fingerprint, so the answer is not reused.
            return null;
        }
    }

    private void LogOutcome(FFmpegInstallation installation)
    {
        if (!installation.IsAvailable)
        {
            _logger.LogWarning(
                "FFmpeg binaries not found. Check explicit transcoding paths, tools/ffmpeg/, " +
                "or the system PATH. Transcoding and video metadata extraction are disabled.");
            return;
        }

        _logger.LogInformation(
            "FFmpeg located: {Path} (found via {Source})", installation.FfmpegPath, installation.Detection.Source);
        _logger.LogInformation(
            "Hardware acceleration: {Accel} (preferred encoder: {Enc})",
            installation.Hardware.DetectedAccelerator ?? "none (software)",
            installation.Hardware.PreferredEncoder);
    }

    internal readonly record struct BinaryResolution(string? Path, FFmpegDetectionSource Source, bool ExplicitPathMissing);

    internal static BinaryResolution ResolveBinary(string name, string? configuredPath, FFmpegEnvironment environment)
    {
        // 1. An explicit deployment path is authoritative. Do not silently
        // hide a stale container/NAS configuration by falling back elsewhere.
        // (The development fresh-tools switch ignores it, so the download is the only way in.)
        if (!environment.IgnoreInstalled && !string.IsNullOrWhiteSpace(configuredPath))
        {
            return File.Exists(configuredPath)
                ? new BinaryResolution(Path.GetFullPath(configuredPath), FFmpegDetectionSource.ExplicitPath, false)
                : new BinaryResolution(null, FFmpegDetectionSource.None, true);
        }

        var exe = OperatingSystem.IsWindows() ? $"{name}.exe" : name;

        // 2. tools/ffmpeg/ in the Tuvima data folder
        if (!string.IsNullOrWhiteSpace(environment.DataRoot))
        {
            var fetched = Path.Combine(environment.DataRoot, "tools", "ffmpeg", exe);
            if (File.Exists(fetched))
            {
                return new BinaryResolution(fetched, FFmpegDetectionSource.DataFolder, false);
            }
        }

        // The development fresh-tools switch looks nowhere else.
        if (environment.IgnoreInstalled)
        {
            return new BinaryResolution(null, FFmpegDetectionSource.None, false);
        }

        // 3. tools/ffmpeg/ relative to app base directory
        // Walk up from bin/Debug/net10.0/ to repo root looking for tools/ffmpeg/
        var dir = new DirectoryInfo(environment.BaseDirectory);
        for (int depth = 0; depth < 6; depth++)
        {
            if (dir is null)
            {
                break;
            }

            var candidate = Path.Combine(dir.FullName, "tools", "ffmpeg", exe);
            if (File.Exists(candidate))
            {
                return new BinaryResolution(candidate, FFmpegDetectionSource.AppFolder, false);
            }

            dir = dir.Parent;
        }

        // 4. System PATH
        var onPath = FindIn(environment.PathDirectories, exe);
        if (onPath is not null)
        {
            return new BinaryResolution(onPath, FFmpegDetectionSource.SystemPath, false);
        }

        // 5. The operating system's standard install folders
        var standard = FindIn(environment.StandardFolders, exe);
        return standard is not null
            ? new BinaryResolution(standard, FFmpegDetectionSource.StandardFolder, false)
            : new BinaryResolution(null, FFmpegDetectionSource.None, false);
    }

    private static string? FindIn(IEnumerable<string> folders, string exe) => folders
        .Select(folder => Path.Combine(folder, exe))
        .FirstOrDefault(File.Exists);

    private HardwareCapabilities DetectHardware(string ffmpegPath, string mode)
    {
        try
        {
            mode = mode.Trim().ToLowerInvariant();
            // Query available encoders synchronously at startup.
            var psi = new ProcessStartInfo(ffmpegPath, "-hide_banner -encoders")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p is null)
            {
                return new HardwareCapabilities();
            }

            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(10_000);
            var muxers = QueryCapabilityOutput(ffmpegPath, "-hide_banner -muxers");
            var filters = QueryCapabilityOutput(ffmpegPath, "-hide_banner -filters");

            bool hasNvenc = ListsCapability(output, "h264_nvenc");
            bool hasQsv = ListsCapability(output, "h264_qsv");
            bool hasVaapi = ListsCapability(output, "h264_vaapi");
            bool hasVideoToolbox = ListsCapability(output, "h264_videotoolbox");
            bool hasLibx264 = ListsCapability(output, "libx264");
            bool hasAac = ListsCapability(output, "aac");
            bool hasWebVtt = ListsCapability(output, "webvtt");
            bool hasHls = ListsCapability(muxers, "hls");

            var failures = new Dictionary<string, string>();
            hasNvenc = hasNvenc && ProbeEncoder(ffmpegPath, "h264_nvenc", failures);
            hasQsv = hasQsv && ProbeEncoder(ffmpegPath, "h264_qsv", failures);
            hasVaapi = hasVaapi && ProbeEncoder(ffmpegPath, "h264_vaapi", failures);
            hasVideoToolbox = hasVideoToolbox && ProbeEncoder(ffmpegPath, "h264_videotoolbox", failures);

            // If mode is "auto", pick best; if mode is explicit, honour it.
            bool softwareOnly = mode is "none" or "cpu";
            bool useNvenc = !softwareOnly && hasNvenc && (mode is "auto" or "nvenc");
            bool useQsv = !softwareOnly && hasQsv && (mode is "auto" or "quicksync") && !useNvenc;
            bool useVaapi = !softwareOnly && hasVaapi && (mode is "auto" or "vaapi") && !useNvenc && !useQsv;

            bool useVideoToolbox = !softwareOnly && hasVideoToolbox && (mode is "auto" or "videotoolbox") && !useNvenc && !useQsv && !useVaapi;

            // A graphics encoder converts HDR colours on the card only when FFmpeg also lists the matching filter (NVIDIA tonemap_cuda, Intel vpp_qsv, VAAPI tonemap_vaapi).
            var toneMapEncoders = new List<string>();
            if (hasNvenc && ListsCapability(filters, "tonemap_cuda"))
            {
                toneMapEncoders.Add("h264_nvenc");
            }

            if (hasQsv && ListsCapability(filters, "vpp_qsv"))
            {
                toneMapEncoders.Add("h264_qsv");
            }

            if (hasVaapi && ListsCapability(filters, "tonemap_vaapi"))
            {
                toneMapEncoders.Add("h264_vaapi");
            }

            string encoder = useNvenc ? "h264_nvenc" : useQsv ? "h264_qsv" : useVaapi ? "h264_vaapi" : useVideoToolbox ? "h264_videotoolbox" : "libx264";
            string? accelName = useNvenc ? "NVIDIA NVENC" : useQsv ? "Intel Quick Sync" : useVaapi ? "VAAPI" : useVideoToolbox ? "Apple video encoder" : null;

            return new HardwareCapabilities
            {
                HasNvenc = hasNvenc,
                HasQuickSync = hasQsv,
                HasVaapi = hasVaapi,
                HasVideoToolbox = hasVideoToolbox,
                PreferredEncoder = encoder,
                DetectedAccelerator = accelName,
                ProbeFailures = failures,
                GpuName = ReadGpuName(),
                HardwareToneMapEncoders = toneMapEncoders,
                HasHlsMuxer = hasHls,
                HasH264Encoder = hasLibx264 || hasNvenc || hasQsv || hasVaapi || hasVideoToolbox,
                HasAacEncoder = hasAac,
                HasWebVttEncoder = hasWebVtt,
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Hardware capability detection failed — using software encoding");
            return new HardwareCapabilities();
        }
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunProcessAsync(
        string binary, string arguments, CancellationToken ct, ProcessPriorityClass? priority = null,
        Action<BackgroundProcessStart>? started = null)
    {
        var psi = new ProcessStartInfo(binary, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var process = new Process { StartInfo = psi };
        process.Start();
        if (priority is not null)
        {
            // Background work is tied to the Engine's life where the system allows it, so an Engine that is killed does not leave it running.
            WindowsKillOnCloseJob.TryAdd(process);
        }

        try
        {
            ReportStart(process, started);
        }
        catch (Exception)
        {
            // The caller's note of the process failed: it must not be left running with nobody keeping track of it.
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
                // It finished on its own between the check and the kill.
            }

            throw;
        }

        if (priority is { } wanted)
        {
            try
            {
                process.PriorityClass = wanted;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
            {
                // Best effort: a process that already finished, or a system that refuses a lower priority, simply runs at the normal one.
            }
        }

        // Drain both redirected pipes concurrently. Reading them serially can deadlock when
        // ffmpeg fills stderr while the caller is still waiting for stdout to complete.
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync(ct)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (priority is not null)
        {
            // Background work stops when told to: the process is ended rather than left running to the end of its piece.
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
                // It finished on its own between the check and the kill.
            }

            throw;
        }

        return (process.ExitCode, await stdoutTask, await stderrTask);
    }

    /// <summary>Tells the caller which process was started, so it can be found again after a crash. A process that already ended has nothing to report.</summary>
    private static void ReportStart(Process process, Action<BackgroundProcessStart>? started)
    {
        if (started is null)
        {
            return;
        }

        try
        {
            if (ProcessExecutable.ReadPath(process) is not { } path)
            {
                return;
            }

            started(new BackgroundProcessStart(process.Id, new DateTimeOffset(process.StartTime.ToUniversalTime()), path));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // The process ended before it could be read, or the system does not let this one be read: nothing is noted and a restart simply has no leftover to look for.
        }
    }

    private static bool ListsCapability(string output, string name) => output
        .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        .Any(parts => parts.Length >= 2 && string.Equals(parts[1], name, StringComparison.OrdinalIgnoreCase));

    private static async Task<(int ExitCode, string Output, string Error)> RunProcessAsync(
        string binary, IReadOnlyList<string> arguments, CancellationToken ct, bool background = false)
    {
        var psi = new ProcessStartInfo(binary)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        // FFmpeg may resolve a relative fMP4 init name against its process directory
        // on Windows. Isolate each audio/video rendition without exposing an absolute URI.
        if (arguments.Contains("-hls_fmp4_init_filename") && Path.IsPathFullyQualified(arguments[^1]))
        {
            psi.WorkingDirectory = Path.GetDirectoryName(arguments[^1])!;
        }
        foreach (var argument in arguments)
        {
            psi.ArgumentList.Add(argument);
        }

        ct.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = psi };
        process.Start();
        if (background)
        {
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                // A short task may already have exited, or the platform may not support priority changes.
            }
        }
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync(ct)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (InvalidOperationException)
            {
            }
            throw;
        }

        return (process.ExitCode, await stdoutTask, await stderrTask);
    }

    private static MediaProbeResult? ParseProbeJson(string json, string filePath)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            // ── Format (container-level metadata) ────────────────────────────
            var format = root.TryGetProperty("format", out var f) ? f : (JsonElement?)null;
            var tags = format?.TryGetProperty("tags", out var t) == true ? t : (JsonElement?)null;

            double durationSec = 0;
            if (format?.TryGetProperty("duration", out var durEl) == true &&
                double.TryParse(durEl.GetString(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var d))
            {
                durationSec = d;
            }

            long fileSize = 0;
            if (format?.TryGetProperty("size", out var sizeEl) == true &&
                long.TryParse(sizeEl.GetString(), out var s))
            {
                fileSize = s;
            }

            string? Tag(string key)
            {
                if (tags is null)
                {
                    return null;
                }

                foreach (var kv in new[] { key, key.ToUpperInvariant(), key.ToLowerInvariant() })
                {
                    if (tags.Value.TryGetProperty(kv, out var v))
                    {
                        return v.GetString();
                    }
                }

                return null;
            }

            var trackGain = ReadGain(Tag("REPLAYGAIN_TRACK_GAIN"));
            var albumGain = ReadGain(Tag("REPLAYGAIN_ALBUM_GAIN"));
            var captureText = Tag("com.apple.quicktime.creationdate") ?? Tag("creation_time");
            var capturedAt = DateTimeOffset.TryParse(
                captureText,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal,
                out var parsedCapture) ? parsedCapture : (DateTimeOffset?)null;
            var location = Tag("com.apple.quicktime.location.ISO6709") ?? Tag("location");
            var (latitude, longitude) = ParseIso6709(location);

            // ── Streams ───────────────────────────────────────────────────────
            string? audioCodec = null;
            string? audioLanguage = null;
            int? bitrate = null;
            int? sampleRate = null;
            int? channels = null;
            int? bitDepth = null;
            string? audioProfile = null, audioChannelLayout = null;
            string? videoCodec = null;
            string? videoProfile = null;
            string? videoCodecTag = null;
            string? pixelFormat = null, colorTransfer = null, colorPrimaries = null;
            var hasDolbyVision = false;
            var hasHdr10Plus = false;
            int? dolbyVisionProfile = null, dolbyVisionBaseCompatibility = null;
            int? width = null;
            int? height = null;
            double? frameRate = null;
            bool hasCover = false;
            var subtitleLanguages = new List<string>();
            var subtitleStreams = new List<EmbeddedSubtitleStream>();
            var audioStreams = new List<MediaProbeAudioStream>();

            if (root.TryGetProperty("streams", out var streams))
            {
                foreach (var stream in streams.EnumerateArray())
                {
                    var codecType = stream.TryGetProperty("codec_type", out var ct2) ? ct2.GetString() : null;
                    var codecName = stream.TryGetProperty("codec_name", out var cn) ? cn.GetString() : null;

                    if (codecType == "audio")
                    {
                        var language = stream.TryGetProperty("tags", out var audioStreamTags) ? TryReadLanguage(audioStreamTags) : null;
                        var isDefault = stream.TryGetProperty("disposition", out var disposition)
                            && disposition.TryGetProperty("default", out var defaultFlag) && defaultFlag.GetInt32() == 1;
                        var streamChannels = stream.TryGetProperty("channels", out var streamChannelCount) && streamChannelCount.ValueKind == JsonValueKind.Number
                            && streamChannelCount.GetInt32() > 0 ? streamChannelCount.GetInt32() : (int?)null;
                        var audioTitle = stream.TryGetProperty("tags", out var audioTitleTags) ? TryReadTag(audioTitleTags, "title")?.Trim() : null;
                        var commentary = HasDisposition(stream, "comment");
                        var descriptive = HasDisposition(stream, "descriptions") || HasDisposition(stream, "visual_impaired");
                        audioStreams.Add(new MediaProbeAudioStream(audioStreams.Count, codecName, language, isDefault, streamChannels, audioTitle, commentary, descriptive));
                    }

                    if (codecType == "audio" && audioCodec is null)
                    {
                        audioCodec = codecName;
                        if (stream.TryGetProperty("tags", out var audioTags))
                        {
                            audioLanguage = TryReadLanguage(audioTags);
                            trackGain ??= ReadGain(TryReadTag(audioTags, "REPLAYGAIN_TRACK_GAIN"));
                            albumGain ??= ReadGain(TryReadTag(audioTags, "REPLAYGAIN_ALBUM_GAIN"));
                        }
                        if (stream.TryGetProperty("bit_rate", out var br) &&
                            int.TryParse(br.GetString(), out var brv))
                        {
                            bitrate = brv / 1000;
                        }

                        if (stream.TryGetProperty("sample_rate", out var sr) &&
                            int.TryParse(sr.GetString(), out var srv))
                        {
                            sampleRate = srv;
                        }

                        if (stream.TryGetProperty("channels", out var ch))
                        {
                            channels = ch.GetInt32();
                        }

                        audioProfile = stream.TryGetProperty("profile", out var audioProfileElement) && audioProfileElement.ValueKind == JsonValueKind.String
                            && audioProfileElement.GetString() is { Length: > 0 } audioProfileText
                            && !audioProfileText.Equals("unknown", StringComparison.OrdinalIgnoreCase) ? audioProfileText : null;
                        audioChannelLayout = stream.TryGetProperty("channel_layout", out var layoutElement) && layoutElement.ValueKind == JsonValueKind.String
                            ? layoutElement.GetString() : null;

                        // ffprobe writes bits_per_raw_sample as text and bits_per_sample as a number (0 when it does not apply).
                        if (stream.TryGetProperty("bits_per_raw_sample", out var rawDepth)
                            && rawDepth.ValueKind == JsonValueKind.String
                            && int.TryParse(rawDepth.GetString(), out var rawDepthValue)
                            && rawDepthValue > 0)
                        {
                            bitDepth = rawDepthValue;
                        }
                        else if (stream.TryGetProperty("bits_per_sample", out var sampleDepth)
                            && sampleDepth.ValueKind == JsonValueKind.Number
                            && sampleDepth.GetInt32() > 0)
                        {
                            bitDepth = sampleDepth.GetInt32();
                        }
                    }
                    else if (codecType == "video")
                    {
                        // Check if this is an attached picture (cover art)
                        var disp = stream.TryGetProperty("disposition", out var dispEl) ? dispEl : (JsonElement?)null;
                        bool isAttached = disp?.TryGetProperty("attached_pic", out var ap) == true && ap.GetInt32() == 1;

                        if (isAttached)
                        {
                            hasCover = true;
                        }
                        else if (videoCodec is null)
                        {
                            videoCodec = codecName;
                            videoProfile = stream.TryGetProperty("profile", out var vp) && vp.GetString() is { Length: > 0 } profileText
                                && !profileText.Equals("unknown", StringComparison.OrdinalIgnoreCase) ? profileText : null;
                            // ffprobe writes "[0][0][0][0]" for a container that has no such label.
                            videoCodecTag = stream.TryGetProperty("codec_tag_string", out var tag) && tag.GetString() is { Length: > 0 } tagText && !tagText.StartsWith('[')
                                ? tagText.ToLowerInvariant()
                                : null;
                            pixelFormat = stream.TryGetProperty("pix_fmt", out var pf) ? pf.GetString() : null;
                            colorTransfer = stream.TryGetProperty("color_transfer", out var tr) ? tr.GetString() : null;
                            colorPrimaries = stream.TryGetProperty("color_primaries", out var cp) ? cp.GetString() : null;
                            (hasDolbyVision, dolbyVisionProfile, dolbyVisionBaseCompatibility, hasHdr10Plus) = ReadPictureSideData(stream);
                            if (stream.TryGetProperty("width", out var w))
                            {
                                width = w.GetInt32();
                            }

                            if (stream.TryGetProperty("height", out var h))
                            {
                                height = h.GetInt32();
                            }

                            if (stream.TryGetProperty("r_frame_rate", out var fr))
                            {
                                var frs = fr.GetString() ?? "0/1";
                                var parts = frs.Split('/');
                                if (parts.Length == 2 &&
                                    double.TryParse(parts[0], out var num) &&
                                    double.TryParse(parts[1], out var den) && den != 0)
                                {
                                    frameRate = Math.Round(num / den, 3);
                                }
                            }
                        }
                    }
                    else if (codecType == "subtitle")
                    {
                        string? subtitleLanguage = null;
                        if (stream.TryGetProperty("tags", out var subtitleTags))
                        {
                            subtitleLanguage = TryReadLanguage(subtitleTags);
                        }

                        var streamIndex = stream.TryGetProperty("index", out var streamIndexElement) && streamIndexElement.TryGetInt32(out var streamIndexValue)
                            ? streamIndexValue
                            : -1;
                        if (streamIndex >= 0)
                        {
                            var flags = stream.TryGetProperty("disposition", out var subtitleDisposition) ? subtitleDisposition : (JsonElement?)null;
                            subtitleStreams.Add(new EmbeddedSubtitleStream(
                                streamIndex,
                                codecName,
                                subtitleLanguage ?? "und",
                                flags?.TryGetProperty("forced", out var forcedFlag) == true && forcedFlag.GetInt32() == 1,
                                flags?.TryGetProperty("hearing_impaired", out var hearingFlag) == true && hearingFlag.GetInt32() == 1,
                                stream.TryGetProperty("tags", out var titleTags) ? TryReadTag(titleTags, "title") : null));
                        }

                        subtitleLanguage ??= codecName;
                        if (!string.IsNullOrWhiteSpace(subtitleLanguage))
                        {
                            subtitleLanguages.Add(subtitleLanguage);
                        }
                    }
                }
            }

            // ── Chapters ──────────────────────────────────────────────────────
            int chapterCount = 0;
            var parsedChapters = new List<MediaProbeChapter>();
            if (root.TryGetProperty("chapters", out var chapters))
            {
                chapterCount = chapters.GetArrayLength();
                var chapterIndex = 0;
                foreach (var chapter in chapters.EnumerateArray())
                {
                    var startSeconds = TryReadSeconds(chapter, "start_time");
                    if (startSeconds is null)
                    {
                        chapterIndex++;
                        continue;
                    }

                    var endSeconds = TryReadSeconds(chapter, "end_time");
                    if (endSeconds <= startSeconds)
                    {
                        endSeconds = null;
                    }

                    string? title = null;
                    if (chapter.TryGetProperty("tags", out var chapterTags))
                    {
                        title = TryReadTag(chapterTags, "title");
                    }

                    parsedChapters.Add(new MediaProbeChapter(
                        chapterIndex,
                        string.IsNullOrWhiteSpace(title) ? null : title,
                        Math.Max(0, startSeconds.Value),
                        endSeconds));
                    chapterIndex++;
                }
            }

            return new MediaProbeResult
            {
                Duration = TimeSpan.FromSeconds(durationSec),
                FileSizeBytes = fileSize > 0 ? fileSize : new FileInfo(filePath).Length,
                Title = Tag("title"),
                Artist = Tag("artist"),
                Album = Tag("album"),
                AlbumArtist = Tag("album_artist"),
                Genre = Tag("genre"),
                Date = Tag("date"),
                Comment = Tag("comment"),
                Narrator = Tag("narrator") ?? Tag("composer"),
                Publisher = Tag("publisher"),
                Description = Tag("description") ?? Tag("comment"),
                CapturedAt = capturedAt,
                DeviceMake = Tag("com.apple.quicktime.make") ?? Tag("make"),
                DeviceModel = Tag("com.apple.quicktime.model") ?? Tag("model"),
                Latitude = latitude,
                Longitude = longitude,
                ContentIdentifier = Tag("com.apple.quicktime.content.identifier"),
                IsLivePhoto = string.Equals(Tag("com.apple.quicktime.live-photo.auto"), "1", StringComparison.OrdinalIgnoreCase),
                AudioStreams = audioStreams,
                AudioLanguage = audioLanguage,
                TrackGainDb = trackGain,
                AlbumGainDb = albumGain,
                AudioCodec = audioCodec,
                AudioBitrate = bitrate,
                SampleRate = sampleRate,
                Channels = channels,
                BitDepth = bitDepth,
                AudioProfile = audioProfile,
                AudioFormat = MediaFormatDetection.ClassifyAudioFormat(audioCodec, audioProfile),
                AudioChannelLayout = MediaFormatDetection.NormalizeChannelLayout(audioChannelLayout),
                VideoCodec = videoCodec,
                VideoProfile = videoProfile,
                VideoCodecTag = videoCodecTag,
                PixelFormat = pixelFormat,
                ColorTransfer = colorTransfer,
                ColorPrimaries = colorPrimaries,
                HdrFormat = videoCodec is null ? null : MediaFormatDetection.ClassifyHdr(colorTransfer, hasDolbyVision, hasHdr10Plus),
                DolbyVisionProfile = hasDolbyVision ? dolbyVisionProfile : null,
                DolbyVisionBaseCompatibility = hasDolbyVision ? dolbyVisionBaseCompatibility : null,
                Width = width,
                Height = height,
                FrameRate = frameRate,
                HasEmbeddedCover = hasCover,
                ChapterCount = chapterCount,
                Chapters = parsedChapters,
                SubtitleLanguages = subtitleLanguages,
                SubtitleStreams = subtitleStreams,
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Dolby Vision and HDR10+ show up as side data of the video stream: a "DOVI configuration record" (with its profile and base-layer compatibility id) and
    /// "HDR Dynamic Metadata SMPTE2094-40 (HDR10+)". Some files carry HDR10+ only in per-frame data, which a stream listing does not show; those read as HDR10.
    /// </summary>
    private static (bool DolbyVision, int? Profile, int? BaseCompatibility, bool Hdr10Plus) ReadPictureSideData(JsonElement stream)
    {
        var dolbyVision = false;
        var hdr10Plus = false;
        int? profile = null, compatibility = null;
        if (stream.TryGetProperty("side_data_list", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in list.EnumerateArray())
            {
                var type = entry.TryGetProperty("side_data_type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String ? typeElement.GetString() : null;
                if (type is null)
                {
                    continue;
                }

                if (type.Contains("DOVI configuration", StringComparison.OrdinalIgnoreCase))
                {
                    dolbyVision = true;
                    profile = entry.TryGetProperty("dv_profile", out var profileElement) && profileElement.ValueKind == JsonValueKind.Number ? profileElement.GetInt32() : null;
                    compatibility = entry.TryGetProperty("dv_bl_signal_compatibility_id", out var compatibilityElement) && compatibilityElement.ValueKind == JsonValueKind.Number
                        ? compatibilityElement.GetInt32() : null;
                }
                else if (type.Contains("HDR10+", StringComparison.OrdinalIgnoreCase) || type.Contains("SMPTE2094-40", StringComparison.OrdinalIgnoreCase))
                {
                    hdr10Plus = true;
                }
            }
        }

        return (dolbyVision, profile, compatibility, hdr10Plus);
    }

    private string QueryCapabilityOutput(string ffmpegPath, string arguments)
    {
        var psi = new ProcessStartInfo(ffmpegPath, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(psi);
        if (process is null)
        {
            return string.Empty;
        }

        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(10_000);
        return output;
    }

    /// <summary>
    /// The size of the test picture. NVIDIA's encoder refuses pictures smaller than roughly 145 by 49 pixels, so a tiny
    /// test frame made every NVIDIA card look unusable; 640 by 360 is accepted by every encoder we use.
    /// </summary>
    internal const string ProbeFrameSize = "640x360";

    internal static IReadOnlyList<string> BuildProbeArguments(string encoder)
    {
        var arguments = new List<string> { "-hide_banner", "-loglevel", "error" };
        if (encoder == "h264_vaapi")
        {
            arguments.AddRange(["-init_hw_device", "vaapi=va:/dev/dri/renderD128", "-filter_hw_device", "va"]);
        }

        arguments.AddRange(["-f", "lavfi", "-i", $"color=size={ProbeFrameSize}:rate=1", "-frames:v", "1"]);
        arguments.AddRange(["-vf", encoder == "h264_vaapi" ? "format=nv12,hwupload" : "format=yuv420p"]);
        arguments.AddRange(["-c:v", encoder, "-f", "null", "-"]);
        return arguments;
    }

    private bool ProbeEncoder(string ffmpegPath, string encoder, IDictionary<string, string> failures)
    {
        try
        {
            var psi = new ProcessStartInfo(ffmpegPath)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var argument in BuildProbeArguments(encoder))
            {
                psi.ArgumentList.Add(argument);
            }

            using var process = Process.Start(psi);
            if (process is null)
            {
                failures[encoder] = "FFmpeg could not be started for the test.";
                return false;
            }

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(15_000))
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { /* The test already ended on its own. */ }
                failures[encoder] = "The test did not finish in 15 seconds.";
                return false;
            }

            _ = stdout.GetAwaiter().GetResult();
            var error = stderr.GetAwaiter().GetResult().Trim();
            if (process.ExitCode == 0)
            {
                return true;
            }

            failures[encoder] = error.Length <= 600 ? error : error[^600..];
            _logger.LogWarning("The {Encoder} test failed: {Error}", encoder, failures[encoder]);
            return false;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            failures[encoder] = ex.Message;
            return false;
        }
    }

    /// <summary>The graphics card's name from the operating system's own tools, or null when it cannot be read (best effort).</summary>
    private string? ReadGpuName()
    {
        try
        {
            var psi = new ProcessStartInfo("nvidia-smi", "--query-gpu=name --format=csv,noheader");
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            using var process = Process.Start(psi);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEnd();
            _ = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(5_000) || process.ExitCode != 0)
            {
                return null;
            }

            var name = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            // No NVIDIA tool on this machine: the card's name is simply unknown; encoding still works through FFmpeg.
            _logger.LogDebug(ex, "The graphics card name could not be read");
            return null;
        }
    }

    private static bool HasDisposition(JsonElement stream, string name) =>
        stream.TryGetProperty("disposition", out var disposition)
        && disposition.TryGetProperty(name, out var flag)
        && flag.ValueKind == JsonValueKind.Number
        && flag.GetInt32() == 1;

    private static string? TryReadLanguage(JsonElement tags)
    {
        foreach (var key in new[] { "language", "LANGUAGE", "Language" })
        {
            if (tags.TryGetProperty(key, out var value))
            {
                var raw = value.GetString();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    return raw;
                }
            }
        }

        return null;
    }

    private static double? TryReadSeconds(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var numeric))
        {
            return numeric;
        }

        if (value.ValueKind == JsonValueKind.String
            && double.TryParse(
                value.GetString(),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static double? ReadGain(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (text.EndsWith("dB", StringComparison.OrdinalIgnoreCase))
        {
            text = text[..^2].TrimEnd();
        }

        return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
            out var gain) && gain is >= -60 and <= 60 ? gain : null;
    }

    private static string? TryReadTag(JsonElement tags, string key)
    {
        foreach (var candidate in new[] { key, key.ToUpperInvariant(), key.ToLowerInvariant() })
        {
            if (tags.TryGetProperty(candidate, out var value))
            {
                return value.GetString();
            }
        }

        return null;
    }

    private static (double? Latitude, double? Longitude) ParseIso6709(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return (null, null);
        }

        var match = System.Text.RegularExpressions.Regex.Match(
            value,
            @"^(?<lat>[+-]\d+(?:\.\d+)?)(?<lon>[+-]\d+(?:\.\d+)?)");
        if (!match.Success
            || !double.TryParse(match.Groups["lat"].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var latitude)
            || !double.TryParse(match.Groups["lon"].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var longitude))
        {
            return (null, null);
        }

        return latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180
            ? (latitude, longitude)
            : (null, null);
    }
}
