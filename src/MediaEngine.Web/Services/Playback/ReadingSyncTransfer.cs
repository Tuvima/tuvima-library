using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Services.Integration;

namespace MediaEngine.Web.Services.Playback;

/// <summary>A single, short-lived request to preview a passage in this circuit. Never persisted in the address.</summary>
public sealed class ReadingSyncTransfer
{
    private (Guid Profile, Guid Target, VersionComparison Match, long At)? _adaptation;

    public void OfferAdaptation(Guid profile, Guid target, VersionComparison match)
    {
        _pending = null;
        _adaptation = (profile, target, match, Environment.TickCount64);
    }

    public VersionComparison? TakeAdaptation(Guid? profile, Guid target)
    {
        var pending = _adaptation;
        _adaptation = null;
        return pending is { } p && profile == p.Profile && target == p.Target &&
            Environment.TickCount64 - p.At < 60000 ? p.Match : null;
    }

    private (Guid Profile, ReadingSyncMatchDto Match, double? Seconds, long At)? _pending;

    internal event Action<Guid, Guid>? Prepared;
    internal void NotifyPrepared(Guid profile, Guid audio) => Prepared?.Invoke(profile, audio);

    public void Offer(Guid profile, ReadingSyncMatchDto match, double? seconds = null)
    {
        _adaptation = null;
        _pending = (profile, match, seconds, Environment.TickCount64);
    }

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

        if (p.Seconds is double position && position * 1000 - p.Match.Anchor.StartMs is >= 0 and <= 60000)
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

    // WindowStart rounds down to four seconds and backs up two more.
    // Aim eight seconds before the projected playhead to retain sentence context.
    internal static long PredictionPosition(long currentMs, double durationSeconds, double rate, int leadMs)
    {
        if (!double.IsFinite(durationSeconds) || durationSeconds <= 0 || !double.IsFinite(rate) || rate <= 0)
        {
            return currentMs;
        }
        var advance = Math.Clamp(leadMs * rate - 8000, 0, 30000);
        var remaining = Math.Max(0, durationSeconds * 1000 - currentMs - 8000);
        return currentMs + (long)Math.Min(advance, remaining);
    }

    // A closing credit or a publisher preview may have no corresponding text.
    // One bounded look behind the two overlapping checks can recover the final dialogue.
    public static IEnumerable<long> ListeningChecks(long position, double durationSeconds)
    {
        if (position < 0)
        {
            yield break;
        }
        yield return position;
        if (position >= 8000)
        {
            yield return position - 8000;
        }
        if (position >= 48000 && durationSeconds * 1000 - position is >= 0 and <= 120000)
        {
            yield return position - 48000;
        }
    }

    // Never skip ahead of the listener or send them back more than a minute.
    public static ReadingSyncMatchDto? Near(IEnumerable<ReadingSyncMatchDto> matches, Guid audio, double seconds)
    {
        var at = seconds * 1000;
        var recent = matches.Where(m => m.AudioId == audio && at - m.Anchor.StartMs is >= 0 and <= 60000).ToArray();
        var current = recent.Where(m => at < m.Anchor.EndMs)
            .OrderByDescending(m => m.Anchor.IsSentence)
            .ThenByDescending(m => m.Anchor.StartMs).FirstOrDefault();
        if (current != null)
        {
            return current;
        }

        // An expired sentence alone never offers a handoff. If we already
        // have a nearby passage, prefer its last verified sentence.
        var passage = recent.Where(m => !m.Anchor.IsSentence).MaxBy(m => m.Anchor.StartMs);
        if (passage == null)
        {
            return null;
        }
        return recent.Where(m => m.BookId == passage.BookId && m.Anchor.IsSentence &&
                m.Anchor.StartMs >= passage.Anchor.StartMs && m.Anchor.EndMs <= passage.Anchor.EndMs &&
                m.Anchor.FirstWord >= passage.Anchor.FirstWord && m.Anchor.LastWord <= passage.Anchor.LastWord &&
                m.Anchor.SpineIndex == passage.Anchor.SpineIndex)
            .MaxBy(m => m.Anchor.StartMs) ?? passage;
    }
}
