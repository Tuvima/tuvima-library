using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;

namespace MediaEngine.Domain.Contracts;

/// <summary>Imports only tracks found beside or inside a file. Never calls an online service.</summary>
public interface ILocalTextTrackImporter
{
    Task RescanAsync(MediaAsset asset, CancellationToken ct);
    Task ImportAsync(MediaAsset asset, MediaType mediaType, CancellationToken ct);
}
