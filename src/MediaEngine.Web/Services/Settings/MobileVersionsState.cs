using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Services.Integration;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Web.Services.Settings;

/// <summary>
/// What Settings &gt; Playback &gt; Mobile versions, the Tools status row and the first-run setup row share (spec mobile-versions-of-films D19, WP5, WP12):
/// the saved settings, the Engine's status, and the actions on them. Setup and Settings read and write the same Engine value, so whatever is chosen in
/// setup is exactly the Settings value. Each action reads the Engine's current settings, changes one thing and saves, so a change made elsewhere is kept.
/// </summary>
public sealed class MobileVersionsState(IEngineApiClient api, ILogger<MobileVersionsState> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public MobileVersionSettingsDto? Settings { get; private set; }

    public MobileVersionStatusDto? Status { get; private set; }

    /// <summary>True until the first load has finished.</summary>
    public bool Loading { get; private set; } = true;

    /// <summary>True when the Engine could not be reached or refused the settings read (a person who is not an administrator, for example).</summary>
    public bool Unavailable { get; private set; }

    /// <summary>A plain line about the last action that did not work; cleared by the next action.</summary>
    public string? Error { get; private set; }

    public event Action? Changed;

    public MobileVersionHoursGrid Hours => MobileVersionHoursGrid.FromDto(Settings?.ActiveHours);

    /// <summary>True when the row for Mobile versions has anything to say: a Managed film library exists.</summary>
    public bool HasManagedFilmLibrary => MobileVersionWords.HasManagedFilmLibrary(Status);

    public async Task LoadAsync(CancellationToken ct = default)
    {
        Loading = true;
        Error = null;
        RaiseChanged();
        try
        {
            var settings = await api.GetMobileVersionSettingsAsync(ct);
            var status = await api.GetMobileVersionStatusAsync(ct);
            Settings = settings ?? Settings;
            Status = status ?? Status;
            Unavailable = settings is null && Settings is null;
        }
        finally
        {
            Loading = false;
            RaiseChanged();
        }
    }

    /// <summary>Reads the status again (the page polls this while work is going on).</summary>
    public async Task RefreshStatusAsync(CancellationToken ct = default)
    {
        var status = await api.GetMobileVersionStatusAsync(ct);
        if (status is not null)
        {
            Status = status;
            RaiseChanged();
        }
    }

    public Task<bool> SetEnabledAsync(bool enabled) => ChangeAsync(settings => settings.Enabled = enabled);

    public Task<bool> SetAlsoWhenIdleAsync(bool value) => ChangeAsync(settings => settings.AlsoWhenIdle = value);

    public Task<bool> SaveHoursAsync(MobileVersionHoursGrid grid) => ChangeAsync(settings => settings.ActiveHours = grid.ToDto());

    public Task<bool> SetSlotShareAsync(double share) =>
        ChangeAsync(settings => settings.BackgroundSlotShare = Math.Clamp(share, 0.05, 1.0));

    public Task<bool> SaveHighAsync(MobileVersionHighRulesDto high) => ChangeAsync(settings => settings.High = high);

    public Task<bool> SaveCleanupAsync(MobileVersionCleanupSettingsDto cleanup) => ChangeAsync(settings => settings.Cleanup = cleanup);

    /// <summary>"Pause all": for some hours, or until resumed when <paramref name="hours"/> is null.</summary>
    public async Task<bool> PauseAsync(int? hours)
    {
        Error = null;
        var status = await api.PauseMobileVersionsAsync(new MobileVersionPauseRequest { Hours = hours, UntilResumed = hours is null });
        return Took(status, "Pausing did not work. Try again.");
    }

    public async Task<bool> ResumeAsync()
    {
        Error = null;
        var status = await api.ResumeMobileVersionsAsync();
        return Took(status, "Resuming did not work. Try again.");
    }

    /// <summary>Asks the Engine to time this computer; it runs in the background, so the status shows "Checking this computer" until it is done.</summary>
    public async Task<bool> MeasureAsync()
    {
        Error = null;
        var status = await api.MeasureMobileVersionSpeedAsync();
        return Took(status, "Measuring did not start. Try again.");
    }

    /// <summary>"Run now": starts the waiting automatic work outside the active hours; the Engine ends it by itself when the queue is empty or a pause is set.</summary>
    public async Task<bool> RunNowAsync()
    {
        Error = null;
        var status = await api.RunMobileVersionsNowAsync();
        return Took(status, "Starting now did not work. Try again.");
    }

    /// <summary>The warning's Keep for one planned removal: the version counts as used today, so it waits out the unused days again.</summary>
    public async Task<bool> KeepPlannedAsync(MobileVersionPlannedRemovalDto removal)
    {
        Error = null;
        var film = await api.KeepFilmVersionForNowAsync(removal.WorkId, removal.Label);
        if (film is null)
        {
            return Fail("That version could not be kept. Try again.");
        }

        await RefreshStatusAsync();
        return true;
    }

    /// <summary>"Keep all": the Engine counts every planned removal as used today.</summary>
    public async Task<bool> KeepAllPlannedAsync()
    {
        Error = null;
        var status = await api.KeepAllPlannedMobileVersionsAsync();
        return Took(status, "Some versions could not be kept. Try again.");
    }

    private async Task<bool> ChangeAsync(Action<MobileVersionSettingsDto> change)
    {
        await _gate.WaitAsync();
        try
        {
            Error = null;
            var fresh = await api.GetMobileVersionSettingsAsync();
            if (fresh is null)
            {
                logger.LogWarning("Mobile versions settings were not saved: the current settings could not be read.");
                return Fail("Mobile versions could not be changed. Try again.");
            }

            change(fresh);
            var saved = await api.SaveMobileVersionSettingsAsync(fresh);
            if (saved is null)
            {
                logger.LogWarning("Mobile versions settings could not be saved: the Engine did not accept the update.");
                return Fail("Mobile versions could not be changed. Try again.");
            }

            Settings = saved;
            Unavailable = false;
            var status = await api.GetMobileVersionStatusAsync();
            Status = status ?? Status;
            RaiseChanged();
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool Took(MobileVersionStatusDto? status, string failure)
    {
        if (status is null)
        {
            return Fail(failure);
        }

        Status = status;
        RaiseChanged();
        return true;
    }

    private bool Fail(string message)
    {
        Error = message;
        RaiseChanged();
        return false;
    }

    private void RaiseChanged() => Changed?.Invoke();
}
