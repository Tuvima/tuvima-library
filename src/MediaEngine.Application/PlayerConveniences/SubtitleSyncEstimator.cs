using MediaEngine.Contracts.Playback;

namespace MediaEngine.Application.PlayerConveniences;

/// <summary>
/// Works out how far one subtitle is early or late by lining its lines up with a second subtitle that is known to fit the picture
/// (spec player-conveniences D3). It only answers when the two clearly agree; otherwise it says so plainly and saves nothing. Neither file is changed.
/// </summary>
public static class SubtitleSyncEstimator
{
    /// <summary>How far apart two lines can be and still be taken as the same spoken line.</summary>
    public const double MatchToleranceSeconds = 0.75;

    private const double SearchWindowSeconds = 60;
    private const double BinSeconds = 0.25;
    private const int MinimumMatchedLines = 10;
    private const double MinimumAgreement = 0.4;

    /// <summary>
    /// <paramref name="target"/> is the subtitle to fix and <paramref name="reference"/> the one that lines up, each as the seconds its lines
    /// appear. A synced result's offset is the nudge to give the target (positive shows it later), in whole 0.1 second steps.
    /// </summary>
    public static SubtitleSyncResultDto Estimate(IReadOnlyList<double> target, IReadOnlyList<double> reference)
    {
        if (target.Count < MinimumMatchedLines || reference.Count < MinimumMatchedLines)
        {
            return Failed("Can't sync automatically, use the nudge. One of the subtitles has too few lines to line up.");
        }

        var targetSorted = target.OrderBy(value => value).ToArray();
        var referenceSorted = reference.OrderBy(value => value).ToArray();

        // Every pair of lines close enough to be the same line votes for the shift that would line them up; the true shift collects most votes.
        var votes = new Dictionary<int, int>();
        var windowStart = 0;
        foreach (var line in referenceSorted)
        {
            while (windowStart < targetSorted.Length && targetSorted[windowStart] < line - SearchWindowSeconds)
            {
                windowStart++;
            }

            for (var index = windowStart; index < targetSorted.Length && targetSorted[index] <= line + SearchWindowSeconds; index++)
            {
                var bin = (int)Math.Round((targetSorted[index] - line) / BinSeconds);
                votes[bin] = votes.GetValueOrDefault(bin) + 1;
            }
        }

        if (votes.Count == 0)
        {
            return Failed("Can't sync automatically, use the nudge. The two subtitles do not overlap.");
        }

        // The best place is the bin and its two neighbours together, so a shift that falls between two bins is not split.
        var bestBin = votes.Keys.OrderByDescending(bin => votes.GetValueOrDefault(bin - 1) + votes[bin] + votes.GetValueOrDefault(bin + 1)).ThenBy(Math.Abs).First();
        var centre = bestBin * BinSeconds;

        // Refine: the middle of the real differences around the peak, for the lines that really match.
        var differences = new List<double>();
        foreach (var line in referenceSorted)
        {
            var nearest = NearestDifference(targetSorted, line, centre);
            if (nearest is { } difference && Math.Abs(difference - centre) <= MatchToleranceSeconds)
            {
                differences.Add(difference);
            }
        }

        var needed = Math.Max(MinimumMatchedLines, (int)Math.Ceiling(Math.Min(referenceSorted.Length, targetSorted.Length) * MinimumAgreement));
        if (differences.Count < needed)
        {
            return Failed("Can't sync automatically, use the nudge. The two subtitles do not line up closely enough to be sure.");
        }

        differences.Sort();
        var middle = differences[differences.Count / 2];
        // The target is "middle" seconds later than the reference, so it needs to move by the opposite amount.
        var offset = Math.Round(-middle, 1, MidpointRounding.AwayFromZero);
        offset = Math.Clamp(offset, -120, 120);
        return new SubtitleSyncResultDto
        {
            Synced = true,
            OffsetSeconds = offset == 0 ? 0 : offset,
            MatchedLines = differences.Count,
            Message = offset == 0
                ? "These subtitles already line up."
                : $"Lined up by comparing {differences.Count} lines. Check a scene; the nudge can undo this.",
        };
    }

    private static double? NearestDifference(double[] target, double line, double expected)
    {
        // Binary search for where the line would be if the target were shifted by the expected amount.
        var wanted = line + expected;
        var low = 0;
        var high = target.Length - 1;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (target[mid] < wanted)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        double? best = null;
        for (var index = Math.Max(0, low - 1); index <= Math.Min(target.Length - 1, low); index++)
        {
            var difference = target[index] - line;
            if (best is null || Math.Abs(difference - expected) < Math.Abs(best.Value - expected))
            {
                best = difference;
            }
        }

        return best;
    }

    private static SubtitleSyncResultDto Failed(string message) => new() { Synced = false, Message = message };
}
