using MediaEngine.Contracts.Music;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    /// <summary>GET /api/v1/music/songs/{id}/similar - up to <paramref name="count"/> songs from this Library that fit the song, each with why. Null when the song is not found or the Engine could not be reached.</summary>
    Task<SimilarSongsResponse?> GetSimilarSongsAsync(Guid workId, int? count = null, CancellationToken ct = default);

    Task<SimilarSongsResponse?> GetListeningTrialAsync(Guid workId, bool sound, CancellationToken ct = default) =>
        Task.FromResult<SimilarSongsResponse?>(null);

    /// <summary>POST /api/v1/music/radio - starts a radio from a song, album, artist, playlist, genre or mood and returns the first songs. Null when there is nothing to start from.</summary>
    Task<RadioBatchResponse?> StartMusicRadioAsync(StartRadioRequest request, CancellationToken ct = default);

    /// <summary>POST /api/v1/music/radio/{id}/next - the next songs of a running radio. Null when the radio has ended.</summary>
    Task<RadioBatchResponse?> GetNextMusicRadioSongsAsync(Guid sessionId, int? count = null, CancellationToken ct = default);

    /// <summary>DELETE /api/v1/music/radio/{id} - ends a running radio.</summary>
    Task<bool> EndMusicRadioAsync(Guid sessionId, CancellationToken ct = default);

    /// <summary>GET /api/v1/music/radio/settings - the active profile's Familiar, Mixed or Adventurous choice.</summary>
    Task<RadioSettingsDto?> GetMusicRadioSettingsAsync(CancellationToken ct = default);

    /// <summary>PUT /api/v1/music/radio/settings - saves the choice.</summary>
    Task<RadioSettingsDto?> SaveMusicRadioSettingsAsync(string variety, CancellationToken ct = default);

    /// <summary>GET /api/v1/internet-radio - whether the optional internet radio directory is on (off until an administrator turns it on).</summary>
    Task<InternetRadioStatusDto?> GetInternetRadioStatusAsync(CancellationToken ct = default);

    /// <summary>PUT /api/v1/internet-radio - an administrator turns internet radio on or off for the whole Library.</summary>
    Task<InternetRadioStatusDto?> SetInternetRadioEnabledAsync(bool enabled, CancellationToken ct = default);

    /// <summary>GET /api/v1/music/analysis - how many of the songs this person may see are analysed ("Analysing your music: 4,210 of 12,800").</summary>
    Task<MusicAnalysisProgressDto?> GetMusicAnalysisProgressAsync(CancellationToken ct = default);

    /// <summary>POST /api/v1/music/analysis/rebuild - an administrator makes the Engine forget every song fingerprint so they are all made again.</summary>
    Task<bool> RebuildMusicAnalysisAsync(CancellationToken ct = default);

    /// <summary>GET /api/v1/internet-radio/stations - searches the open Radio Browser directory by name. Null when internet radio is off or the directory could not be reached.</summary>
    Task<InternetRadioStationsResponse?> SearchInternetRadioStationsAsync(string name, CancellationToken ct = default);

    /// <summary>GET /api/v1/internet-radio/favourites - this profile's favourite stations, newest first. Null when internet radio is off.</summary>
    Task<InternetRadioStationsResponse?> GetInternetRadioFavouritesAsync(CancellationToken ct = default);

    /// <summary>PUT /api/v1/internet-radio/favourites - adds a station to this profile's favourites.</summary>
    Task<bool> AddInternetRadioFavouriteAsync(InternetRadioStationDto station, CancellationToken ct = default);

    /// <summary>DELETE /api/v1/internet-radio/favourites/{id} - removes a station from this profile's favourites.</summary>
    Task<bool> RemoveInternetRadioFavouriteAsync(string stationId, CancellationToken ct = default);
}
