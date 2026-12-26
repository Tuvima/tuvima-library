using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal enum WorldSourceFormat { PlainText, Epub, ComicInfo, SubRip, WebVtt, Lyrics }

// The server selects a verified source, not a caller-supplied path. The grant covers one
// 1-based paragraph, cue or metadata line. Sidecar bytes have their own fingerprint.
internal sealed record WorldSelection(WorldExcerpt Grant, WorldSourceFormat Format, string Sha256, int Ordinal,
    string? Member = null, string? Track = null, long OffsetMs = 0)
{
    public override string ToString() => "Selected World source";
}

internal sealed record WorldCursor(WorldFile File, WorldIdentities Identities, WorldSelection Selection,
    long Permission, bool CanRead, string? Track = null, long? PositionMs = null, bool Aligned = false);

internal sealed record WorldPassage(WorldExcerpt Excerpt, long? StartMs, long? EndMs)
{
    public override string ToString() => "Selected World passage";
}

internal static partial class WorldSourceReader
{
    private const int MaxText = 2 * 1024 * 1024;
    private const int MaxArchive = 64 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static async Task<WorldPassage?> ReadAsync(WorldCursor cursor, Func<WorldCursor?> current,
        Func<CancellationToken, Task<Stream>> open, TimeProvider clock, CancellationToken ct)
    {
        var selection = cursor.Selection;
        var grant = selection.Grant;
        bool Allowed() => !ct.IsCancellationRequested && cursor.CanRead && cursor.Permission > 0 && current() == cursor &&
            WorldDiscovery.Allowed(cursor.File, cursor.Identities, grant, Destination.BuiltIn, clock.GetUtcNow());
        bool timed = selection.Format is WorldSourceFormat.SubRip or WorldSourceFormat.WebVtt or WorldSourceFormat.Lyrics;
        bool archive = selection.Format is WorldSourceFormat.Epub or WorldSourceFormat.ComicInfo;
        if (!Allowed() || selection.Ordinal is < 1 or > 100000 || grant.Text != "" ||
            selection.Sha256.Length != 64 || !selection.Sha256.All(char.IsAsciiHexDigit) ||
            grant.Reveal == null || !cursor.Aligned || !Supports(grant.Kind, selection.Format) ||
            timed && (string.IsNullOrWhiteSpace(selection.Track) || cursor.Track != selection.Track ||
                cursor.PositionMs is not >= 0) ||
            !timed && (selection.Track != null || selection.OffsetMs != 0) ||
            !archive && selection.Member != null)
        {
            return null;
        }

        try
        {
            await using var stream = await open(ct);
            if (!Allowed() || !stream.CanRead || !stream.CanSeek || stream.Length <= 0 ||
                stream.Length > (archive ? MaxArchive : MaxText))
            {
                return null;
            }
            stream.Position = 0;
            var bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, ct);
            if (!Allowed() || !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), selection.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            var passage = archive ? Archive(bytes, selection) : ReadText(Utf8.GetString(bytes).TrimStart('\uFEFF'), selection);
            if (passage == null || !Allowed() || passage.EndMs > cursor.PositionMs ||
                WorldDiscovery.Extract(passage.Excerpt) is not { Length: > 0 })
            {
                return null;
            }
            return passage;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException or DecoderFallbackException
            or UnauthorizedAccessException or OperationCanceledException or OverflowException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool Supports(WorldTextKind kind, WorldSourceFormat format) => format switch
    {
        WorldSourceFormat.Epub => kind == WorldTextKind.Books,
        WorldSourceFormat.ComicInfo => kind == WorldTextKind.Comics,
        WorldSourceFormat.PlainText => kind is WorldTextKind.Books or WorldTextKind.Comics or WorldTextKind.Music,
        WorldSourceFormat.SubRip or WorldSourceFormat.WebVtt => kind is WorldTextKind.Movies or WorldTextKind.TV
            or WorldTextKind.Audiobooks or WorldTextKind.Music,
        WorldSourceFormat.Lyrics => kind == WorldTextKind.Music,
        _ => false
    };

    private static WorldPassage? Archive(byte[] bytes, WorldSelection selection)
    {
        var member = selection.Member;
        bool comic = selection.Format == WorldSourceFormat.ComicInfo;
        if (string.IsNullOrEmpty(member) || member.Length > 512 || member.Contains('\\') || member.Contains(':') ||
            member.Split('/').Any(x => x is "" or "." or "..") ||
            (comic ? member != "ComicInfo.xml" : !member.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        if (zip.Entries.Count > 4096 || zip.Entries.Count(x => x.FullName.Equals(member, StringComparison.OrdinalIgnoreCase)) != 1 ||
            zip.GetEntry(member) is not { } entry || entry.Length is <= 0 or > MaxText ||
            entry.Length > 200L * entry.CompressedLength)
        {
            return null;
        }
        using var content = entry.Open();
        var document = new byte[(int)entry.Length];
        content.ReadExactly(document);
        if (content.ReadByte() != -1)
        {
            return null;
        }
        using var reader = XmlReader.Create(new MemoryStream(document), new XmlReaderSettings
        {
            XmlResolver = null,
            DtdProcessing = DtdProcessing.Prohibit,
            MaxCharactersInDocument = MaxText
        });
        while (reader.Read())
        {
            if (reader.Depth > 64)
            {
                return null;
            }
        }
        using var safe = XmlReader.Create(new MemoryStream(document), reader.Settings);
        var root = XDocument.Load(safe).Root;
        if (comic)
        {
            var summaries = root?.Elements("Summary").Take(2).ToArray();
            return root?.Name == "ComicInfo" && summaries is [{ HasElements: false } summary]
                ? Line(summary.Value, selection) : null;
        }
        if (root?.Name.LocalName != "html" || root.Name.NamespaceName is not ("" or "http://www.w3.org/1999/xhtml"))
        {
            return null;
        }
        var ns = root.Name.Namespace;
        var paragraph = root.Element(ns + "body")?.Descendants(ns + "p").ElementAtOrDefault(selection.Ordinal - 1);
        if (paragraph == null || paragraph.AncestorsAndSelf().Any(e => e.Attribute("hidden") != null ||
            e.Attribute("aria-hidden")?.Value == "true" || e.Attribute("style") != null ||
            e.Name.LocalName is "script" or "template" or "aside" or "nav"))
        {
            return null;
        }
        return new(selection.Grant with { Format = WorldTextFormat.Paragraph, Text = paragraph.ToString(SaveOptions.DisableFormatting) }, null, null);
    }

    private static WorldPassage? Line(string text, WorldSelection selection)
    {
        var line = text.ReplaceLineEndings("\n").Split('\n').ElementAtOrDefault(selection.Ordinal - 1);
        return line == null ? null : new(selection.Grant with { Text = line.Trim(), Format = WorldTextFormat.Text }, null, null);
    }

    [GeneratedRegex(@"^(?:(\d{2}):)?([0-5]\d):([0-5]\d)[.,](\d{3})$", RegexOptions.CultureInvariant)]
    private static partial Regex Timestamp();

    [GeneratedRegex(@"^\[(\d{1,3}):([0-5]\d)\.(\d{2,3})\]([^\[\]]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Lyric();

    private static long Time(Match match, bool lyric)
    {
        int Number(int group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
        int fraction = int.Parse(match.Groups[lyric ? 3 : 4].Value.PadRight(3, '0'), CultureInfo.InvariantCulture);
        return lyric ? Number(1) * 60000L + Number(2) * 1000L + fraction
            : (match.Groups[1].Success ? Number(1) * 3600000L : 0) + Number(2) * 60000L + Number(3) * 1000L + fraction;
    }

    private static WorldPassage? ReadText(string text, WorldSelection selection)
    {
        if (selection.Format == WorldSourceFormat.PlainText)
        {
            return Line(text, selection);
        }
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        long start, end;
        string words;
        if (selection.Format == WorldSourceFormat.Lyrics)
        {
            if (selection.Ordinal >= lines.Length || lines.Any(x => x.StartsWith("[offset:", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            var line = Lyric().Match(lines[selection.Ordinal - 1]);
            var next = Lyric().Match(lines[selection.Ordinal]);
            if (!line.Success || !next.Success)
            {
                return null;
            }
            start = Time(line, true);
            end = Time(next, true);
            words = line.Groups[4].Value;
        }
        else
        {
            bool vtt = selection.Format == WorldSourceFormat.WebVtt;
            if (vtt && lines[0] != "WEBVTT" || lines.Any(x => x.StartsWith("X-TIMESTAMP-MAP", StringComparison.Ordinal)))
            {
                return null;
            }
            int count = 0, i = 0;
            if (vtt)
            {
                // Skip the header including metadata before the first blank line.
                while (i < lines.Length && lines[i].Length != 0)
                {
                    i++;
                }
            }
            while (i < lines.Length)
            {
                if (string.IsNullOrWhiteSpace(lines[i]))
                {
                    i++;
                    continue;
                }
                int first = i;
                while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]))
                {
                    i++;
                }
                if (vtt && (lines[first] is "NOTE" or "STYLE" or "REGION" ||
                    lines[first].StartsWith("NOTE ", StringComparison.Ordinal) || lines[first].StartsWith("NOTE\t", StringComparison.Ordinal)))
                {
                    continue;
                }
                int cue = lines[first].Contains(" --> ", StringComparison.Ordinal) ? first : first + 1;
                count++;
                if (cue + 1 >= i || !lines[cue].Contains(" --> ", StringComparison.Ordinal) ||
                    !vtt && (cue == first || lines[first] != count.ToString(CultureInfo.InvariantCulture)))
                {
                    return null;
                }
                if (count == selection.Ordinal)
                {
                    i = cue;
                    break;
                }
            }
            if (i == lines.Length)
            {
                return null;
            }
            var range = lines[i].Split(" --> ");
            if (range.Length != 2 || Timestamp().Match(range[0]) is not { Success: true } a ||
                Timestamp().Match(range[1]) is not { Success: true } b)
            {
                return null;
            }
            start = Time(a, false);
            end = Time(b, false);
            words = string.Join(" ", lines.Skip(i + 1).TakeWhile(x => !string.IsNullOrWhiteSpace(x)));
        }
        start = checked(start + selection.OffsetMs);
        end = checked(end + selection.OffsetMs);
        if (start < 0 || start >= end || end - start > 90000 || words.Contains('<') || words.Contains("-->", StringComparison.Ordinal))
        {
            return null;
        }
        return new(selection.Grant with { Text = words.Trim(), Format = WorldTextFormat.Text }, start, end);
    }
}
