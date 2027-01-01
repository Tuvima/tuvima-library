using System.Globalization;
using System.Text.Json;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback;

public sealed partial class ReadingSyncProcessor
{
    private readonly HashSet<(string Work, string Recording)> _englishRecordings = [];

    internal async Task SampleAsync(NarrationSample sample, CancellationToken ct)
    {
        await store.ReserveAsync(sample, ct).ConfigureAwait(false);
        var source = new FileInfo(sample.Path);
        if (!source.Exists || source.LinkTarget != null || CharacterMediaRepository.Transcript(sample.Path) != null)
        {
            return;
        }

        var cast = store.NarrationCast(sample.Universe);
        var index = new CharacterTextIndex(cast, narration: true);
        var path = Path.Combine(Path.GetTempPath(), $"tuvima-reading-{Guid.NewGuid():N}.wav");
        var start = sample.StartSeconds;
        try
        {
            var decoded = await ffmpeg.RunBackgroundAsync(new string[]
            {
                "-nostdin", "-v", "error", "-ss", start.ToString(CultureInfo.InvariantCulture),
                "-i", sample.Path, "-t", sample.LengthSeconds.ToString(CultureInfo.InvariantCulture), "-map", "0:a:0", "-vn", "-ac", "1", "-ar", "16000",
                "-c:a", "pcm_s16le", "-n", path
            }, ct).ConfigureAwait(false);
            if (decoded.ExitCode != 0)
            {
                return;
            }

            // Infer only within one recording. Never infer from the original novel's language.
            var language = ReadingSyncRepository.LanguageKey(sample.Language);
            var english = language == "en" || (language == null && sample.Recording != null &&
                _englishRecordings.Contains((sample.Work, sample.Recording)));
            var segments = await speech.TranscribeNarrationAsync(path, english, ct).ConfigureAwait(false);
            if (!english && language == null && sample.Recording != null && segments.Count >= 2 &&
                segments.All(s => s.DetectedLanguage == "en"))
            {
                if (_englishRecordings.Count >= 512)
                {
                    _englishRecordings.Clear();
                }
                _englishRecordings.Add((sample.Work, sample.Recording));
            }
            foreach (var cue in WithinExcerpt(segments, (int)sample.LengthSeconds * 1000).OrderBy(c => c.EndMs))
            {
                if (cue.StartMs >= 0 && cue.EndMs > cue.StartMs)
                {
                    index.Add(cue.Text, start * 1000 + cue.EndMs);
                }
            }

            var prior = JsonSerializer.Deserialize<CharacterTextIndex.Hit[]>(sample.Hits) ?? [];
            var hits = CharacterTextIndex.MergeSamples(prior.Concat(index.Results()));
            await store.FinishNarrationAsync(sample, JsonSerializer.Serialize(hits), ct).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
