using MediaEngine.Domain.Models;
using MediaEngine.Storage.Music;

namespace MediaEngine.Application.Music;

/// <summary>How a station search or favourite change went.</summary>
public enum InternetRadioOutcome
{
    Ok,
    Disabled,
    Unavailable,
    Invalid,
}

public sealed record InternetRadioSearchResult(InternetRadioOutcome Outcome, IReadOnlyList<InternetRadioStation> Stations);

/// <summary>
/// The optional internet radio (spec music-similar-songs-and-radio D8). It is off until an administrator turns it on, because it contacts an
/// outside directory and the stations themselves. While it is off, nothing here contacts anything, and favourites cannot be read or changed.
/// </summary>
public sealed class InternetRadioService(InternetRadioRepository repository, IInternetRadioDirectory directory, TimeProvider clock)
{
    public const int MaxFieldLength = 500;

    public Task<bool> IsEnabledAsync(CancellationToken ct) => repository.IsEnabledAsync(ct);

    public Task SetEnabledAsync(bool enabled, CancellationToken ct) => repository.SetEnabledAsync(enabled, clock.GetUtcNow(), ct);

    public async Task<InternetRadioSearchResult> SearchAsync(InternetRadioQuery query, CancellationToken ct)
    {
        if (!await repository.IsEnabledAsync(ct).ConfigureAwait(false))
        {
            return new InternetRadioSearchResult(InternetRadioOutcome.Disabled, []);
        }

        try
        {
            return new InternetRadioSearchResult(InternetRadioOutcome.Ok, await directory.SearchAsync(query, ct).ConfigureAwait(false));
        }
        catch (InternetRadioUnavailableException)
        {
            return new InternetRadioSearchResult(InternetRadioOutcome.Unavailable, []);
        }
    }

    public async Task<InternetRadioSearchResult> ListFavouritesAsync(Guid profileId, CancellationToken ct) =>
        await repository.IsEnabledAsync(ct).ConfigureAwait(false)
            ? new InternetRadioSearchResult(InternetRadioOutcome.Ok, await repository.ListFavouritesAsync(profileId, ct).ConfigureAwait(false))
            : new InternetRadioSearchResult(InternetRadioOutcome.Disabled, []);

    public async Task<InternetRadioOutcome> AddFavouriteAsync(Guid profileId, InternetRadioStation station, CancellationToken ct)
    {
        if (!await repository.IsEnabledAsync(ct).ConfigureAwait(false))
        {
            return InternetRadioOutcome.Disabled;
        }

        var clean = Clean(station);
        if (clean is null)
        {
            return InternetRadioOutcome.Invalid;
        }

        await repository.AddFavouriteAsync(profileId, clean, clock.GetUtcNow(), ct).ConfigureAwait(false);
        return InternetRadioOutcome.Ok;
    }

    /// <summary>Removing a favourite works even while internet radio is off, so a person can always clear their list.</summary>
    public Task<bool> RemoveFavouriteAsync(Guid profileId, string stationUuid, CancellationToken ct) =>
        repository.RemoveFavouriteAsync(profileId, stationUuid, ct);

    /// <summary>A station the person sent, checked: a name, an id and a web stream address, with everything cut to a sensible length.</summary>
    internal static InternetRadioStation? Clean(InternetRadioStation station)
    {
        var stream = RadioBrowserDirectory.FirstWebUrl(station.StreamUrl);
        if (string.IsNullOrWhiteSpace(station.StationUuid) || string.IsNullOrWhiteSpace(station.Name) || stream is null
            || station.StationUuid.Length > 100)
        {
            return null;
        }

        return new InternetRadioStation(
            station.StationUuid.Trim(),
            Cut(station.Name)!,
            stream,
            RadioBrowserDirectory.FirstWebUrl(station.HomepageUrl),
            RadioBrowserDirectory.FirstWebUrl(station.FaviconUrl),
            Cut(station.Country),
            Cut(station.Tags),
            Cut(station.Codec),
            station.BitrateKbps is > 0 and <= 10000 ? station.BitrateKbps : null);
    }

    private static string? Cut(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length > MaxFieldLength ? trimmed[..MaxFieldLength] : trimmed;
    }
}
