using MediaEngine.Contracts.LiveTv;
using MediaEngine.Web.Services.Integration;

namespace MediaEngine.Web.Services.LiveTv;

/// <summary>
/// What the Recordings page and the Schedule tab show (spec live-tv-and-dvr section 4): the numbers and the plain disk warning, then
/// Recording now, Upcoming, anything that needs a look, the Recorded shows grouped by show, and the series rules. Every change goes to the
/// Engine and the lists are read again, so the page never shows a guess.
/// </summary>
public sealed class LiveTvRecordingsState(IEngineApiClient api)
{
    private const int ListSize = 100;

    public LiveTvRecordingSummaryDto? Summary { get; private set; }

    public IReadOnlyList<LiveTvRecordingDto> RecordingNow { get; private set; } = [];

    public IReadOnlyList<LiveTvRecordingDto> Upcoming { get; private set; } = [];

    /// <summary>Conflicts, recordings that ended early, failed or were missed: the ones to look at.</summary>
    public IReadOnlyList<LiveTvRecordingDto> NeedsAttention { get; private set; } = [];

    public IReadOnlyList<LiveTvRecordedShowDto> Shows { get; private set; } = [];

    public IReadOnlyList<LiveTvRecordingRuleDto> Rules { get; private set; } = [];

    public bool Loaded { get; private set; }

    public bool Failed { get; private set; }

    public string? Message { get; private set; }

    public bool CanRecord => Summary?.CanRecord == true;

    public event Action? Changed;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        var summary = api.GetLiveTvRecordingSummaryAsync(ct);
        var now = api.GetLiveTvRecordingsAsync("now", null, false, ListSize, 0, ct);
        var upcoming = api.GetLiveTvRecordingsAsync("upcoming", null, false, ListSize, 0, ct);
        var problems = api.GetLiveTvRecordingsAsync("problems", null, false, ListSize, 0, ct);
        var shows = api.GetLiveTvRecordedShowsAsync(ct);
        var rules = api.GetLiveTvRecordingRulesAsync(ct);
        await Task.WhenAll(summary, now, upcoming, problems, shows, rules);

        Failed = !summary.Result.IsOk;
        Message = Failed ? summary.Result.Message : null;
        Summary = summary.Result.Value;
        RecordingNow = now.Result.Value?.Items ?? [];
        Upcoming = upcoming.Result.Value?.Items ?? [];
        NeedsAttention = problems.Result.Value?.Items ?? [];
        Shows = shows.Result.Value?.Items ?? [];
        Rules = rules.Result.Value?.Items ?? [];
        Loaded = true;
        Changed?.Invoke();
    }

    /// <summary>The recorded episodes of one show, newest first.</summary>
    public async Task<IReadOnlyList<LiveTvRecordingDto>> EpisodesAsync(string showKey, CancellationToken ct = default)
    {
        var outcome = await api.GetLiveTvRecordingsAsync("recorded", showKey, false, ListSize, 0, ct);
        return outcome.Value?.Items ?? [];
    }

    /// <summary>Cancels a booked recording, stops one that is running (what was recorded is kept) or clears a finished row.</summary>
    public Task<LiveTvOutcome<bool>> RemoveAsync(Guid recordingId, CancellationToken ct = default) =>
        ThenReloadAsync(api.RemoveLiveTvRecordingAsync(recordingId, ct), ct);

    public Task<LiveTvOutcome<bool>> DeleteRuleAsync(Guid ruleId, CancellationToken ct = default) =>
        ThenReloadAsync(api.DeleteLiveTvRecordingRuleAsync(ruleId, ct), ct);

    public async Task<LiveTvOutcome<LiveTvRecordingRuleDto>> UpdateRuleAsync(Guid ruleId, UpdateLiveTvRecordingRuleRequest change, CancellationToken ct = default)
    {
        var outcome = await api.UpdateLiveTvRecordingRuleAsync(ruleId, change, ct);
        if (outcome.IsOk)
        {
            await LoadAsync(ct);
        }

        return outcome;
    }

    private async Task<LiveTvOutcome<bool>> ThenReloadAsync(Task<LiveTvOutcome<bool>> change, CancellationToken ct)
    {
        var outcome = await change;
        if (outcome.IsOk)
        {
            await LoadAsync(ct);
        }

        return outcome;
    }
}
