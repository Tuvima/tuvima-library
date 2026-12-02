using MediaEngine.Domain.Models;
using MediaEngine.Storage.Music;

namespace MediaEngine.Application.Music;

/// <summary>What a person typed into the station search. Every part is optional; an empty search lists the most listened-to stations.</summary>
public sealed record InternetRadioQuery(string? Name, string? Tag, string? Country, int? Limit);

/// <summary>The outside directory of free public radio stations (spec music-similar-songs-and-radio D8).</summary>
public interface IInternetRadioDirectory
{
    /// <summary>Searches the directory. Throws <see cref="InternetRadioUnavailableException"/> when no directory could be reached.</summary>
    Task<IReadOnlyList<InternetRadioStation>> SearchAsync(InternetRadioQuery query, CancellationToken ct);
}

/// <summary>The directory could not be reached or answered something that is not a station list.</summary>
public sealed class InternetRadioUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
