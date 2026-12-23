using MediaEngine.Contracts.Playback;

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

    // Never skip ahead of the listener or send them back more than a minute.
    public static ReadingSyncMatchDto? Near(IEnumerable<ReadingSyncMatchDto> matches, Guid audio, double seconds) =>
        matches.Where(m => m.AudioId == audio && m.Anchor.StartMs <= seconds * 1000 &&
                seconds * 1000 - m.Anchor.StartMs <= 60000 &&
                (!m.Anchor.IsSentence || seconds * 1000 < m.Anchor.EndMs))
            .OrderByDescending(m => m.Anchor.IsSentence)
            .ThenByDescending(m => m.Anchor.StartMs).FirstOrDefault();
}
