using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MediaEngine.Api.Services.LiveTv;

internal sealed record XmltvChannel(string Id, IReadOnlyList<string> DisplayNames);

internal sealed record XmltvReadResult(IReadOnlyList<XmltvChannel> Channels, int ProgrammesKept);

internal sealed record XmltvProgramme(
    string ChannelId,
    DateTimeOffset Start,
    DateTimeOffset End,
    string Title,
    string? SubTitle,
    string? Description,
    string? Category,
    string? Rating,
    int? Season,
    int? Episode);

/// <summary>
/// Reads an XMLTV guide as a stream. The channels come first (the format puts them before the programs); the caller is shown them once and says
/// which it wants, so a huge guide for thousands of channels keeps only the programs inside the window for the channels in use.
/// </summary>
internal static partial class XmltvReader
{
    public static async Task<XmltvReadResult> ReadAsync(
        Stream stream,
        Func<IReadOnlyList<XmltvChannel>, IReadOnlySet<string>> chooseChannels,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        Action<XmltvProgramme> onProgramme,
        CancellationToken ct)
    {
        var settings = new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreWhitespace = true,
        };

        var channels = new List<XmltvChannel>();
        IReadOnlySet<string>? wanted = null;
        var kept = 0;
        try
        {
            using var reader = XmlReader.Create(stream, settings);
            await reader.MoveToContentAsync().ConfigureAwait(false);
            if (reader.NodeType != XmlNodeType.Element || !string.Equals(reader.LocalName, "tv", StringComparison.OrdinalIgnoreCase))
            {
                throw new LiveTvSourceException("That does not look like a guide file (XMLTV).");
            }

            var more = await reader.ReadAsync().ConfigureAwait(false);
            while (more)
            {
                ct.ThrowIfCancellationRequested();
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "channel")
                {
                    var element = (XElement)await XNode.ReadFromAsync(reader, ct).ConfigureAwait(false);
                    var id = element.Attribute("id")?.Value;
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        channels.Add(new XmltvChannel(
                            id.Trim(),
                            element.Elements("display-name").Select(name => name.Value.Trim()).Where(name => name.Length > 0).ToList()));
                    }

                    more = !reader.EOF;
                }
                else if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "programme")
                {
                    wanted ??= chooseChannels(channels);
                    var channelId = reader.GetAttribute("channel")?.Trim();
                    var start = ParseTime(reader.GetAttribute("start"));
                    var stop = ParseTime(reader.GetAttribute("stop"));
                    if (channelId is null || !wanted.Contains(channelId) || start is null || stop is null
                        || stop <= start || stop < windowStart || start > windowEnd)
                    {
                        await reader.SkipAsync().ConfigureAwait(false);
                        more = !reader.EOF;
                        continue;
                    }

                    var element = (XElement)await XNode.ReadFromAsync(reader, ct).ConfigureAwait(false);
                    var title = element.Element("title")?.Value.Trim();
                    if (!string.IsNullOrEmpty(title))
                    {
                        var (season, episode) = ReadEpisode(element);
                        onProgramme(new XmltvProgramme(
                            channelId, start.Value, stop.Value, title,
                            Clean(element.Element("sub-title")?.Value),
                            Clean(element.Element("desc")?.Value),
                            Clean(element.Element("category")?.Value),
                            Clean(element.Element("rating")?.Element("value")?.Value),
                            season, episode));
                        kept++;
                    }

                    more = !reader.EOF;
                }
                else
                {
                    more = await reader.ReadAsync().ConfigureAwait(false);
                }
            }
        }
        catch (XmlException)
        {
            throw new LiveTvSourceException("The guide file could not be read. It is not valid XMLTV.");
        }

        return new XmltvReadResult(channels, kept);
    }

    /// <summary>XMLTV time: <c>20261202180000 +0100</c>, with the seconds and the offset optional (no offset means UTC).</summary>
    internal static DateTimeOffset? ParseTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = TimeRegex().Match(text.Trim());
        if (!match.Success)
        {
            return null;
        }

        var seconds = match.Groups[6].Success ? int.Parse(match.Groups[6].Value, CultureInfo.InvariantCulture) : 0;
        var offset = TimeSpan.Zero;
        if (match.Groups[7].Success)
        {
            var sign = match.Groups[7].Value[0] == '-' ? -1 : 1;
            offset = new TimeSpan(sign * int.Parse(match.Groups[8].Value, CultureInfo.InvariantCulture), sign * int.Parse(match.Groups[9].Value, CultureInfo.InvariantCulture), 0);
        }

        try
        {
            return new DateTimeOffset(
                int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[5].Value, CultureInfo.InvariantCulture), seconds, offset).ToUniversalTime();
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static (int? Season, int? Episode) ReadEpisode(XElement programme)
    {
        foreach (var number in programme.Elements("episode-num"))
        {
            var system = number.Attribute("system")?.Value;
            var value = number.Value.Trim();
            if (string.Equals(system, "xmltv_ns", StringComparison.OrdinalIgnoreCase))
            {
                // "season . episode . part", each counted from zero and optionally "n/total".
                var parts = value.Split('.');
                return (ZeroBased(parts.ElementAtOrDefault(0)), ZeroBased(parts.ElementAtOrDefault(1)));
            }

            if (string.Equals(system, "onscreen", StringComparison.OrdinalIgnoreCase) && OnScreenRegex().Match(value) is { Success: true } match)
            {
                return (int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
            }
        }

        return (null, null);
    }

    private static int? ZeroBased(string? part)
    {
        var text = part?.Split('/')[0].Trim();
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n + 1 : null;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex(@"^(\d{4})(\d{2})(\d{2})(\d{2})(\d{2})(\d{2})?\s*(?:([+-])(\d{2})(\d{2}))?$", RegexOptions.CultureInvariant)]
    private static partial Regex TimeRegex();

    [GeneratedRegex(@"^S(\d{1,3})\s*E(\d{1,4})$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex OnScreenRegex();
}
