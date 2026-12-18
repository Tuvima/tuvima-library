using System.Globalization;
using System.Text.Json;
using MediaEngine.AI.Whisper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback;

public sealed class ReadingSyncProcessor(ReadingSyncRepository store, IFFmpegService ffmpeg, IAudioTranscriptionService speech)
{
    private ReadingSyncIndex? _index;
    private string? _revision;

    public void ReleaseIndex() => _index = null;

    public async Task ProcessAsync(SyncTask job, CancellationToken ct)
    {
        var revision = job.Revision[..job.Revision.LastIndexOf(':')];
        if (_index == null || _revision != revision)
        {
            _index = await ReadingSyncIndex.LoadAsync(job.BookPath, ct).ConfigureAwait(false);
            _revision = revision;
        }

        if (job.DurationMs == 0)
        {
            var probe = job.Inspection == null ? null : JsonSerializer.Deserialize<MediaProbeResult>(job.Inspection);
            if (probe == null || probe.Duration <= TimeSpan.Zero)
            {
                probe = await ffmpeg.ProbeAsync(job.AudioPath, ct).ConfigureAwait(false);
            }

            if (probe == null || probe.Duration <= TimeSpan.Zero)
            {
                throw new InvalidDataException("Missing audio duration");
            }

            var duration = (long)probe.Duration.TotalMilliseconds;
            var windows = Plan(_index, duration, probe.Chapters);
            await store.SeedAsync(job, duration, windows, ct).ConfigureAwait(false);
            return;
        }

        var path = Path.Combine(Path.GetTempPath(), $"tuvima-reading-{Guid.NewGuid():N}.wav");
        try
        {
            var seconds = (job.StartMs / 1000d).ToString("F3", CultureInfo.InvariantCulture);
            var decoded = await ffmpeg.RunBackgroundAsync(new string[]
            {
                "-nostdin", "-v", "error", "-ss", seconds, "-i", job.AudioPath, "-t", "16",
                "-map", "0:a:0", "-vn", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", "-n", path
            }, ct).ConfigureAwait(false);
            if (decoded.ExitCode != 0)
            {
                throw new InvalidDataException("Audio excerpt unavailable");
            }

            var segments = await speech.TranscribeAsync(path, ct).ConfigureAwait(false);
            var match = _index.Match(segments, job.StartMs);
            var result = match == null ? "[]" : JsonSerializer.Serialize(new[] { match });
            await store.FinishAsync(job, result, ct).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(path);
        }
    }

    public static IReadOnlyList<SyncWindow> Plan(ReadingSyncIndex index, long duration, IReadOnlyList<MediaProbeChapter> chapters)
    {
        var starts = chapters.Where(c => c.StartSeconds >= 0 && c.StartSeconds < duration / 1000d)
            .Select(c => (long)(c.StartSeconds * 1000)).Append(0).Distinct().Order().ToArray();
        var windows = new List<SyncWindow>();
        for (var i = 0; i < starts.Length; i++)
        {
            var length = (i + 1 == starts.Length ? duration : starts[i + 1]) - starts[i];
            if (length < 8000)
            {
                continue;
            }

            windows.Add(new(starts[i], 1));
            if (length > 60000)
            {
                windows.Add(new(starts[i] + length / 2, 2));
            }
        }
        if (starts.Length == 1 && duration > TimeSpan.FromHours(1).TotalMilliseconds)
        {
            windows.AddRange(index.EstimateStarts(duration).Take(500).Select(t => new SyncWindow(t, 3)));
        }

        return windows;
    }
}
