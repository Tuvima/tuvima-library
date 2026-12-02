using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>How one channel was joined to a guide channel.</summary>
internal sealed record GuideChannelMatch(Guid ChannelId, string? GuideChannelId, string Match);

/// <summary>
/// Joins channels to the channels of a guide file (spec live-tv-and-dvr D11): first by the playlist's own channel id, then by name, and a
/// channel nothing matches is reported as unmatched. A name that fits several guide channels is not guessed; it is unmatched.
/// </summary>
internal static class GuideChannelMatcher
{
    public static IReadOnlyList<GuideChannelMatch> Match(IReadOnlyList<LiveTvChannel> channels, IReadOnlyList<XmltvChannel> guide)
    {
        var byId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var guideChannel in guide)
        {
            byId.TryAdd(guideChannel.Id, guideChannel.Id);
            foreach (var name in guideChannel.DisplayNames)
            {
                var key = Normalize(name);
                if (key.Length == 0)
                {
                    continue;
                }

                if (!byName.TryGetValue(key, out var ids))
                {
                    byName[key] = ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }

                ids.Add(guideChannel.Id);
            }
        }

        var result = new List<GuideChannelMatch>(channels.Count);
        foreach (var channel in channels)
        {
            if (!string.IsNullOrWhiteSpace(channel.ProviderChannelId) && byId.TryGetValue(channel.ProviderChannelId.Trim(), out var id))
            {
                result.Add(new GuideChannelMatch(channel.Id, id, LiveTvGuideMatches.Id));
                continue;
            }

            string? named = null;
            foreach (var candidate in new[] { channel.OriginalName, channel.GuideNumber, channel.UserName })
            {
                var key = Normalize(candidate);
                if (key.Length > 0 && byName.TryGetValue(key, out var ids) && ids.Count == 1)
                {
                    named = ids.First();
                    break;
                }
            }

            result.Add(named is null
                ? new GuideChannelMatch(channel.Id, null, LiveTvGuideMatches.Unmatched)
                : new GuideChannelMatch(channel.Id, named, LiveTvGuideMatches.Name));
        }

        return result;
    }

    /// <summary>Lower case, letters and digits only, so "ABC HD" and "abc-hd" meet.</summary>
    internal static string Normalize(string? name) =>
        string.IsNullOrWhiteSpace(name) ? string.Empty : new string(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
