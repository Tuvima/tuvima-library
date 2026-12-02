namespace MediaEngine.Api.Services.Reading;

/// <summary>Which reader opens a file, from its extension. Shared by the reading actions and the services behind them, so neither needs the other's connection point.</summary>
internal static class ReaderFormats
{
    internal static string ReaderFormatOf(string? filePath)
    {
        if (IsComic(filePath))
        {
            return "comic";
        }

        return Path.GetExtension(filePath ?? string.Empty).ToLowerInvariant() switch
        {
            ".epub" => "epub",
            ".pdf" => "pdf",
            _ => "unsupported",
        };
    }

    internal static bool IsComic(string? filePath) =>
        !string.IsNullOrEmpty(filePath) && Path.IsPathRooted(filePath)
        && Path.GetExtension(filePath).ToLowerInvariant() is ".cbz" or ".cbr" or ".cb7";
}
