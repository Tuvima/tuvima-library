namespace MediaEngine.Web.Services.Playback;

public sealed record TimeRemaining(double TitleSeconds, double? ChapterSeconds)
{
    public static TimeRemaining? Timed(double at, double duration, double rate, double? end)
    {
        if (!double.IsFinite(rate) || rate <= 0 || !double.IsFinite(at) || at < 0 ||
            !double.IsFinite(duration) || duration <= at)
        {
            return null;
        }

        var seconds = (duration - at) / rate;
        if (seconds is <= 0 or > 31536000)
        {
            return null;
        }

        return new(seconds, end > at && end <= duration ? (end - at) / rate : null);
    }
}

/// <summary>Transient pace for a single person reading one asset. No profile history is required.</summary>
internal sealed class ReadingPace
{
    private readonly Queue<(double Pace, double Seconds)> _samples = new();
    private (Guid Profile, Guid Asset, double Fraction, long Tick)? _previous;
    private TimeRemaining? _estimate;

    internal TimeRemaining? For(Guid? profile, Guid asset) =>
        _previous is { } prev && profile == prev.Profile && asset == prev.Asset ? _estimate : null;

    internal void Observe(Guid? profile, Guid asset, double fraction, double? sectionShare, long tick, double maxStep = .025)
    {
        _estimate = null;
        var previous = _previous;
        _previous = null;
        if (profile is not Guid owner || owner == Guid.Empty || asset == Guid.Empty || fraction is not (>= 0 and < 1))
        {
            _samples.Clear();
            return;
        }
        _previous = (owner, asset, fraction, tick);
        if (previous is not { } last || last.Profile != owner || last.Asset != asset)
        {
            _samples.Clear();
            return;
        }

        var elapsed = (tick - last.Tick) / 1000d;
        var step = fraction - last.Fraction;
        if (elapsed is < 4 or > 180 || step <= 0 || step > maxStep)
        {
            // Ignore idle time, repeated locations, skipping and rewinds.
            return;
        }
        var pace = elapsed / step;
        if (pace is < 60 or > 31536000)
        {
            return;
        }

        _samples.Enqueue((pace, elapsed));
        while (_samples.Count > 12)
        {
            _samples.Dequeue();
        }

        if (_samples.Count < 4)
        {
            return;
        }

        var median = _samples.Select(sample => sample.Pace).Order().ElementAt(_samples.Count / 2);
        var steady = _samples.Where(sample => sample.Pace >= .6 * median && sample.Pace <= 1.6 * median).ToArray();
        if (steady.Length < 4 || steady.Length * 3 < _samples.Count * 2 || steady.Sum(x => x.Seconds) < 60)
        {
            return;
        }

        var title = (1 - fraction) * median;
        _estimate = new(title, sectionShare is > 0 and <= 1 ? title * sectionShare : null);
    }
}
