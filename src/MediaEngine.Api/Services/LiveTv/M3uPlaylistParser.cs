using System.Text.RegularExpressions;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>One channel read from a playlist.</summary>
/// <param name="Key">Stable across refreshes: the provider's channel id, else the name and group; a repeat gets a number added.</param>
internal sealed record M3uEntry(string Key, string? ProviderChannelId, string? ChannelNumber, string Name, string? Group, string StreamAddress);

/// <summary>
/// Reads an M3U playlist (extended form: <c>#EXTINF</c> lines with <c>tvg-id</c>, <c>tvg-chno</c> and <c>group-title</c>). Lines it cannot use are
/// skipped; a file with no channel at all, or that does not start like a playlist, is refused with a plain sentence.
/// </summary>
internal static partial class M3uPlaylistParser
{
    public const string UngroupedName = "Ungrouped";

    public static async Task<IReadOnlyList<M3uEntry>> ParseAsync(TextReader reader, int maxChannels, CancellationToken ct)
    {
        var entries = new List<M3uEntry>();
        var keyCounts = new Dictionary<string, int>(StringComparer.Ordinal);

        string? first = null;
        while (first is null)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
            {
                throw new LiveTvSourceException("The playlist is empty.");
            }

            line = line.TrimStart('﻿').Trim();
            if (line.Length > 0)
            {
                first = line;
            }
        }

        if (!first.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
        {
            throw new LiveTvSourceException("That does not look like a playlist (M3U). It should start with #EXTM3U.");
        }

        Pending? pending = null;
        string? lineGroup = null;
        string? line2;
        while ((line2 = await reader.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
        {
            var line = line2.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
            {
                pending = ParseInfo(line);
                lineGroup = null;
            }
            else if (line.StartsWith("#EXTGRP:", StringComparison.OrdinalIgnoreCase))
            {
                lineGroup = line["#EXTGRP:".Length..].Trim();
            }
            else if (line[0] != '#')
            {
                if (pending is not null && line.Contains("://", StringComparison.Ordinal))
                {
                    var group = FirstNonEmpty(pending.Group, lineGroup) ?? UngroupedName;
                    var name = string.IsNullOrWhiteSpace(pending.Name) ? FirstNonEmpty(pending.TvgName, pending.TvgId) ?? "Channel" : pending.Name;
                    var baseKey = !string.IsNullOrWhiteSpace(pending.TvgId)
                        ? "id:" + pending.TvgId.Trim()
                        : "name:" + name.Trim().ToLowerInvariant() + "|" + group.ToLowerInvariant();
                    var count = keyCounts.GetValueOrDefault(baseKey) + 1;
                    keyCounts[baseKey] = count;
                    entries.Add(new M3uEntry(
                        count == 1 ? baseKey : $"{baseKey}#{count}",
                        string.IsNullOrWhiteSpace(pending.TvgId) ? null : pending.TvgId.Trim(),
                        string.IsNullOrWhiteSpace(pending.ChannelNumber) ? null : pending.ChannelNumber.Trim(),
                        name.Trim(),
                        group,
                        line));
                    if (entries.Count > maxChannels)
                    {
                        throw new LiveTvSourceException($"The playlist has more than {maxChannels:N0} channels, more than Library keeps for one source.");
                    }
                }

                pending = null;
                lineGroup = null;
            }
        }

        if (entries.Count == 0)
        {
            throw new LiveTvSourceException("The playlist has no channels in it.");
        }

        return entries;
    }

    private static Pending ParseInfo(string line)
    {
        string? tvgId = null, tvgName = null, group = null, number = null;
        foreach (Match match in AttributeRegex().Matches(line))
        {
            var value = match.Groups[2].Value;
            switch (match.Groups[1].Value.ToLowerInvariant())
            {
                case "tvg-id": tvgId = value; break;
                case "tvg-name": tvgName = value; break;
                case "group-title": group = value; break;
                case "tvg-chno": number = value; break;
            }
        }

        // The channel's name is what follows the comma after the last quoted attribute.
        var searchFrom = Math.Max(0, line.LastIndexOf('"'));
        var comma = line.IndexOf(',', searchFrom);
        var name = comma >= 0 ? line[(comma + 1)..].Trim() : string.Empty;
        return new Pending(tvgId, tvgName, group, number, name);
    }

    private static string? FirstNonEmpty(params string?[] values) => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();

    private sealed record Pending(string? TvgId, string? TvgName, string? Group, string? ChannelNumber, string Name);

    [GeneratedRegex("([A-Za-z0-9_-]+)=\"([^\"]*)\"", RegexOptions.CultureInvariant)]
    private static partial Regex AttributeRegex();
}
