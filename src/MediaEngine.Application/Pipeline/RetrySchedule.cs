namespace MediaEngine.Application.Pipeline;

/// <summary>
/// The one retry rule: how long to wait before the next try, by how many tries have failed so far. A moved file, a webhook delivery, a
/// plugin delivery and an unreachable lyrics source each own a schedule of this kind, so the way a wait is picked is written once and
/// each list keeps only its own numbers.
/// </summary>
public sealed class RetrySchedule
{
    private readonly TimeSpan[] _waits;

    /// <param name="waits">The wait after the first failed try, then after the second, and so on. At least one.</param>
    public RetrySchedule(params TimeSpan[] waits)
    {
        if (waits.Length == 0)
        {
            throw new ArgumentException("A retry schedule needs at least one wait.", nameof(waits));
        }

        _waits = [.. waits];
    }

    /// <summary>The longest wait on the schedule (the last one).</summary>
    public TimeSpan Longest => _waits[^1];

    /// <summary>
    /// The wait after the <paramref name="attempt"/>th try (1 is the first) failed, or <see langword="null"/> when the schedule is used up
    /// and it is time to give up.
    /// </summary>
    public TimeSpan? After(int attempt) => attempt >= 1 && attempt <= _waits.Length ? _waits[attempt - 1] : null;

    /// <summary>
    /// The wait after the <paramref name="attempt"/>th try (1 is the first) failed, for a list that never gives up on its own: a count
    /// below one waits as after the first, and once the schedule is used up its last wait repeats.
    /// </summary>
    public TimeSpan Repeating(int attempt) => _waits[Math.Clamp(attempt - 1, 0, _waits.Length - 1)];
}
