using System.Globalization;
using MediaEngine.AI.Configuration;
using MediaEngine.AI.EngineRoom;
using MediaEngine.AI.Infrastructure;
using MediaEngine.AI.Whisper;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback;

/// <summary>Only called on an explicit administrator speech request. No download or remote fallback.</summary>
public sealed class LocalAdaptationSpeech(
    AiSettings settings, ReadingSyncService sync, ResourceMonitorService monitor, AdaptiveHlsService hls,
    EncodeQueueService encodes, IConfigurationLoader configuration, IFFmpegService ffmpeg,
    IAudioTranscriptionService speech) : IAdaptationSpeech
{
    internal static MediaProbeAudioStream? SelectAudio(IReadOnlyList<MediaProbeAudioStream> streams) =>
        streams.Where(s => !s.IsCommentary && !s.IsDescriptive)
            .OrderByDescending(s => ReadingSyncRepository.LanguageKey(s.Language) == "en")
            .ThenByDescending(s => s.IsDefault).FirstOrDefault();

    // Whisper can give a run of leading tokens the same zero-width timestamp
    // as the following timed word. Keep that phrase together without inventing
    // durations or carrying a dangling token across a pause or clip boundary.
    internal static void AppendTimedWords(List<SubtitleLine> lines, IReadOnlyList<TranscriptionSegment> words, long offset)
    {
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            if (word.StartMs < 0 || word.EndMs <= word.StartMs || word.EndMs > 30000 ||
                word.EndMs - word.StartMs > 4000 || string.IsNullOrWhiteSpace(word.Text))
            {
                continue;
            }
            var first = i;
            while (first > 0 && i - first < 8 && words[first - 1].StartMs == word.StartMs &&
                words[first - 1].EndMs == word.StartMs)
            {
                first--;
            }
            var text = first == i ? word.Text : string.Join(" ", words.Skip(first).Take(i - first + 1).Select(w => w.Text.Trim()));
            lines.Add(new(lines.Count, offset + word.StartMs, offset + word.EndMs, text));
        }
    }

    public bool CanStart => sync.MayCheck(ReadingSyncSchedule.InWindow(
        configuration.LoadTranscoding().MaintenanceWindow, TimeOnly.FromDateTime(DateTime.Now)));

    public async Task<(IReadOnlyList<SubtitleLine> Words, string? Language)> ReadAsync(string path, CancellationToken ct)
    {
        var probe = await ffmpeg.ProbeAsync(path, ct).ConfigureAwait(false);
        if (probe == null || probe.Duration <= TimeSpan.Zero || probe.Duration.TotalHours > 8)
        {
            throw new InvalidDataException("Missing or unsupported video duration.");
        }
        var selected = SelectAudio(probe.AudioStreams);
        if (selected == null && probe.AudioStreams.Count != 0)
        {
            throw new InvalidDataException("Missing programme audio.");
        }
        var stream = (selected?.Index ?? 0).ToString(CultureInfo.InvariantCulture);
        var language = selected == null ? probe.AudioLanguage : selected.Language;
        var english = ReadingSyncRepository.LanguageKey(language) == "en";
        var lines = new List<SubtitleLine>();
        for (var offset = 0; offset < probe.Duration.TotalSeconds; offset += 30)
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (!settings.AudioPackEnabled || !CanStart)
                {
                    throw new InvalidOperationException("Local speech no longer available.");
                }
                var resource = monitor.GetSnapshot();
                var gc = GC.GetGCMemoryInfo();
                var free = ReadingSyncSchedule.AvailableMb(resource.FreeRamMb, gc.TotalAvailableMemoryBytes, gc.MemoryLoadBytes);
                if (!sync.HintPending && ReadingSyncSchedule.CanRun(encodes.IsEncoding, hls.PictureEncodes, resource.CpuPressure, free))
                {
                    break;
                }
                await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            }

            var clip = Path.Combine(Path.GetTempPath(), $"tuvima-scene-{Guid.NewGuid():N}.wav");
            try
            {
                var decoded = await ffmpeg.RunBackgroundAsync(new[]
                {
                    "-nostdin", "-v", "error", "-ss", offset.ToString(CultureInfo.InvariantCulture), "-i", path,
                    "-t", "30", "-map", "0:a:" + stream, "-vn", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", "-n", clip
                }, ct).ConfigureAwait(false);
                if (decoded.ExitCode != 0 || !CanStart)
                {
                    throw new InvalidDataException("Speech excerpt unavailable.");
                }
                var words = await speech.AlignAudiobookAsync(clip, english, ct).ConfigureAwait(false);
                AppendTimedWords(lines, words, offset * 1000L);
            }
            finally
            {
                File.Delete(clip);
            }
        }
        return (lines, language);
    }
}

