using System.Globalization;
using System.Text.Json;
using MediaEngine.AI.Whisper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback;

public sealed partial class ReadingSyncProcessor(ReadingSyncRepository store, IFFmpegService ffmpeg, IAudioTranscriptionService speech,
    ReadingSyncService sync)
{
    private ReadingSyncIndex? _index;
    private string? _revision;
    private readonly Dictionary<Guid, (string Revision, string? Language)> _languages = [];

    internal static bool IsEnglish(SyncTask job, string? stream, string? epub) =>
        (ReadingSyncRepository.LanguageKey(job.AudioLanguage) ??
         ReadingSyncRepository.LanguageKey(stream) ??
         ReadingSyncRepository.LanguageKey(job.BookLanguage) ??
         ReadingSyncRepository.LanguageKey(epub)) == "en";

    public void ReleaseIndex() => _index = null;

    public Task ProcessAsync(SyncTask job, CancellationToken ct) => ProcessAsync(job, false, ct);

    public async Task ProcessAsync(SyncTask job, bool prediction, CancellationToken ct)
    {
        var revision = job.Revision[..job.Revision.LastIndexOf(':')];
        if (_index == null || _revision != revision)
        {
            _index = await ReadingSyncIndex.LoadAsync(job.BookPath, ct).ConfigureAwait(false);
            _revision = revision;
        }

        if (!_languages.TryGetValue(job.AudioId, out var audio) || audio.Revision != job.Revision || job.DurationMs == 0)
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

            // The decoder takes 0:a:0. Keep its tag across book turns and
            // re-read it once after a restart, never once per excerpt.
            if (_languages.Count >= 4096)
            {
                _languages.Clear();
            }
            audio = (job.Revision, probe.AudioStreams.FirstOrDefault()?.Language ?? probe.AudioLanguage);
            _languages[job.AudioId] = audio;
            if (job.DurationMs == 0)
            {
                var duration = (long)probe.Duration.TotalMilliseconds;
                var windows = Plan(_index, duration, probe.Chapters);
                await store.SeedAsync(job, duration, windows, ct).ConfigureAwait(false);
                return;
            }
        }

        var path = Path.Combine(Path.GetTempPath(), $"tuvima-reading-{Guid.NewGuid():N}.wav");
        try
        {
            var excerptSeconds = job.Priority == 0 ? 24 : 16;
            var seconds = (job.StartMs / 1000d).ToString("F3", CultureInfo.InvariantCulture);
            var decoded = await ffmpeg.RunBackgroundAsync(new string[]
            {
                "-nostdin", "-v", "error", "-ss", seconds, "-i", job.AudioPath, "-t", excerptSeconds.ToString(CultureInfo.InvariantCulture),
                "-map", "0:a:0", "-vn", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", "-n", path
            }, ct).ConfigureAwait(false);
            if (decoded.ExitCode != 0)
            {
                throw new InvalidDataException("Audio excerpt unavailable");
            }

            var started = Environment.TickCount64;
            var segments = await speech.AlignAudiobookAsync(path, IsEnglish(job, audio.Language, _index.Language), ct).ConfigureAwait(false);
            // Learn only from complete focused clips. A short tail, a canceled job
            // or a 16-second background sample would bias the next playback hint.
            if (job.Priority == 0 && job.DurationMs - job.StartMs >= excerptSeconds * 1000L && !ct.IsCancellationRequested)
            {
                sync.RecordSpeechTime(Environment.TickCount64 - started);
            }
            var limit = Math.Min(excerptSeconds * 1000L, job.DurationMs - job.StartMs);
            var result = JsonSerializer.Serialize(_index.Align(WithinExcerpt(segments, limit), job.StartMs,
                focused: job.Priority == 0, previous: () => ReadingSyncCoverage.Read(store.Nearby(job.Pair, job.StartMs))));
            if (prediction)
            {
                await store.SavePredictionAsync(job, result, ct).ConfigureAwait(false);
            }
            else
            {
                await store.FinishAsync(job, result, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Decoder padding can put timestamps beyond the audio we actually supplied.
    // Allow a small rounding overrun on the final word, never a seek past the clip.
    internal static IReadOnlyList<TranscriptionSegment> WithinExcerpt(IReadOnlyList<TranscriptionSegment> segments, long limit)
    {
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            if (segment.StartMs >= limit || segment.EndMs > limit)
            {
                var prefix = segments.Take(i).ToList();
                if (segment.StartMs < limit && segment.EndMs - limit <= 100)
                {
                    prefix.Add(new TranscriptionSegment
                    {
                        Text = segment.Text,
                        StartMs = segment.StartMs,
                        EndMs = limit,
                        Confidence = segment.Confidence,
                    });
                }
                return prefix;
            }
        }
        return segments;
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
