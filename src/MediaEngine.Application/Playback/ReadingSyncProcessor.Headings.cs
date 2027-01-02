using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using MediaEngine.AI.Whisper;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.Playback;
using VersOne.Epub;

namespace MediaEngine.Application.Playback;

public sealed partial class ReadingSyncProcessor
{
    internal async Task HeadingsAsync(HeadingJob job, CancellationToken ct)
    {
        await store.ReserveHeadingAsync(job, ct).ConfigureAwait(false);
        var audio = new FileInfo(job.AudioPath);
        if (!audio.Exists || audio.LinkTarget != null)
        {
            return;
        }

        var probe = job.Inspection == null ? null : JsonSerializer.Deserialize<MediaProbeResult>(job.Inspection);
        probe ??= await ffmpeg.ProbeAsync(job.AudioPath, ct).ConfigureAwait(false);
        if (probe == null)
        {
            return;
        }

        var markers = probe.Chapters.Count == 0
            ? [new MediaProbeChapter(0, null, 0, probe.Duration.TotalSeconds)]
            : probe.Chapters.Where(c => double.IsFinite(c.StartSeconds) && c.StartSeconds >= 0)
                .OrderBy(c => c.StartSeconds).Take(2000).ToArray();

        var labels = JsonSerializer.Deserialize<List<ReadingChapterLabelDto>>(job.Titles) ?? [];
        var next = -1;
        if (job.Book is Guid book && job.BookPath != null)
        {
            var file = new FileInfo(job.BookPath);
            if (!file.Exists || file.LinkTarget != null)
            {
                return;
            }

            var matches = sync.Read(book, job.Audio);
            if (matches.Length != 0)
            {
                var epub = await EpubReader.ReadBookAsync(job.BookPath).ConfigureAwait(false);
                var titles = NavigationTitles(epub);
                for (var i = 0; i < markers.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var marker = markers[i];
                    if (!GenericTitle(marker.Title))
                    {
                        continue;
                    }

                    var start = (long)(marker.StartSeconds * 1000);
                    var end = i + 1 < markers.Length ? (long)(markers[i + 1].StartSeconds * 1000) : long.MaxValue;
                    if (MatchedHeading(matches, titles, start, end) is { } title)
                    {
                        labels.Add(new(job.Audio, marker.Index, start, title));
                    }
                }
            }
        }
        else
        {
            // Keep decoding bounded to one generic opening per idle turn.
            var i = job.Next;
            while (i < markers.Length && !GenericTitle(markers[i].Title))
            {
                i++;
            }

            if (i < markers.Length)
            {
                var marker = markers[i];
                var end = i + 1 < markers.Length ? markers[i + 1].StartSeconds : probe.Duration.TotalSeconds;
                var length = Math.Min(12, end - marker.StartSeconds);
                if (length >= 2 && await SpokenOpeningAsync(job, marker.StartSeconds, length, ct).ConfigureAwait(false) is { } title)
                {
                    labels.Add(new(job.Audio, marker.Index, (long)(marker.StartSeconds * 1000), title));
                }

                if (i + 1 < markers.Length)
                {
                    next = i + 1;
                }
            }
        }
        await store.FinishHeadingAsync(job, next, JsonSerializer.Serialize(labels), ct).ConfigureAwait(false);
    }

