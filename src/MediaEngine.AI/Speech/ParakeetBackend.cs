using System.Text;
using MediaEngine.AI.Configuration;
using MediaEngine.AI.Infrastructure;
using MediaEngine.AI.Whisper;
using MediaEngine.Domain.Enums;
using Microsoft.Extensions.Logging.Abstractions;
using SherpaOnnx;

namespace MediaEngine.AI.Speech;

internal sealed class ParakeetBackend(AiSettings settings) : IWhisperExecutionBackend
{
    private OfflineRecognizer? _model;

    public async Task<IReadOnlyList<TranscriptionSegment>> TranscribeAsync(
        string modelPath, string language, bool translate, bool wordTiming, string wavFilePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var audio = SpeechFiles.ReadPcm(wavFilePath);
        if (_model == null)
        {
            new SharedAiRuntime(settings, NullLogger<SharedAiRuntime>.Instance).EnsureSpeech();
            var dir = await SpeechFiles.PrepareAsync(modelPath, cancellationToken).ConfigureAwait(false);
            var config = new OfflineRecognizerConfig();
            config.ModelConfig.Transducer.Encoder = Path.Combine(dir, "encoder.int8.onnx");
            config.ModelConfig.Transducer.Decoder = Path.Combine(dir, "decoder.int8.onnx");
            config.ModelConfig.Transducer.Joiner = Path.Combine(dir, "joiner.int8.onnx");
            config.ModelConfig.Tokens = Path.Combine(dir, "tokens.txt");
            config.ModelConfig.ModelType = "nemo_transducer";
            config.ModelConfig.NumThreads = settings.ResolveInferenceThreads(AiModelRole.Audio);
            config.ModelConfig.Provider = "cpu";
            _model = new OfflineRecognizer(config);
        }

        return NarrationDecoder.Run(audio, wordTiming, Decode, cancellationToken);
    }

    private List<TranscriptionSegment> Decode(float[] audio)
    {
        using var stream = _model!.CreateStream();
        stream.AcceptWaveform(16000, audio);
        _model.Decode(stream);
        var result = stream.Result;
        var words = NarrationDecoder.Words(result.Tokens ?? [], result.Timestamps ?? [], audio.Length / 16);
        NarrationDecoder.TrimPauses(audio, words);
        return words;
    }

    // The multilingual transducer has no calibrated language-id output.
    public Task<(string LanguageCode, double Confidence)> DetectLanguageAsync(
        string modelPath, string wavFilePath, CancellationToken cancellationToken) => Task.FromResult(("und", 0d));

    public ValueTask DisposeModelAsync(AiModelRole role, CancellationToken cancellationToken) =>
        role == AiModelRole.Audio ? DisposeAsync() : ValueTask.CompletedTask;

    public ValueTask DisposeAsync()
    {
        _model?.Dispose();
        _model = null;
        return ValueTask.CompletedTask;
    }
}

internal static class NarrationDecoder
{
    internal static List<TranscriptionSegment> Words(string[] tokens, float[] times, int duration)
    {
        var words = new List<TranscriptionSegment>();
        var text = new StringBuilder();
        long start = 0;
        void Finish(long end)
        {
            if (text.Length > 0 && end > start)
            {
                words.Add(new() { Text = text.ToString(), StartMs = start, EndMs = end });
                text.Clear();
            }
        }
        for (var i = 0; i < Math.Min(tokens.Length, times.Length); i++)
        {
            var token = tokens[i].Replace('▁', ' ');
            var t = Math.Clamp((long)Math.Round(times[i] * 1000), 0, duration);
            if (token.StartsWith(' ') && text.Length > 0)
            {
                Finish(t);
                if (text.Length > 0)
                {
                    text.Append(' ');
                }
            }
            if (text.Length == 0)
            {
                start = t;
            }
            text.Append(token.Trim());
        }
        Finish(duration);
        return words;
    }

    // TDT provides token starts. Preserve genuine pauses before a new heading instead of
    // assigning the whole gap to the preceding word.
    internal static void TrimPauses(float[] audio, List<TranscriptionSegment> words)
    {
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            var end = w.EndMs;
            while (end - w.StartMs > 100 && !HasEnergy(audio.AsSpan((int)(end - 10) * 16, 160)))
            {
                end -= 10;
            }
            if (w.EndMs - end >= 200)
            {
                words[i] = new() { StartMs = w.StartMs, EndMs = end, Text = w.Text };
            }
        }

