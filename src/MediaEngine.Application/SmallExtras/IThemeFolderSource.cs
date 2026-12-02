namespace MediaEngine.Application.SmallExtras;

/// <summary>The folders a title keeps its files in. A seam so the Engine's own folder lookup stays in the Api project and the tune search can be tested alone.</summary>
public interface IThemeFolderSource
{
    Task<IReadOnlyList<string>> ResolveFoldersAsync(Guid titleId, CancellationToken ct);
}