    private async Task<string?> SpokenOpeningAsync(HeadingJob job, double start, double length, CancellationToken ct)
    {
        var path = Path.Combine(Path.GetTempPath(), $"tuvima-opening-{Guid.NewGuid():N}.wav");
        try
        {
            var decoded = await ffmpeg.RunBackgroundAsync(new string[]
            {
                "-nostdin", "-v", "error", "-ss", start.ToString(CultureInfo.InvariantCulture),
                "-i", job.AudioPath, "-t", length.ToString(CultureInfo.InvariantCulture),
                "-map", "0:a:0", "-vn", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", "-n", path
            }, ct).ConfigureAwait(false);
            if (decoded.ExitCode != 0)
            {
                throw new InvalidDataException("Chapter opening unavailable");
            }

            var english = ReadingSyncRepository.LanguageKey(job.Language) == "en";
            var words = await speech.AlignAudiobookAsync(path, english, ct).ConfigureAwait(false);
            return SpokenHeading(WithinExcerpt(words, (int)(length * 1000)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    internal static Dictionary<int, string> NavigationTitles(EpubBook book)
    {
        var result = new Dictionary<int, string>();
        var items = new Queue<EpubNavigationItem>(book.Navigation ?? []);
        var headings = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        while (items.TryDequeue(out var item))
        {
            foreach (var nested in item.NestedItems ?? [])
            {
                items.Enqueue(nested);
            }

            if (item.HtmlContentFile?.FileName is not { } name || string.IsNullOrWhiteSpace(item.Title))
            {
                continue;
            }

            if (!headings.TryGetValue(name, out var names))
            {
                headings[name] = names = [];
            }

            names.Add(item.Title.Trim());
        }
        for (var spine = 0; spine < book.ReadingOrder.Count; spine++)
        {
            var file = book.ReadingOrder[spine];
            if (headings.TryGetValue(file.FileName, out var names))
            {
                // Two different links into the same document require finer-grained evidence.
                if (names.Count == 1 && SafeTitle(names.Single()))
                {
                    result[spine] = names.Single();
                }
            }
            else if (StructuredHeading(file.Content) is { } heading)
            {
                result[spine] = heading;
            }
        }
        return result;
    }

    // Some EPUB 3 books have a navigation document that does not resolve to
    // spine files. Only use a single explicit heading before the body prose.
    internal static string? StructuredHeading(string? content)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Length > 4 * 1024 * 1024)
        {
            return null;
        }

        try
        {
            using var reader = XmlReader.Create(new StringReader(content), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                MaxCharactersInDocument = 4 * 1024 * 1024
            });
            var root = XElement.Load(reader);
            var body = root.Elements().FirstOrDefault(e => e.Name.LocalName == "body");
            if (body == null)
            {
                return null;
            }

            var candidates = body.Descendants().Where(e => e.Name.LocalName is "h1" or "h2").Take(2).ToList();
            if (candidates.Count > 1)
            {
                return null;
            }

            if (candidates.Count == 1)
            {
                if (body.Descendants().TakeWhile(e => e != candidates[0]).Any(e =>
                        e.Name.LocalName == "p" && !string.IsNullOrWhiteSpace(e.Value)))
                {
                    return null;
                }

                var text = string.Join(' ', candidates[0].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (SafeTitle(text))
                {
                    return text;
                }
            }
            var title = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "title")?.Value.Split(',')[0].Trim();
            return title != null && SafeTitle(title) && Opening.IsMatch(title) ? title : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    internal static string? MatchedHeading(IEnumerable<ReadingSyncAnchorDto> matches,
        IReadOnlyDictionary<int, string> titles, long start, long end)
    {
        // Only opening evidence can name a marker. Retried positions past credits,
        // a continuation midway through a spine and conflicting passages do not qualify.
        var nearby = matches.Where(a => a.StartMs >= start && a.StartMs - start < 16000
            && a.EndMs <= end && a.EndMs > a.StartMs && a.MatchedWords >= 6).ToArray();
        if (nearby.Length == 0 || nearby.Min(a => a.FirstWord) is < 0 or > 32 ||
            nearby.Select(a => a.SpineIndex).Distinct().Count() != 1)
        {
            return null;
        }

        return titles.GetValueOrDefault(nearby[0].SpineIndex);
    }

    internal static bool GenericTitle(string? title) =>
        string.IsNullOrWhiteSpace(title) || Generic.IsMatch(title.Trim());

    private static readonly Regex Generic = new(@"^(?:(?:track|chapter)\s*#?\s*)?[0-9]+$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    private static readonly Regex Opening = new(
        @"^(?:(?:chapter|part|book)\s+(?:[0-9]+|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety)(?:[- ](?:one|two|three|four|five|six|seven|eight|nine))?|introduction|prologue|epilogue|interlude|preface|foreword|afterword|opening credits|closing credits|acknowledgments|acknowledgements)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    private static bool SafeTitle(string value) => value.Length is > 0 and <= 120
        && !value.Any(char.IsControl) && value.IndexOfAny(['<', '>']) < 0;

    internal static string? SpokenHeading(IReadOnlyList<TranscriptionSegment> words)
    {
        if (words.Count < 2 || words[0].StartMs is < 0 or > 4000)
        {
            return null;
        }

        for (var i = 0; i < Math.Min(6, words.Count - 1); i++)
        {
            if (words[i].EndMs <= words[i].StartMs || words[i].EndMs > 6500)
            {
                return null;
            }

            if (words[i + 1].StartMs - words[i].EndMs < 350)
            {
                continue;
            }

            var title = string.Join(" ", words.Take(i + 1).Select(w => w.Text.Trim())).TrimEnd('.', ':');
            return SafeTitle(title) && Opening.IsMatch(title) ? title : null;
        }
        return null;
    }
}
