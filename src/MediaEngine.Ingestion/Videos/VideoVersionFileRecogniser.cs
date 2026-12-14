using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace MediaEngine.Ingestion.Videos;

/// <summary>
/// A copy of a film made for phones and tablets that sits beside the film: <c>Dune (2021) - Mobile.mp4</c> next to <c>Dune (2021).mkv</c>.
/// </summary>
/// <param name="Path">The full path of the copy.</param>
/// <param name="BaseFilePath">The full path of the film file it is a version of.</param>
/// <param name="Label">The fixed label of the version: <c>Mobile</c> or <c>High</c>.</param>
public sealed record VideoVersionFile(string Path, string BaseFilePath, string Label);

/// <summary>
/// Recognises the version copies of a film (mobile versions spec D15): a video named <c>Title (Year) - Mobile</c> or
/// <c>Title (Year) - High</c> (the two labels are fixed words, any letter case, any video extension) that has the film's own video file
/// with the same name, without the label, in the same folder. Such a file is a version of that film, never a film of its own, so the
/// scan and the watcher leave it out of identification. A file whose real title merely ends in " - Mobile", with no such film beside it,
/// is an ordinary film and is not recognised. Recognising never writes anything.
/// </summary>
public static partial class VideoVersionFileRecogniser
{
    /// <summary>The fixed version labels, in the order they are made (Mobile first).</summary>
    public static IReadOnlyList<string> Labels { get; } = ["Mobile", "High"];

    [GeneratedRegex(@"^(?<base>.*\S) - (?<label>Mobile|High)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex VersionName();

    /// <summary>
    /// True when <paramref name="path"/> is a version copy of a film whose own video file sits in the same folder. The copy itself need
    /// not exist (a deleted copy is still recognised by its name), but the film's file must.
    /// </summary>
    public static bool TryRecognise(string path, [NotNullWhen(true)] out VideoVersionFile? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(path) || !VideoFolderLayout.IsVideoFile(path))
        {
            return false;
        }

        var stem = Path.GetFileNameWithoutExtension(path);
        Match match;
        try
        {
            match = VersionName().Match(stem);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }

        if (!match.Success)
        {
            return false;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (string.IsNullOrEmpty(directory))
        {
            return false;
        }

        var baseStem = match.Groups["base"].Value;
        var baseFile = FindFilm(directory, baseStem, Path.GetFullPath(path));
        if (baseFile is null)
        {
            return false;
        }

        var label = Labels.First(candidate => candidate.Equals(match.Groups["label"].Value, StringComparison.OrdinalIgnoreCase));
        version = new VideoVersionFile(Path.GetFullPath(path), baseFile, label);
        return true;
    }

    private static string? FindFilm(string directory, string baseStem, string versionPath)
    {
        try
        {
            foreach (var sibling in Directory.EnumerateFiles(directory))
            {
                if (string.Equals(sibling, versionPath, StringComparison.OrdinalIgnoreCase) || !VideoFolderLayout.IsVideoFile(sibling))
                {
                    continue;
                }

                if (string.Equals(Path.GetFileNameWithoutExtension(sibling), baseStem, StringComparison.OrdinalIgnoreCase))
                {
                    return Path.GetFullPath(sibling);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be read has no film we can see, so the file is treated as an ordinary file and the
            // normal pipeline (and its own error handling) decides; recognising must never hide a file because of a read error.
            System.Diagnostics.Trace.TraceWarning($"Version copy check skipped for {directory}: {exception.Message}");
        }

        return null;
    }
}
