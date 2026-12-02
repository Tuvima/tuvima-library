namespace MediaEngine.Application.PlayerConveniences;

/// <summary>An audio file found beside a video: <c>Movie.en.ac3</c> beside <c>Movie.mkv</c>.</summary>
/// <param name="FileName">The file's name only, never a path; it is also the track's key (<c>x:</c> and the name).</param>
/// <param name="Path">The full path, for the Engine's own use only.</param>
/// <param name="Language">The language the name says, or null.</param>
/// <param name="Role"><c>commentary</c> or <c>description</c> when the name says so, otherwise null.</param>
/// <param name="Codec">The sound format the extension means (<c>ac3</c>, <c>eac3</c>, <c>dts</c>...).</param>
public sealed record ExternalAudioFile(string FileName, string Path, string? Language, string? Role, string Codec);

/// <summary>
/// Finds audio files with the same name as a video (spec player-conveniences D7), the way external subtitles are found. Only files in the
/// video's own folder whose name starts with the video's name are offered; the originals are only ever read.
/// </summary>
public static class ExternalAudioFinder
{
    /// <summary>The most separate audio files offered for one video.</summary>
    public const int MaxFiles = 8;

    private static readonly IReadOnlyDictionary<string, string> Extensions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".ac3"] = "ac3",
        [".eac3"] = "eac3",
        [".ec3"] = "eac3",
        [".dts"] = "dts",
        [".thd"] = "truehd",
        [".aac"] = "aac",
        [".m4a"] = "aac",
        [".mka"] = "aac",
        [".flac"] = "flac",
        [".mp3"] = "mp3",
        [".opus"] = "opus",
        [".ogg"] = "vorbis",
        [".wav"] = "pcm",
    };

    public static bool IsAudioExtension(string extension) => Extensions.ContainsKey(extension);

    public static IReadOnlyList<ExternalAudioFile> Find(string? videoPath)
    {
        if (string.IsNullOrWhiteSpace(videoPath))
        {
            return [];
        }

        var directory = Path.GetDirectoryName(videoPath);
        var baseName = Path.GetFileNameWithoutExtension(videoPath);
        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(baseName) || !Directory.Exists(directory))
        {
            return [];
        }

        var found = new List<ExternalAudioFile>();
        foreach (var candidate in Directory.EnumerateFiles(directory).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            var extension = Path.GetExtension(candidate);
            if (!Extensions.TryGetValue(extension, out var codec))
            {
                continue;
            }

            var name = Path.GetFileNameWithoutExtension(candidate);
            var matches = string.Equals(name, baseName, StringComparison.OrdinalIgnoreCase)
                || name.StartsWith(baseName + ".", StringComparison.OrdinalIgnoreCase);
            if (!matches)
            {
                continue;
            }

            var (language, role) = ReadLabels(name.Length > baseName.Length ? name[(baseName.Length + 1)..] : string.Empty);
            found.Add(new ExternalAudioFile(Path.GetFileName(candidate), candidate, language, role, codec));
            if (found.Count == MaxFiles)
            {
                break;
            }
        }

        return found;
    }

    /// <summary>Reads <c>en</c>, <c>commentary.en</c> and the like from the part of a name after the video's name.</summary>
    internal static (string? Language, string? Role) ReadLabels(string remainder)
    {
        string? language = null;
        string? role = null;
        foreach (var part in remainder.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (TrackNaming.RoleOf(part) is { } named)
            {
                role = named;
            }
            else if (part.Equals("ad", StringComparison.OrdinalIgnoreCase))
            {
                role = "description";
            }
            else if (language is null && TrackNaming.KnownLanguageName(part) is { } known)
            {
                language = known;
            }
        }

        return (language, role);
    }
}
