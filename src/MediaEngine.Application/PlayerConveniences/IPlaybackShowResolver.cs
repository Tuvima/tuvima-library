namespace MediaEngine.Application.PlayerConveniences;

/// <summary>Finds the show a file belongs to (the top Work above it; the film itself for a film), so the choices made for a show follow the person to every episode.</summary>
public interface IPlaybackShowResolver
{
    /// <summary>The show id of this file, or null for a file the Engine cannot place.</summary>
    Task<Guid?> ResolveShowIdAsync(Guid assetId, CancellationToken ct);
}
