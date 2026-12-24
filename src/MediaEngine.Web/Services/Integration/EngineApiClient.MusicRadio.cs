using System.Globalization;
using MediaEngine.Contracts.Music;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class EngineApiClient
{
    // The Engine answers a song's cover as its own address; the Dashboard shows it through its same-origin picture route.
    public async Task<SimilarSongsResponse?> GetSimilarSongsAsync(Guid workId, int? count = null, CancellationToken ct = default)
    {
        var answer = await GetAsync<SimilarSongsResponse>(
            "GET /music/songs/{id}/similar",
            $"/api/v1/music/songs/{workId:D}/similar",
            count is { } wanted ? new Dictionary<string, string?> { ["count"] = wanted.ToString(CultureInfo.InvariantCulture) } : null,
            logAsWarning: false,
            ct: ct);
        MakeCoversBrowserVisible(answer?.Items);
        return answer;
    }

    public Task<SimilarSongsResponse?> GetListeningTrialAsync(Guid workId, bool sound, CancellationToken ct = default) =>
        GetAsync<SimilarSongsResponse>("Music ranking comparison", $"/api/v1/music/songs/{workId:D}/similar",
            new Dictionary<string, string?> { ["count"] = "5", ["comparisonSound"] = sound ? "true" : "false" },
            logAsWarning: false, ct: ct);

    public async Task<RadioBatchResponse?> StartMusicRadioAsync(StartRadioRequest request, CancellationToken ct = default)
    {
        var answer = await PostAsync<StartRadioRequest, RadioBatchResponse>(
            "POST /music/radio", "/api/v1/music/radio", request, logAsWarning: false, ct: ct);
        MakeCoversBrowserVisible(answer?.Items);
        return answer;
    }

    public async Task<RadioBatchResponse?> GetNextMusicRadioSongsAsync(Guid sessionId, int? count = null, CancellationToken ct = default)
    {
        var answer = await PostAsync<object, RadioBatchResponse>(
            "POST /music/radio/{id}/next",
            count is { } wanted
                ? $"/api/v1/music/radio/{sessionId:D}/next?count={wanted.ToString(CultureInfo.InvariantCulture)}"
                : $"/api/v1/music/radio/{sessionId:D}/next",
            new { },
            logAsWarning: false,
            ct: ct);
        MakeCoversBrowserVisible(answer?.Items);
        return answer;
    }

    private void MakeCoversBrowserVisible(IEnumerable<MusicSongDto>? songs)
    {
        foreach (var song in songs ?? [])
        {
            if (!string.IsNullOrWhiteSpace(song.CoverUrl))
            {
                song.CoverUrl = AbsoluteUrl(song.CoverUrl);
            }
        }
    }

    public Task<bool> EndMusicRadioAsync(Guid sessionId, CancellationToken ct = default) =>
        DeleteAsync("DELETE /music/radio/{id}", $"/api/v1/music/radio/{sessionId:D}", logAsWarning: false, ct: ct);

    public Task<RadioSettingsDto?> GetMusicRadioSettingsAsync(CancellationToken ct = default) =>
        GetAsync<RadioSettingsDto>("GET /music/radio/settings", "/api/v1/music/radio/settings", logAsWarning: false, ct: ct);

    public Task<RadioSettingsDto?> SaveMusicRadioSettingsAsync(string variety, CancellationToken ct = default) =>
        PutAsync<SaveRadioSettingsRequest, RadioSettingsDto>(
            "PUT /music/radio/settings", "/api/v1/music/radio/settings", new SaveRadioSettingsRequest { Variety = variety }, logAsWarning: false, ct: ct);

    public Task<InternetRadioStatusDto?> GetInternetRadioStatusAsync(CancellationToken ct = default) =>
        GetAsync<InternetRadioStatusDto>("GET /internet-radio", "/api/v1/internet-radio", logAsWarning: false, ct: ct);

    public Task<InternetRadioStatusDto?> SetInternetRadioEnabledAsync(bool enabled, CancellationToken ct = default) =>
        PutAsync<SetInternetRadioEnabledRequest, InternetRadioStatusDto>(
            "PUT /internet-radio", "/api/v1/internet-radio", new SetInternetRadioEnabledRequest { Enabled = enabled }, logAsWarning: false, ct: ct);

    public Task<MusicAnalysisProgressDto?> GetMusicAnalysisProgressAsync(CancellationToken ct = default) =>
        GetAsync<MusicAnalysisProgressDto>("GET /music/analysis", "/api/v1/music/analysis", logAsWarning: false, ct: ct);

    public Task<bool> RebuildMusicAnalysisAsync(CancellationToken ct = default) =>
        PostAsync("POST /music/analysis/rebuild", "/api/v1/music/analysis/rebuild", new { }, logAsWarning: false, ct: ct);

    public Task<InternetRadioStationsResponse?> SearchInternetRadioStationsAsync(string name, CancellationToken ct = default) =>
        GetAsync<InternetRadioStationsResponse>(
            "GET /internet-radio/stations",
            "/api/v1/internet-radio/stations",
            new Dictionary<string, string?> { ["name"] = name },
            logAsWarning: false,
            ct: ct);

    public Task<InternetRadioStationsResponse?> GetInternetRadioFavouritesAsync(CancellationToken ct = default) =>
        GetAsync<InternetRadioStationsResponse>("GET /internet-radio/favourites", "/api/v1/internet-radio/favourites", logAsWarning: false, ct: ct);

    public Task<bool> AddInternetRadioFavouriteAsync(InternetRadioStationDto station, CancellationToken ct = default) =>
        PutAsync("PUT /internet-radio/favourites", "/api/v1/internet-radio/favourites", station, logAsWarning: false, ct: ct);

    public Task<bool> RemoveInternetRadioFavouriteAsync(string stationId, CancellationToken ct = default) =>
        DeleteAsync(
            "DELETE /internet-radio/favourites/{id}",
            $"/api/v1/internet-radio/favourites/{Uri.EscapeDataString(stationId)}",
            logAsWarning: false,
            ct: ct);
}
