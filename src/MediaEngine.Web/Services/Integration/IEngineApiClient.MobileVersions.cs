using MediaEngine.Contracts.Playback;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    /// <summary>GET /settings/mobile-versions - the Mobile versions settings (administrators). Null when the Engine could not be reached or refused.</summary>
    Task<MobileVersionSettingsDto?> GetMobileVersionSettingsAsync(CancellationToken ct = default);

    /// <summary>PUT /settings/mobile-versions - saves the settings and returns what the Engine holds now; null when it refused or could not be reached. A pause is changed only by pause and resume.</summary>
    Task<MobileVersionSettingsDto?> SaveMobileVersionSettingsAsync(MobileVersionSettingsDto settings, CancellationToken ct = default);

    /// <summary>GET /settings/mobile-versions/status - state, counts, estimate, storage, measured speed, libraries and the clean-up warning (administrators).</summary>
    Task<MobileVersionStatusDto?> GetMobileVersionStatusAsync(CancellationToken ct = default);

    /// <summary>POST /settings/mobile-versions/pause - pauses all conversions for some hours, or until resumed.</summary>
    Task<MobileVersionStatusDto?> PauseMobileVersionsAsync(MobileVersionPauseRequest request, CancellationToken ct = default);

    /// <summary>POST /settings/mobile-versions/resume - ends a pause.</summary>
    Task<MobileVersionStatusDto?> ResumeMobileVersionsAsync(CancellationToken ct = default);

    /// <summary>POST /settings/mobile-versions/measure - asks for the conversion speed of this computer to be measured (runs in the background).</summary>
    Task<MobileVersionStatusDto?> MeasureMobileVersionSpeedAsync(CancellationToken ct = default);

    /// <summary>POST /settings/mobile-versions/run-now - starts the waiting automatic work now, outside the active hours, until a pause or the work is done.</summary>
    Task<MobileVersionStatusDto?> RunMobileVersionsNowAsync(CancellationToken ct = default);

    /// <summary>POST /settings/mobile-versions/keep-all - keeps every extra version clean-up planned to remove, as if each had been used today.</summary>
    Task<MobileVersionStatusDto?> KeepAllPlannedMobileVersionsAsync(CancellationToken ct = default);

    /// <summary>POST /settings/mobile-versions/estimate - what a High rule would make before it is saved.</summary>
    Task<MobileVersionEstimateDto?> EstimateMobileVersionRuleAsync(MobileVersionEstimateRequest request, CancellationToken ct = default);

    /// <summary>GET /films/{workId}/versions - a film's Mobile and High versions. Null when the film was not found or the Engine could not be reached.</summary>
    Task<FilmVersionsDto?> GetFilmVersionsAsync(Guid workId, CancellationToken ct = default);

    /// <summary>POST /films/{workId}/versions/make-now - puts a version at the front of the queue (Mobile when the label is left out).</summary>
    Task<FilmVersionsDto?> MakeFilmVersionNowAsync(Guid workId, string? label, CancellationToken ct = default);

    /// <summary>POST /films/{workId}/versions/add-version - adds an extra version (High), made on demand.</summary>
    Task<FilmVersionsDto?> AddFilmVersionAsync(Guid workId, string label, CancellationToken ct = default);

    /// <summary>POST /films/{workId}/versions/remove - removes one version; rules do not make it again.</summary>
    Task<FilmVersionsDto?> RemoveFilmVersionAsync(Guid workId, string label, CancellationToken ct = default);

    /// <summary>POST /films/{workId}/versions/cancel - stops the copy being made (or takes it off the queue); it is not made again until a person asks.</summary>
    Task<FilmVersionsDto?> CancelFilmVersionAsync(Guid workId, string label, CancellationToken ct = default);

    /// <summary>POST /films/{workId}/versions/keep-for-now - the clean-up warning's Keep: the version counts as used today.</summary>
    Task<FilmVersionsDto?> KeepFilmVersionForNowAsync(Guid workId, string label, CancellationToken ct = default);

    /// <summary>POST /films/{workId}/versions/keep - keeps one version for good (or stops keeping it).</summary>
    Task<FilmVersionsDto?> KeepFilmVersionAsync(Guid workId, string label, bool keep, CancellationToken ct = default);
}
