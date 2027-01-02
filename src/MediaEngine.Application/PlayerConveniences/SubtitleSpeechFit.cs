using MediaEngine.AI.Speech;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.PlayerConveniences;

/// <summary>One sample of a video. Speech times are relative to the start of the sample.</summary>
public sealed record SpeechWindow(long StartMs, long DurationMs, IReadOnlyList<SpeechRange> Speech);

/// <summary>Compares activity, never the words. Only a stable constant offset can be corrected.</summary>
public static class SubtitleSpeechFit
{
    private const int StepMs = 100;
    private const int Radius = 100; // ±10 seconds
    private const int MinWindows = 3;
    private sealed record Sample(double[] Correlation, double[] Overlap, int Peak, bool Distinct);

    public static SubtitleFit? Estimate(IReadOnlyList<SpeechWindow> windows, IReadOnlyList<SubtitleLine> cues)
    {
        var samples = new List<Sample>();
        foreach (var window in windows)
        {
            if (Compare(window, cues) is { } sample)
            {
                samples.Add(sample);
            }
        }

        if (samples.Count < MinWindows)
        {
            return null;
        }

        var peaks = samples.Where(s => s.Distinct).Select(s => s.Peak).Order().ToArray();
        int? adjustment = null;
        var chosen = Radius;
        if (peaks.Length >= MinWindows && peaks[^1] - peaks[0] <= 8)
        {
            // Reject a second cut or drifting clock even if the other samples agree.
            var middle = peaks[peaks.Length / 2];
            if (samples.All(s => s.Correlation[middle] >= .25 && s.Correlation[s.Peak] - s.Correlation[middle] <= .15)
                && samples.Average(s => s.Correlation[middle]) >= .5)
            {
                if (Math.Abs(middle - Radius) <= 4)
                {
                    adjustment = 0;
                }
                else if (samples.Average(s => s.Correlation[middle] - s.Correlation[Radius]) >= .12)
                {
                    chosen = middle;
                    adjustment = (middle - Radius) * StepMs;
                }
            }
        }

        // Dice overlap at the timing actually offered, not a probability of subtitle correctness.
        return new SubtitleFit((int)Math.Round(100 * samples.Average(s => s.Overlap[chosen])), adjustment);
    }

    private static Sample? Compare(SpeechWindow window, IReadOnlyList<SubtitleLine> cues)
    {
        if (window.DurationMs is < 15000 or > 120000)
        {
            return null;
        }
        int bins = (int)(window.DurationMs / StepMs);
        var speech = new bool[bins];
        var captions = new bool[bins + Radius * 2];
        foreach (var range in window.Speech)
        {
            Mark(speech, range.StartMs, range.EndMs);
        }
        var spoken = speech.Count(active => active);
        if (spoken < 50 || bins - spoken < 50)
        {
            return null;
        }

        long origin = window.StartMs - Radius * StepMs;
        foreach (var cue in cues)
        {
            if (cue.StartMs >= 0 && cue.EndMs > cue.StartMs && cue.EndMs > origin && cue.StartMs < origin + captions.Length * StepMs)
            {
                Mark(captions, cue.StartMs - origin, cue.EndMs - origin);
            }
        }

        // Correlation discounts accidental overlap from a dense caption track or long continuous speech.
        var correlation = new double[2 * Radius + 1];
        var overlap = new double[correlation.Length];
        for (var shift = 0; shift < correlation.Length; shift++)
        {
            int shown = 0, both = 0;
            for (int i = 0; i < bins; i++)
            {
                if (captions[i + Radius * 2 - shift])
                {
                    shown++;
                    if (speech[i])
                    {
                        both++;
                    }
                }
            }
            overlap[shift] = 2d * both / (spoken + shown);
            var scale = Math.Sqrt((double)spoken * (bins - spoken) * shown * (bins - shown));
            if (scale > 0)
            {
                correlation[shift] = (bins * both - spoken * shown) / scale;
            }
        }

        var peak = Array.IndexOf(correlation, correlation.Max());
        bool distinct = peak > 0 && peak < Radius * 2 && correlation[peak] >= .4
            && correlation.Where((_, i) => Math.Abs(i - peak) > 12).Max() <= correlation[peak] - .1;
        return new Sample(correlation, overlap, peak, distinct);
    }

    private static void Mark(bool[] bins, long start, long end)
    {
        var first = (int)Math.Clamp(start / StepMs, 0, bins.Length);
        var limit = (int)Math.Ceiling(Math.Clamp(end, 0, (long)bins.Length * StepMs) / (double)StepMs);
        if (limit > first)
        {
            Array.Fill(bins, true, first, limit - first);
        }
    }
}
