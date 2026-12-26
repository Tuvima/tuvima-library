using System.Text.RegularExpressions;
using MediaEngine.Contracts.Playback;
using VersOne.Epub;

namespace MediaEngine.Application.Playback;

internal static class AdaptationPreview
{
    private static readonly Regex Title = new(@"<title\b[^>]*>([^<]+)</title>",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Word = new(@"[\p{L}\p{Nd}]+(?:['’]+[\p{L}\p{Nd}]+)*", RegexOptions.NonBacktracking);

    public static async Task<PassagePreview?> ReadAsync(string path, EditionPosition position, string? search,
        string? subtitle, CancellationToken ct)
    {
        var book = await EpubReader.ReadBookAsync(path).ConfigureAwait(false);
        var preview = Find(book.ReadingOrder.Select(s => AdaptationIndex.SectionText(s.Content ?? "")).ToArray(),
            position, search, subtitle, ct);
        if (preview?.Position.SpineIndex is not int spine)
        {
            return null;
        }
        return preview with { Heading = Heading(book.ReadingOrder[spine].Content ?? "") };
    }

    internal static string? Heading(string html)
    {
        var raw = Title.Match(html).Groups[1].Value;
        var title = System.Net.WebUtility.HtmlDecode(raw).Trim();
        return title.Length switch
        {
            0 => null,
            > 120 => title[..119] + "…",
            _ => title
        };
    }

    internal static PassagePreview? Find(string[] sections, EditionPosition position, string? search,
        string? subtitle, CancellationToken ct)
    {
        if (position.Kind != PlacementKind.Passage || !position.IsValid() || search?.Length > 100)
        {
            return null;
        }
        var spine = position.SpineIndex!.Value;
        var start = (int)position.Start;
        if (spine >= sections.Length)
        {
            return null;
        }
        var query = ReadingSyncIndex.Words(search ?? "");
        if (!string.IsNullOrWhiteSpace(search))
        {
            if (query.Length == 0 || query.Length > 30)
            {
                return null;
            }
            var found = false;
            for (var i = 0; i < sections.Length && !found; i++)
            {
                ct.ThrowIfCancellationRequested();
                var words = ReadingSyncIndex.Words(sections[i]);
                var at = words.AsSpan().IndexOf(query);
                if (at >= 0)
                {
                    spine = i;
                    start = Math.Max(0, at - 20);
                    found = true;
                }
            }
            if (!found)
            {
                return null;
            }
        }

        EditionPosition? Locate(int section, int offset)
        {
            if (section < 0 || section >= sections.Length)
            {
                return null;
            }
            var words = ReadingSyncIndex.Words(sections[section]);
            if (offset < 0 || offset >= words.Length)
            {
                return null;
            }
            var end = Math.Min(words.Length, offset + 90);
            return new(PlacementKind.Passage, offset, end - 1, section, ReadingSyncIndex.Check(words[offset..end]));
        }

        var located = Locate(spine, start);
        if (located == null || (query.Length == 0 && position != located))
        {
            return null;
        }
        EditionPosition? Adjacent(int direction)
        {
            if (direction < 0 && start > 0)
            {
                return Locate(spine, Math.Max(0, start - 65));
            }
            if (direction > 0 && Locate(spine, start + 90) != null)
            {
                return Locate(spine, start + 65);
            }
            for (var i = spine + direction; i >= 0 && i < sections.Length; i += direction)
            {
                ct.ThrowIfCancellationRequested();
                var size = ReadingSyncIndex.Words(sections[i]).Length;
                if (size >= 6)
                {
                    return Locate(i, direction > 0 ? 0 : Math.Max(0, size - 90));
                }
            }
            return null;
        }
        var text = sections[spine];
        var matches = Word.Matches(text);
        var last = (int)located.End!.Value;
        if (matches.Count <= last)
        {
            return null;
        }
        var excerpt = text[matches[start].Index..(matches[last].Index + matches[last].Length)];
        var before = start > 0 ? "…" : "";
        var after = last + 1 < matches.Count || excerpt.Length > 1600 ? "…" : "";
        return new(subtitle, before + excerpt[..Math.Min(1600, excerpt.Length)] + after,
            located, Adjacent(-1), Adjacent(1), null);
    }
}
