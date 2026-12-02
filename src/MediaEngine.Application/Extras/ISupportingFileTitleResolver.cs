namespace MediaEngine.Application.Extras;

/// <summary>Finds the folders a root title keeps its supporting files in.</summary>
public interface ISupportingFileTitleResolver
{
    /// <summary>The title folders of this title, or an empty list when it has none a library reads.</summary>
    Task<IReadOnlyList<string>> ResolveItemFoldersAsync(Guid titleId, CancellationToken ct = default);
}