        static bool HasEnergy(ReadOnlySpan<float> samples)
        {
            double sum = 0;
            foreach (var sample in samples)
            {
                sum += sample * sample;
            }
            return sum > samples.Length * .00001;
        }
    }

    internal static IReadOnlyList<TranscriptionSegment> Run(float[] audio, bool words,
        Func<float[], List<TranscriptionSegment>> decode, CancellationToken ct)
    {
        var output = new List<TranscriptionSegment>();
        // Bound work even for a long chapter. Replacements are whole attempts, never appended retries.
        for (var offset = 0; offset < audio.Length;)
        {
            ct.ThrowIfCancellationRequested();
            var remaining = audio.Length - offset;
            var end = remaining <= 18 * 16000 ? audio.Length : Quiet(audio, offset + 15 * 16000, 24000);
            var block = audio[offset..end];
            var best = Attempt(block.Length < 5 * 16000 ? 1 : 2);
            var gap = Gap(block, best);
            if (gap >= 950 && block.Length >= 4 * 16000)
            {
                var retry = Attempt(4);
                var next = Gap(block, retry);
                if (next < gap * .8)
                {
                    best = retry;
                    gap = next;
                }
                if (gap >= 1250)
                {
                    retry = Attempt(3);
                    if (Gap(block, retry) < gap)
                    {
                        best = retry;
                    }
                }
            }

            for (var i = 0; i < best.Count;)
            {
                var first = i++;
                if (!words)
                {
                    while (i < best.Count && best[i].EndMs - best[first].StartMs <= 6000
                        && !EndsSentence(best[i - 1].Text))
                    {
                        i++;
                    }
                }
                output.Add(new()
                {
                    Text = string.Join(' ', best.GetRange(first, i - first).Select(w => w.Text)),
                    StartMs = offset / 16 + best[first].StartMs,
                    EndMs = offset / 16 + best[i - 1].EndMs,
                });
            }
            offset = end;

            List<TranscriptionSegment> Attempt(int count)
            {
                var result = new List<TranscriptionSegment>();
                var cuts = new int[count + 1];
                cuts[count] = block.Length;
                for (var j = 1; j < count; j++)
                {
                    var center = block.Length * j / count;
                    var span = count == 3 ? Math.Min(18500, block.Length / 12) : Math.Min(25000, block.Length / 5);
                    if (count == 4)
                    {
                        if (j == 2)
                        {
                            cuts[j] = Quiet(block, block.Length / 2, span);
                            continue;
                        }
                        var mid = Quiet(block, block.Length / 2, span);
                        var len = j == 1 ? mid : block.Length - mid;
                        center = (j == 1 ? 0 : mid) + len / 2;
                        span = Math.Min(25000, len / 5);
                    }
                    cuts[j] = Quiet(block, center, span);
                }
                for (var j = 0; j < count; j++)
                {
                    ct.ThrowIfCancellationRequested();
                    var start = cuts[j];
                    foreach (var word in decode(block[start..cuts[j + 1]]))
                    {
                        result.Add(new() { Text = word.Text, StartMs = start / 16 + word.StartMs, EndMs = start / 16 + word.EndMs });
                    }
                }
                ct.ThrowIfCancellationRequested();
                return result;
            }
        }
        return output;
    }

    private static bool EndsSentence(string s) => s.TrimEnd('"', '”', '’').LastOrDefault() is '.' or '!' or '?';

    private static int Quiet(float[] x, int center, int span)
    {
        // Lowest-energy 60 ms inside the search interval.
        var best = double.PositiveInfinity;
        double energy = 0;
        var cut = center;
        for (var i = center - span; i < center + span; i++)
        {
            energy += x[i] * x[i];
            if (i >= center - span + 960)
            {
                energy -= x[i - 960] * x[i - 960];
            }
            if (i >= center - span + 959 && energy < best)
            {
                best = energy;
                cut = i - 479;
            }
        }
        return cut;
    }

    internal static int Gap(float[] x, List<TranscriptionSegment> words)
    {
        var rms = new double[x.Length / 160];
        if (rms.Length == 0)
        {
            return 0;
        }
        for (var i = 0; i < rms.Length; i++)
        {
            foreach (var v in x.AsSpan(i * 160, 160))
            {
                rms[i] += v * v;
            }
        }
        var floor = rms.Order().ElementAt((rms.Length - 1) * 95 / 100) * .08 * .08;
        int max = 0, gap = 0, word = 0;
        for (var i = 0; i < rms.Length; i++)
        {
            while (word < words.Count && words[word].StartMs <= i * 10 + 5)
            {
                word++;
                gap = 0;
            }
            if (rms[i] > floor)
            {
                gap += 10;
                max = Math.Max(max, gap);
            }
        }
        return max;
    }
}
