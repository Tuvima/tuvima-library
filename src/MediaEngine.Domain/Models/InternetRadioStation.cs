namespace MediaEngine.Domain.Models;

/// <summary>One internet radio station as the directory described it.</summary>
public sealed record InternetRadioStation(
    string StationUuid,
    string Name,
    string StreamUrl,
    string? HomepageUrl,
    string? FaviconUrl,
    string? Country,
    string? Tags,
    string? Codec,
    int? BitrateKbps);
