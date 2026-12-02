namespace MediaEngine.Application.SmallExtras;

/// <summary>The folders a title keeps its files in. A seam so the Engine's own folder lookup stays in the Api project and the tune search can be tested alone.</summary>
public interface IThemeFolderSource
{
    Task<IReadOnlyList<string>> ResolveFoldersAsync(Guid titleId, CancellationToken ct);
}

/// <summary>
/// Finds the theme tune of a title (spec small-extras D3): a file such as <c>theme.mp3</c> sitting directly in the folder the title lives
/// in. The names and extensions come from <c>config/small-extras.json</c>. Nothing is downloaded and nothing is looked for anywhere else.
/// </summary>
public sealed class ThemeMusicService(IThemeFolderSource titles, SmallExtrasConfigurationProvider configuration)
{
    /// <summary>The theme file of this title, or null when there is none. Only the title's own folders are read, never their subfolders.</summary>
    public async Task<string?> FindThemeFileAsync(Guid titleId, CancellationToken ct)
    {
        foreach (var folder in await titles.ResolveFoldersAsync(titleId, ct).ConfigureAwait(false))
        {
            if (FindInFolder(folder, configuration.Current.ThemeMusic) is { } file)
            {
                return file;
            }
        }

        return null;
    }

    /// <summary>The theme file directly in <paramref name="folder"/>: the first configured name wins, then the first configured extension.</summary>
    internal static string? FindInFolder(string folder, MediaEngine.Domain.Configuration.ThemeMusicConfiguration settings)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return null;
        }

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(folder).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable folder simply has no theme tune; the title still opens.
            return null;
        }

        var extensions = settings.Extensions.Select(e => e.StartsWith('.') ? e : "." + e).ToList();
        foreach (var name in settings.FileNames)
        {
            foreach (var extension in extensions)
            {
                var match = files.FirstOrDefault(file =>
                    string.Equals(Path.GetFileName(file), name + extension, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                {
                    return match;
                }
            }
        }

        return null;
    }
}
