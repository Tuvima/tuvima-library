using System.Globalization;
using System.Text.RegularExpressions;

namespace MediaEngine.Application.PlayerConveniences;

/// <summary>Reads when each line of a subtitle file appears (SubRip and WebVTT). Only the times are read; the words are not kept.</summary>
public static partial class SubtitleCueReader
{
    // 00:01:02,500 --> 00:01:04,000 (SubRip), 00:01:02.500 --> ... or 01:02.500 --> ... (WebVTT).
    [GeneratedRegex(@"(?<h>\d{1,2}:)?(?<m>\d{1,2}):(?<s>\d{2})[.,](?<f>\d{1,3})\s*-->", RegexOptions.CultureInvariant)]
    private static partial Regex CueTime();

    [GeneratedRegex(@"(?<h>\d{1,2}:)?(?<m>\d{1,2}):(?<s>\d{2})(?<sep>[.,])(?<f>\d{1,3})", RegexOptions.CultureInvariant)]
    private static partial Regex AnyTime();

    /// <summary>
    /// The same subtitle with every line moved by <paramref name="seconds"/> (positive shows the lines later). Only the times on the
    /// <c>--&gt;</c> lines change; a time that would fall before the start becomes zero. The file on disk is never touched: this works on the text served.
    /// </summary>
    public static string Shift(string text, double seconds)
    {
        if (string.IsNullOrEmpty(text) || seconds == 0)
        {
            return text;
        }

        var lines = text.Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            if (!lines[index].Contains("-->", StringComparison.Ordinal))
            {
                continue;
            }

            lines[index] = AnyTime().Replace(lines[index], match =>
            {
                var hours = match.Groups["h"].Success ? int.Parse(match.Groups["h"].Value.TrimEnd(':'), CultureInfo.InvariantCulture) : 0;
                var fraction = match.Groups["f"].Value.PadRight(3, '0');
                var total = hours * 3600d + int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture) * 60d
                    + int.Parse(match.Groups["s"].Value, CultureInfo.InvariantCulture) + int.Parse(fraction, CultureInfo.InvariantCulture) / 1000d + seconds;
                var millis = (long)Math.Round(Math.Max(0, total) * 1000, MidpointRounding.AwayFromZero);
                return string.Create(CultureInfo.InvariantCulture,
                    $"{millis / 3_600_000:00}:{millis / 60_000 % 60:00}:{millis / 1000 % 60:00}{match.Groups["sep"].Value}{millis % 1000:000}");
            });
        }

        return string.Join('\n', lines);
    }

    /// <summary>The second each line appears, in the order the file lists them. Empty when the text has no timed lines.</summary>
    public static IReadOnlyList<double> ReadStarts(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var starts = new List<double>();
        foreach (Match match in CueTime().Matches(text))
        {
            var hours = match.Groups["h"].Success ? int.Parse(match.Groups["h"].Value.TrimEnd(':'), CultureInfo.InvariantCulture) : 0;
            var minutes = int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture);
            var seconds = int.Parse(match.Groups["s"].Value, CultureInfo.InvariantCulture);
            var fraction = match.Groups["f"].Value;
            var millis = int.Parse(fraction.PadRight(3, '0'), CultureInfo.InvariantCulture);
            starts.Add(hours * 3600d + minutes * 60d + seconds + millis / 1000d);
        }

        return starts;
    }
}
