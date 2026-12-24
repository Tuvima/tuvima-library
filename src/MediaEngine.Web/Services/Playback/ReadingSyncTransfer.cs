using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Services.Integration;

namespace MediaEngine.Web.Services.Playback;

/// <summary>A single, short-lived request to preview a passage in this circuit. Never persisted in the address.</summary>
public sealed class ReadingSyncTransfer
{
    private (Guid Profile, ReadingSyncMatchDto Match, double? Seconds, long At)? _pending;

    public void Offer(Guid profile, ReadingSyncMatchDto match, double? seconds = null) =>
        _pending = (profile, match, seconds, Environment.TickCount64);

    public ReadingSyncMatchDto? Take(Guid? profile, Guid book) => Take(profile, book, out _);

    public ReadingSyncMatchDto? Take(Guid? profile, Guid book, out double? seconds)
    {
        seconds = null;
        var pending = _pending;
        _pending = null;
        if (pending is not { } p || profile != p.Profile || book != p.Match.BookId ||
            Environment.TickCount64 - p.At >= 60000)
        {
            return null;
        }

        if (p.Seconds is double position && Near([p.Match], p.Match.AudioId, position) != null)
        {
            seconds = position;
        }
        return p.Match;
    }

    // Only interpolate between verified passages in a single file. The estimate
    // selects an excerpt for Whisper and is never itself a playback destination.
    public static (Guid Audio, long Position)? Estimate(IEnumerable<ReadingSyncMatchDto> matches, int word)
    {
        var groups = matches.GroupBy(m => m.AudioId).ToArray();
        if (groups.Length != 1 || word < 0 || groups[0].Select(m => m.Anchor.SpineIndex).Distinct().Count() != 1)
        {
            return null;
        }
        var anchors = groups[0].Select(m => m.Anchor).OrderBy(a => a.FirstWord).ToArray();
        var left = anchors.LastOrDefault(a => a.FirstWord <= word);
        var right = anchors.FirstOrDefault(a => a.FirstWord > word);
        if (left == null || right == null || left.StartMs >= right.StartMs)
        {
            return null;
        }
        var fraction = (double)(word - left.FirstWord) / (right.FirstWord - left.FirstWord);
        return (groups[0].Key, left.StartMs + (long)((right.StartMs - left.StartMs) * fraction));
    }

    public static async Task<bool> CheckAsync(IEngineApiClient api, Guid book, Guid audio, long position, CancellationToken ct)
    {
        if (!await api.CheckReadingSyncAsync(book, audio, position, ct))
        {
            return false;
        }
        for (var poll = 0; poll < 72; poll++)
        {
            var target = await api.GetReadingSyncTargetAsync(audio, position, ct);
            if (target?.BookId != book)
            {
                return false;
            }
            if (!target.Pending)
            {
                return true;
            }
            await Task.Delay(poll < 32 ? 250 : 2800, ct);
        }
        return false;
    }

    // Never skip ahead of the listener or send them back more than a minute.
    public static ReadingSyncMatchDto? Near(IEnumerable<ReadingSyncMatchDto> matches, Guid audio, double seconds) =>
        matches.Where(m => m.AudioId == audio && m.Anchor.StartMs <= seconds * 1000 &&
                seconds * 1000 - m.Anchor.StartMs <= 60000 &&
                (!m.Anchor.IsSentence || seconds * 1000 < m.Anchor.EndMs))
            .OrderByDescending(m => m.Anchor.IsSentence)
            .ThenByDescending(m => seconds * 1000 < m.Anchor.EndMs)
            .ThenByDescending(m => m.Anchor.StartMs).FirstOrDefault();
}
