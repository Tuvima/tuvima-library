using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Services.Integration;

namespace MediaEngine.Web.Services.Playback;

/// <summary>A single, short-lived request to preview a passage in this circuit. Never persisted in the address.</summary>
public sealed class ReadingSyncTransfer
{
    private (Guid Profile, ReadingSyncMatchDto Match, double? Seconds, long At)? _pending;

    internal event Action<Guid, Guid>? Prepared;
    internal void NotifyPrepared(Guid profile, Guid audio) => Prepared?.Invoke(profile, audio);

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

    public static (Guid Audio, long Position)? Estimate(IEnumerable<ReadingSyncMatchDto> matches, int word) =>
        ReadingSyncHint.Estimate(matches, word);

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
