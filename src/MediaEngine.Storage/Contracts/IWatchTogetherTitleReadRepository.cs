namespace MediaEngine.Storage.Contracts;

/// <summary>
/// Reads the name of the film or episode a file belongs to, for the one place that may put it in front of the outside (a Watch Together
/// announcement the administrator allowed titles for). It reads and decides nothing about who may see it.
/// </summary>
public interface IWatchTogetherTitleReadRepository
{
    /// <summary>
    /// The title as people say it: the film's name, or "Show: Episode" for an episode. Null when the file is unknown or the Library holds
    /// no name for it.
    /// </summary>
    Task<string?> GetTitleAsync(Guid assetId, CancellationToken ct = default);
}
