using MediaEngine.Contracts.Playback;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class EngineApiClient
{
    public Task<MobileVersionSettingsDto?> GetMobileVersionSettingsAsync(CancellationToken ct = default) =>
        GetAsync<MobileVersionSettingsDto>("GET /settings/mobile-versions", "/settings/mobile-versions", ct: ct);

    public Task<MobileVersionSettingsDto?> SaveMobileVersionSettingsAsync(MobileVersionSettingsDto settings, CancellationToken ct = default) =>
        PutAsync<MobileVersionSettingsDto, MobileVersionSettingsDto>("PUT /settings/mobile-versions", "/settings/mobile-versions", settings, ct: ct);

    public Task<MobileVersionStatusDto?> GetMobileVersionStatusAsync(CancellationToken ct = default) =>
        GetAsync<MobileVersionStatusDto>("GET /settings/mobile-versions/status", "/settings/mobile-versions/status", ct: ct);

    public Task<MobileVersionStatusDto?> PauseMobileVersionsAsync(MobileVersionPauseRequest request, CancellationToken ct = default) =>
        PostAsync<MobileVersionPauseRequest, MobileVersionStatusDto>(
            "POST /settings/mobile-versions/pause", "/settings/mobile-versions/pause", request, ct: ct);

    public Task<MobileVersionStatusDto?> ResumeMobileVersionsAsync(CancellationToken ct = default) =>
        PostAsync<object?, MobileVersionStatusDto>(
            "POST /settings/mobile-versions/resume", "/settings/mobile-versions/resume", null, ct: ct);

    public Task<MobileVersionStatusDto?> MeasureMobileVersionSpeedAsync(CancellationToken ct = default) =>
        PostAsync<object?, MobileVersionStatusDto>(
            "POST /settings/mobile-versions/measure", "/settings/mobile-versions/measure", null, ct: ct);

    public Task<MobileVersionStatusDto?> RunMobileVersionsNowAsync(CancellationToken ct = default) =>
        PostAsync<object?, MobileVersionStatusDto>(
            "POST /settings/mobile-versions/run-now", "/settings/mobile-versions/run-now", null, ct: ct);

    public Task<MobileVersionStatusDto?> KeepAllPlannedMobileVersionsAsync(CancellationToken ct = default) =>
        PostAsync<object?, MobileVersionStatusDto>(
            "POST /settings/mobile-versions/keep-all", "/settings/mobile-versions/keep-all", null, ct: ct);

    public Task<MobileVersionEstimateDto?> EstimateMobileVersionRuleAsync(MobileVersionEstimateRequest request, CancellationToken ct = default) =>
        PostAsync<MobileVersionEstimateRequest, MobileVersionEstimateDto>(
            "POST /settings/mobile-versions/estimate", "/settings/mobile-versions/estimate", request, ct: ct);

    public Task<FilmVersionsDto?> GetFilmVersionsAsync(Guid workId, CancellationToken ct = default) =>
        GetAsync<FilmVersionsDto>("GET /films/{id}/versions", $"/films/{workId:D}/versions", ct: ct);

    public Task<FilmVersionsDto?> MakeFilmVersionNowAsync(Guid workId, string? label, CancellationToken ct = default) =>
        PostAsync<MakeMobileVersionNowRequest, FilmVersionsDto>(
            "POST /films/{id}/versions/make-now", $"/films/{workId:D}/versions/make-now", new MakeMobileVersionNowRequest { Label = label }, ct: ct);

    public Task<FilmVersionsDto?> AddFilmVersionAsync(Guid workId, string label, CancellationToken ct = default) =>
        PostAsync<AddFilmVersionRequest, FilmVersionsDto>(
            "POST /films/{id}/versions/add-version", $"/films/{workId:D}/versions/add-version", new AddFilmVersionRequest { Label = label }, ct: ct);

    public Task<FilmVersionsDto?> RemoveFilmVersionAsync(Guid workId, string label, CancellationToken ct = default) =>
        PostAsync<RemoveFilmVersionRequest, FilmVersionsDto>(
            "POST /films/{id}/versions/remove", $"/films/{workId:D}/versions/remove", new RemoveFilmVersionRequest { Label = label }, ct: ct);

    public Task<FilmVersionsDto?> CancelFilmVersionAsync(Guid workId, string label, CancellationToken ct = default) =>
        PostAsync<CancelFilmVersionRequest, FilmVersionsDto>(
            "POST /films/{id}/versions/cancel", $"/films/{workId:D}/versions/cancel", new CancelFilmVersionRequest { Label = label }, ct: ct);

    public Task<FilmVersionsDto?> KeepFilmVersionForNowAsync(Guid workId, string label, CancellationToken ct = default) =>
        PostAsync<KeepFilmVersionForNowRequest, FilmVersionsDto>(
            "POST /films/{id}/versions/keep-for-now", $"/films/{workId:D}/versions/keep-for-now", new KeepFilmVersionForNowRequest { Label = label }, ct: ct);

    public Task<FilmVersionsDto?> KeepFilmVersionAsync(Guid workId, string label, bool keep, CancellationToken ct = default) =>
        PostAsync<KeepFilmVersionRequest, FilmVersionsDto>(
            "POST /films/{id}/versions/keep", $"/films/{workId:D}/versions/keep", new KeepFilmVersionRequest { Label = label, Keep = keep }, ct: ct);
}
