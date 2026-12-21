using MediaEngine.Contracts.Playback;

namespace MediaEngine.Web.Services.Playback;

/// <summary>A single, short-lived request to preview a passage in this circuit. Never persisted in the address.</summary>
public sealed class ReadingSyncTransfer
{
    private (Guid Profile, ReadingSyncMatchDto Match, long At)? _pending;

    public void Offer(Guid profile, ReadingSyncMatchDto match) =>
        _pending = (profile, match, Environment.TickCount64);

    public ReadingSyncMatchDto? Take(Guid? profile, Guid book)
    {
        var pending = _pending;
        _pending = null;
        return pending is { } p && profile == p.Profile && book == p.Match.BookId &&
            Environment.TickCount64 - p.At < 60000 ? p.Match : null;
    }

    // Never skip ahead of the listener or send them back more than a minute.
    public static ReadingSyncMatchDto? Near(IEnumerable<ReadingSyncMatchDto> matches, Guid audio, double seconds) =>
        matches.Where(m => m.AudioId == audio && m.Anchor.StartMs <= seconds * 1000 &&
                seconds * 1000 - m.Anchor.StartMs <= 60000)
            .MaxBy(m => m.Anchor.StartMs);
}