/// <summary>Caller verifies both assets before every operation. Only position results are persisted.</summary>
public sealed partial class AdaptationAlignmentService(
    AdaptationRepository store, ISubtitleIndexRepository subtitles, IAdaptationSpeech speech, IAiEngineRoom room)
{
    // Separate from long speech jobs. The caller cannot supply a file, time, duration or encoder arguments.
    private readonly SemaphoreSlim _clips = new(1, 1);

    public async Task<byte[]?> ClipAsync(Guid screen, PassageRequest request, IFFmpegService ffmpeg, CancellationToken ct)
    {
        var pair = request.Pair;
        var source = store.Resolve(screen, pair.BookAssetId, pair.SubtitleTrackId, pair.UseSpeech, pair.UseLocalAi);
        if (source == null || source.Revision != request.Revision)
        {
            return null;
        }

        var scene = store.Read(source, pair.ProfileId)?.Candidates.FirstOrDefault(c => c.Index == request.Index);
        if (scene == null || !await _clips.WaitAsync(0, ct).ConfigureAwait(false))
        {
            return null;
        }

        var path = Path.Combine(Path.GetTempPath(), $"tuvima-review-{Guid.NewGuid():N}.mp4");
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            var probe = await ffmpeg.ProbeAsync(source.ScreenPath, deadline.Token).ConfigureAwait(false);
            if (probe == null || scene.Screen.Start >= probe.Duration.TotalMilliseconds)
            {
                return null;
            }

            var audio = LocalAdaptationSpeech.SelectAudio(probe.AudioStreams);
            var start = Math.Max(0, scene.Screen.Start - 6000) / 1000d;
            var result = await ffmpeg.RunBackgroundAsync(new[]
            {
                "-nostdin", "-v", "error", "-ss", start.ToString("F3", CultureInfo.InvariantCulture),
                "-threads", "2", "-i", source.ScreenPath, "-t", "16", "-map", "0:V:0",
                "-map", $"0:a:{audio?.Index ?? 0}?", "-map_metadata", "-1", "-map_chapters", "-1",
                "-vf", "scale=640:360:force_original_aspect_ratio=decrease:force_divisible_by=2,setsar=1",
                "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p", "-threads", "2",
                "-crf", "23", "-maxrate", "1200k", "-bufsize", "1200k", "-c:a", "aac", "-ac", "2",
                "-b:a", "96k", "-movflags", "+faststart", "-n", path
            }, deadline.Token).ConfigureAwait(false);
            if (result.ExitCode != 0 || new FileInfo(path).Length is <= 0 or > 4_000_000 ||
                source != store.Resolve(screen, pair.BookAssetId, source.Track, pair.UseSpeech, pair.UseLocalAi))
            {
                return null;
            }

            return await File.ReadAllBytesAsync(path, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { return null; }
        finally
        {
            try { File.Delete(path); }
            finally { _clips.Release(); }
        }
    }

    private readonly SemaphoreSlim _gate = new(1, 1);

    public AdaptationResult Assess(AdaptationResult result, IReadOnlySet<Guid> allowed, CancellationToken ct, bool localAi = false) =>
        result with
        {
            Candidates = SceneEvents.Assess(result.Candidates,
            store.OtherScreens(result.ScreenAssetId, result.BookAssetId, allowed, ct, localAi))
        };

    // Reader comparisons use only a kept pairing. Editor previews may include surrounding lines,
    // whereas a Lens preview must stop at the last complete caption in the verified scene.
    internal async Task<string?> ReviewedCaptionAsync(AdaptationSource source, Guid profile, EditionPosition passage,
        long start, long through, CancellationToken ct, bool screenOnly = false)
    {
        if (source.Track is not Guid track || start < 0 || through < start)
        {
            return null;
        }

        var candidates = store.Read(source, profile)?.Candidates.Where(c =>
            c.Decision == (screenOnly ? AlignmentDecision.ScreenOnly : AlignmentDecision.Keep) &&
            c.Screen.Start == start && c.Book == passage && c.Screen.IsValid()).Take(2).ToArray();
        if (candidates is not { Length: 1 })
        {
            return null;
        }

        var stop = Math.Min(through, candidates[0].Screen.End ?? start);
        var lines = await subtitles.GetLinesAsync(track, ct).ConfigureAwait(false);
        var text = string.Join(" ", lines.Where(c => c.StartMs >= start && c.EndMs > c.StartMs && c.EndMs <= stop)
            .OrderBy(c => c.StartMs).Take(10).Select(c => c.Text)).Trim();
        return text.Length == 0 ? null : text[..Math.Min(600, text.Length)];
    }

    public async Task<PassagePreview?> PreviewAsync(Guid screen, PassageRequest request, CancellationToken ct)
    {
        var pair = request.Pair;
        var source = store.Resolve(screen, pair.BookAssetId, pair.SubtitleTrackId, pair.UseSpeech, pair.UseLocalAi);
        if (source == null || source.Revision != request.Revision)
        {
            return null;
        }
        var candidate = store.Read(source, pair.ProfileId)?.Candidates.FirstOrDefault(x => x.Index == request.Index);
        if (candidate == null)
        {
            return null;
        }

        string? subtitle = null;
        if (source.Track is Guid track)
        {
            var cues = await subtitles.GetLinesAsync(track, ct).ConfigureAwait(false);
            subtitle = string.Join(" ", cues.Where(c => Math.Abs(c.StartMs - candidate.Screen.Start) <= 6500)
                .OrderBy(c => c.StartMs).Take(8).Select(c => c.Text));
            subtitle = subtitle[..Math.Min(600, subtitle.Length)];
        }
        try
        {
            var preview = await AdaptationPreview.ReadAsync(source.BookPath, request.Position ?? candidate.Book,
                request.Search, subtitle, ct).ConfigureAwait(false);
            return source == store.Resolve(screen, pair.BookAssetId, source.Track, pair.UseSpeech, pair.UseLocalAi) ? preview : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException ||
            ex.GetType().Namespace?.StartsWith("VersOne.Epub", StringComparison.Ordinal) == true)
        {
            return null;
        }
    }

    public async Task<AdaptationResult?> MatchAsync(Guid screen, AdaptationRequest request, CancellationToken ct)
    {
        var source = store.Resolve(screen, request.BookAssetId, request.SubtitleTrackId, request.UseSpeech, request.UseLocalAi);
        if (source == null)
        {
            return null;
        }
        if (store.Read(source, request.ProfileId) is { } cached)
        {
            return cached;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (store.Read(source, request.ProfileId) is { } loaded)
            {
                return loaded;
            }
            if (source.Speech && !speech.CanStart)
            {
                throw new InvalidOperationException("Local speech unavailable.");
            }
            IReadOnlyList<SubtitleLine> lines = source.Track is Guid track
                ? await subtitles.GetLinesAsync(track, ct).ConfigureAwait(false) : [];
            IReadOnlyList<SubtitleLine> words = [];
            string? audioLanguage = null;
            if (source.Speech)
            {
                (words, audioLanguage) = await speech.ReadAsync(source.ScreenPath, ct).ConfigureAwait(false);
            }
            if (lines.Count == 0 && words.Count == 0)
            {
                return null;
            }
            var (sections, language) = await AdaptationIndex.ReadSectionsAsync(source.BookPath).ConfigureAwait(false);
            var index = new AdaptationIndex(sections, ct);
            var candidates = index.Match(lines, words, ct);
            if (source.LocalAi)
            {
                candidates = await index.ExpandAsync(lines.Count > 0 ? lines : words, candidates, room, ct).ConfigureAwait(false);
            }
            if (words.Count > 0 && candidates.Length < 60)
            {
                candidates = AddSpeechScenes(new DialogueBook(sections, language), candidates, words, ct, audioLanguage);
            }
            if (lines.Count > 0)
            {
                candidates = index.AddExchanges(candidates, lines, ct);
            }
            ct.ThrowIfCancellationRequested();
            return await store.SaveAsync(source, candidates, ct).ConfigureAwait(false)
                ? store.Read(source, request.ProfileId) : null;
        }
        finally
        {
            _gate.Release();
        }
    }
}
