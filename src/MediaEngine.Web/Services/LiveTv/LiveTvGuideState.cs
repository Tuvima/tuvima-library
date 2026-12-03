using MediaEngine.Contracts.LiveTv;
using MediaEngine.Web.Services.Integration;

namespace MediaEngine.Web.Services.LiveTv;

/// <summary>One channel of the guide with every program the window asked about, in time order.</summary>
public sealed record LiveTvGuideRow(LiveTvChannelDto Channel, IReadOnlyList<LiveTvProgramDto> Programs);

/// <summary>
/// The guide's window (spec live-tv-and-dvr section 4): which half hour it opens at, the channel search and the page of channels in view. The
/// Engine answers "what is on and what is next" at one moment, so a window of several half hours asks at a few moments and joins the programs it
/// gets back. The same rows serve the desktop grid and the phone's list with now and next.
/// </summary>
public sealed class LiveTvGuideState(IEngineApiClient api, TimeProvider clock)
{
    /// <summary>Channels per page; "Show more channels" asks for the next page.</summary>
    public const int PageSize = 40;

    /// <summary>The half-hour slots the grid shows across.</summary>
    public const int Slots = 4;

    // Moments inside a window the Engine is asked about; together with each answer's "next" they cover every slot of a two-hour window.
    private static readonly int[] AskMinutes = [0, 55, 110];

    private readonly List<LiveTvGuideRow> _rows = [];
    private CancellationTokenSource? _loading;

    public IReadOnlyList<LiveTvGuideRow> Rows => _rows;

    public int Total { get; private set; }

    public DateTimeOffset WindowStart { get; private set; }

    public string? Search { get; private set; }

    public bool Loading { get; private set; }

    /// <summary>True when the Engine could not be asked.</summary>
    public bool Failed { get; private set; }

    public string? Message { get; private set; }

    public bool CanShowMore => _rows.Count < Total;

    public DateTimeOffset Now => clock.GetUtcNow();

    /// <summary>True when the window opens at the half hour that holds the present moment.</summary>
    public bool IsAtNow => WindowStart == LiveTvGuideLayout.RoundDownToSlot(Now);

    public event Action? Changed;

    /// <summary>Opens the guide at a moment (now when none), optionally narrowed by a search.</summary>
    public Task LoadAsync(DateTimeOffset? at = null, string? search = null) =>
        ReloadAsync(LiveTvGuideLayout.RoundDownToSlot(at ?? Now), string.IsNullOrWhiteSpace(search) ? null : search.Trim());

    /// <summary>Moves the window by a number of half-hour slots (negative goes back).</summary>
    public Task StepAsync(int slots) => ReloadAsync(WindowStart.AddMinutes(slots * LiveTvGuideLayout.SlotMinutes), Search);

    /// <summary>Back to the half hour that holds now.</summary>
    public Task JumpToNowAsync() => ReloadAsync(LiveTvGuideLayout.RoundDownToSlot(Now), Search);

    public async Task ShowMoreAsync()
    {
        if (Loading || !CanShowMore)
        {
            return;
        }

        var token = BeginLoading();
        var page = await AskAsync(WindowStart, Search, _rows.Count, token);
        if (page is null || token.IsCancellationRequested)
        {
            return;
        }

        _rows.AddRange(page.Rows);
        Total = page.Total;
        Finish(failed: false, null);
    }

    private async Task ReloadAsync(DateTimeOffset windowStart, string? search)
    {
        var token = BeginLoading();
        WindowStart = windowStart;
        Search = search;
        var page = await AskAsync(windowStart, search, 0, token);
        if (token.IsCancellationRequested)
        {
            return;
        }

        if (page is null)
        {
            _rows.Clear();
            Total = 0;
            Finish(failed: true, Message);
            return;
        }

        _rows.Clear();
        _rows.AddRange(page.Rows);
        Total = page.Total;
        Finish(failed: false, null);
    }

    private CancellationToken BeginLoading()
    {
        _loading?.Cancel();
        _loading = new CancellationTokenSource();
        Loading = true;
        Changed?.Invoke();
        return _loading.Token;
    }

    private void Finish(bool failed, string? message)
    {
        Loading = false;
        Failed = failed;
        Message = message;
        Changed?.Invoke();
    }

    private sealed record Page(IReadOnlyList<LiveTvGuideRow> Rows, int Total);

    private async Task<Page?> AskAsync(DateTimeOffset windowStart, string? search, int offset, CancellationToken ct)
    {
        var answers = await Task.WhenAll(AskMinutes.Select(minutes =>
            api.GetLiveTvNowNextAsync(null, search, windowStart.AddMinutes(minutes), PageSize, offset, ct)));
        if (ct.IsCancellationRequested)
        {
            return null;
        }

        if (answers[0].IsOk is false || answers[0].Value is null)
        {
            Message = answers[0].Message;
            return null;
        }

        // The first answer names the channels of the page; the later ones add the programs that start after it.
        var rows = new List<LiveTvGuideRow>();
        foreach (var item in answers[0].Value!.Items)
        {
            var programs = new Dictionary<DateTimeOffset, LiveTvProgramDto>();
            foreach (var answer in answers.Where(candidate => candidate.IsOk && candidate.Value is not null))
            {
                foreach (var entry in answer.Value!.Items.Where(entry => entry.Channel.Id == item.Channel.Id))
                {
                    foreach (var program in new[] { entry.Now, entry.Next }.OfType<LiveTvProgramDto>())
                    {
                        programs.TryAdd(program.StartsAt, program);
                    }
                }
            }

            rows.Add(new LiveTvGuideRow(item.Channel, [.. programs.Values.OrderBy(program => program.StartsAt)]));
        }

        return new Page(rows, answers[0].Value!.Total);
    }
}
