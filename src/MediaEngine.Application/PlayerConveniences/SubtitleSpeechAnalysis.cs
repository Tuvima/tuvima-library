using System.Globalization;
using MediaEngine.AI.Speech;
using MediaEngine.Domain.Contracts;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.PlayerConveniences;

/// <summary>One bounded set of speech markers per local video, reused across authorized previews and selections.</summary>
public sealed class SubtitleSpeechAnalysis(
    IFFmpegService ffmpeg,
    ILogger<SubtitleSpeechAnalysis> logger,
    ISpeechActivityDetector detector) : ISubtitleSpeechAnalysis, IDisposable
{
    private readonly record struct Stamp(string Path, long Length, long Modified, long Duration);
    private readonly Dictionary<Stamp, IReadOnlyList<SpeechWindow>> _markers = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<SubtitleFit?> AnalyzeAsync(string path, double? durationSeconds, string normalizedWebVtt, CancellationToken ct)
    {
        if (normalizedWebVtt.Length > 8_388_608 ||
            !Path.IsPathFullyQualified(path) || !ffmpeg.IsAvailable)
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            if (!detector.IsAvailable)
            {
                return null;
            }

            var cues = SubtitleLineParser.Parse(normalizedWebVtt);
            var file = new FileInfo(path);
            if (cues.Count < 15 || !file.Exists || file.LinkTarget != null)
            {
                return null;
            }

            if (durationSeconds is not (>= 300 and <= 86400))
            {
                var probe = await ffmpeg.ProbeAsync(path, timeout.Token).ConfigureAwait(false);
                durationSeconds = probe?.Duration.TotalSeconds;
                if (durationSeconds is not (>= 300 and <= 86400))
                {
                    return null;
                }
            }
            var key = new Stamp(path, file.Length, file.LastWriteTimeUtc.Ticks, (long)(durationSeconds.Value * 1000));
            await _gate.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                if (!_markers.TryGetValue(key, out var windows))
                {
                    windows = await ReadAsync(key, detector, timeout.Token).ConfigureAwait(false);
                    file.Refresh();
                    if (!file.Exists || file.LinkTarget != null || key.Length != file.Length || key.Modified != file.LastWriteTimeUtc.Ticks ||
                        windows.Count != 5)
                    {
                        return null;
                    }

                    if (_markers.Count >= 32)
                    {
                        _markers.Remove(_markers.Keys.First());
                    }
                    _markers[key] = windows;
                }

                timeout.Token.ThrowIfCancellationRequested();
                var fit = SubtitleSpeechFit.Estimate(windows, cues);
                if (fit?.OffsetMs is not int offset || offset == 0)
                {
                    return fit;
                }

                // Keep the original if a timing adjustment would erase a cue or leave inconsistent timestamps.
                var shifted = SubtitleCueReader.Shift(normalizedWebVtt, offset / 1000d);
                var updated = SubtitleLineParser.Parse(shifted);
                if (updated.Count != cues.Count || updated.Where((cue, i) =>
                    cue.EndMs <= cue.StartMs || cue.StartMs != Math.Max(0, cues[i].StartMs + offset)
                    || cue.EndMs != cues[i].EndMs + offset).Any())
                {
                    return null;
                }
                return fit with { AlignedWebVtt = shifted };
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Optional analysis must never block the original subtitle if the decoder, model or source fails.
            logger.LogDebug("Subtitle speech check skipped ({Reason})", ex.GetType().Name);
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    private async Task<IReadOnlyList<SpeechWindow>> ReadAsync(Stamp key, ISpeechActivityDetector speech, CancellationToken ct)
    {
        const int seconds = 45;
        var probe = await ffmpeg.ProbeAsync(key.Path, ct).ConfigureAwait(false);
        var stream = probe?.AudioStreams.Where(s => !s.IsCommentary && !s.IsDescriptive)
            .OrderByDescending(s => s.IsDefault).FirstOrDefault();
        if (stream is null)
        {
            return [];
        }
        var windows = new List<SpeechWindow>();
        foreach (var percent in new[] { 12, 31, 50, 69, 88 })
        {
            long start = key.Duration * percent / 100 - seconds * 500;
            var wav = Path.Combine(Path.GetTempPath(), $"tuvima-subtitle-{Guid.NewGuid():N}.wav");
            try
            {
                var result = await ffmpeg.RunBackgroundAsync(new[]
                {
                    "-nostdin", "-v", "error", "-threads", "1", "-ss", (start / 1000d).ToString("F3", CultureInfo.InvariantCulture),
                    "-protocol_whitelist", "file", "-i", key.Path, "-t", seconds.ToString(CultureInfo.InvariantCulture), "-map", $"0:a:{stream.Index}", "-vn",
                    "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", "-n", wav,
                }, ct).ConfigureAwait(false);
                if (result.ExitCode != 0 || !File.Exists(wav))
                {
                    return [];
                }
                var ranges = await speech.DetectAsync(wav, ct).ConfigureAwait(false);
                windows.Add(new SpeechWindow(start, seconds * 1000, ranges));
            }
            finally
            {
                File.Delete(wav);
            }
        }
        return windows;
    }

    public void Dispose() => _gate.Dispose();
}
