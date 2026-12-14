using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using MediaEngine.Domain;

namespace MediaEngine.Ingestion.Detection;

/// <summary>Which kind of title an NFO file is being read for.</summary>
public enum NfoTitleKind
{
    /// <summary>A film: <c>&lt;film file name&gt;.nfo</c>, else <c>movie.nfo</c> in a folder that holds one film.</summary>
    Film,

    /// <summary>A TV episode: <c>tvshow.nfo</c> in the show folder, plus <c>&lt;episode file name&gt;.nfo</c>.</summary>
    Episode,
}

/// <summary>What the NFO files beside a media file name. Identity and display order only.</summary>
public sealed record NfoHints(
    IReadOnlyDictionary<string, string> BridgeIds,
    int? Season,
    int? Episode,
    string? SourcePath,
    string? TvdbSeasonType = null,
    string? EpisodeGroupId = null)
{
    public static readonly NfoHints Empty = new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), null, null, null);

    public bool HasAnything => BridgeIds.Count > 0 || Season is not null || Episode is not null
        || TvdbSeasonType is not null || EpisodeGroupId is not null;
}

/// <summary>
/// Reads the IDs out of the small NFO files that Kodi, Jellyfin, Emby and Plex write beside films and shows
/// (spec "NFO IDs as match evidence"). Only the TMDB, TheTVDB and IMDb IDs, explicit show order and an episode's season and episode number are
/// taken; titles, descriptions and pictures are never used. Everything is local: an address in a file is parsed for the ID
/// and never opened. Files are size-capped and read with the same safe XML settings as <c>VideoSidecarReader</c>, and a file
/// that is not NFO metadata (many old NFO files are plain release notes) is skipped with a log line.
/// </summary>
public static partial class NfoHintReader
{
    /// <summary>The marker line Library writes into its own NFO files so it can tell them from another app's.</summary>
    public const string LibraryMarker = "Written by Library";

    private const long MaxBytes = 1024 * 1024;
    private const int MaxFolderLevelsForShow = 3;

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".ts", ".m2ts", ".mpg", ".mpeg", ".webm", ".flv", ".iso", ".vob", ".divx",
    };

    /// <summary>Finds and reads the NFO files for one media file. Never throws; returns <see cref="NfoHints.Empty"/> when nothing usable exists.</summary>
    public static NfoHints Read(string mediaPath, NfoTitleKind kind)
    {
        if (string.IsNullOrWhiteSpace(mediaPath))
        {
            return NfoHints.Empty;
        }

        try
        {
            return kind == NfoTitleKind.Film ? ReadFilm(mediaPath) : ReadEpisode(mediaPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            System.Diagnostics.Trace.TraceWarning($"Skipped NFO lookup for {mediaPath}: {ex.Message}");
            return NfoHints.Empty;
        }
    }

    /// <summary>True when the file exists and carries the marker Library writes into its own NFO files.</summary>
    public static bool IsWrittenByLibrary(string nfoPath)
    {
        var text = ReadText(nfoPath);
        return text is not null && text.Contains(LibraryMarker, StringComparison.Ordinal);
    }

    /// <summary>Parses the text of one NFO file. <paramref name="showLevel"/> marks a tvshow-level file.</summary>
    public static NfoHints Parse(string text, NfoTitleKind kind, bool showLevel = false, string? sourcePath = null)
    {
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int? season = null;
        int? episode = null;

        string? seasonType = null, group = null;
        var xmlText = ExtractXml(text, out var remainder);
        var parsedXml = false;
        if (xmlText is not null)
        {
            try
            {
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxBytes };
                using var reader = XmlReader.Create(new StringReader(xmlText), settings);
                var doc = new XmlDocument { XmlResolver = null };
                doc.Load(reader);
                var root = doc.DocumentElement;
                if (root is not null && IsMetadataRoot(root.Name))
                {
                    parsedXml = true;
                    ReadStructured(root, kind, showLevel, ids, out season, out episode);
                    if (kind == NfoTitleKind.Episode && showLevel && root.Name.Equals("tvshow", StringComparison.OrdinalIgnoreCase))
                    {
                        var type = root[MetadataFieldConstants.TvdbSeasonType]?.InnerText.Trim().ToLowerInvariant();
                        var groupId = root[MetadataFieldConstants.EpisodeGroupId]?.InnerText.Trim();
                        if (type is not null && TvOrderSelectors.TvdbTypes.Contains(type))
                        {
                            seasonType = type;
                        }

                        if (TvOrderSelectors.IsEpisodeGroupId(groupId))
                        {
                            group = groupId;
                        }
                    }
                }
            }
            catch (XmlException)
            {
                // Not well-formed XML: the address-only reading below may still apply.
            }
        }

        // The older form: a web address of the title's TMDB, TheTVDB or IMDb page (alone, or after the XML). The address is parsed, never opened.
        if (!parsedXml)
        {
            remainder = text;
        }

        ReadAddresses(remainder, kind, showLevel, ids, requireOnlyAddresses: !parsedXml);

        var hints = new NfoHints(ids, season, episode, sourcePath, seasonType, group);
        return hints.HasAnything ? hints : NfoHints.Empty;
    }

    private static NfoHints ReadFilm(string mediaPath)
    {
        var folder = Path.GetDirectoryName(mediaPath);
        if (folder is null)
        {
            return NfoHints.Empty;
        }

        var own = Path.Combine(folder, Path.GetFileNameWithoutExtension(mediaPath) + ".nfo");
        if (ReadFile(own, NfoTitleKind.Film, showLevel: false) is { HasAnything: true } found)
        {
            return found;
        }

        // movie.nfo describes "the film in this folder", so it only counts when the folder holds exactly one film.
        var shared = Path.Combine(folder, "movie.nfo");
        if (File.Exists(shared) && CountVideos(folder) <= 1)
        {
            return ReadFile(shared, NfoTitleKind.Film, showLevel: false);
        }

        return NfoHints.Empty;
    }

    private static NfoHints ReadEpisode(string mediaPath)
    {
        var folder = Path.GetDirectoryName(mediaPath);
        if (folder is null)
        {
            return NfoHints.Empty;
        }

        // The show file names the show, and applies to every episode under it (the show folder is the file's folder or up to three levels above).
        var showIds = NfoHints.Empty;
        var dir = folder;
        for (var level = 0; level <= MaxFolderLevelsForShow && !string.IsNullOrEmpty(dir); level++)
        {
            var show = Path.Combine(dir, "tvshow.nfo");
            if (File.Exists(show))
            {
                showIds = ReadFile(show, NfoTitleKind.Episode, showLevel: true);
                break;
            }

            dir = Path.GetDirectoryName(dir);
        }

        // An episode file's own IDs name the episode, not the show, so only its season and episode number are used (D1, D7).
        var episodeFile = Path.Combine(folder, Path.GetFileNameWithoutExtension(mediaPath) + ".nfo");
        var episodeHints = ReadFile(episodeFile, NfoTitleKind.Episode, showLevel: false);

        if (!showIds.HasAnything && !episodeHints.HasAnything)
        {
            return NfoHints.Empty;
        }

        return showIds with { Season = episodeHints.Season, Episode = episodeHints.Episode, SourcePath = showIds.SourcePath ?? episodeHints.SourcePath };
    }

    private static NfoHints ReadFile(string path, NfoTitleKind kind, bool showLevel)
    {
        var text = ReadText(path);
        if (text is null)
        {
            return NfoHints.Empty;
        }

        var hints = Parse(text, kind, showLevel, path);
        if (!hints.HasAnything)
        {
            System.Diagnostics.Trace.TraceInformation($"Skipped NFO file with no usable IDs: {path}");
            return NfoHints.Empty;
        }

        // For an episode file only the numbers count; the IDs in it belong to the episode.
        return kind == NfoTitleKind.Episode && !showLevel
            ? new NfoHints(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), hints.Season, hints.Episode, path)
            : hints;
    }

    private static string? ReadText(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is 0 or > MaxBytes || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static int CountVideos(string folder)
    {
        var count = 0;
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            if (VideoExtensions.Contains(Path.GetExtension(file)))
            {
                count++;
            }
        }

        return count;
    }

    private static bool IsMetadataRoot(string name) =>
        name.Equals("movie", StringComparison.OrdinalIgnoreCase)
        || name.Equals("tvshow", StringComparison.OrdinalIgnoreCase)
        || name.Equals("episodedetails", StringComparison.OrdinalIgnoreCase);

    // Kodi files may be the XML followed by an address; split them so the XML parses and the address is read separately.
    private static string? ExtractXml(string text, out string remainder)
    {
        remainder = string.Empty;
        var start = text.IndexOf('<');
        if (start < 0)
        {
            return null;
        }

        var trimmed = text.TrimStart('﻿', ' ', '\t', '\r', '\n');
        if (!trimmed.StartsWith('<'))
        {
            return null;
        }

        foreach (var close in new[] { "</movie>", "</tvshow>", "</episodedetails>" })
        {
            var end = trimmed.IndexOf(close, StringComparison.OrdinalIgnoreCase);
            if (end >= 0)
            {
                end += close.Length;
                remainder = trimmed[end..];
                return trimmed[..end];
            }
        }

        return trimmed;
    }

    private static void ReadStructured(XmlElement root, NfoTitleKind kind, bool showLevel, Dictionary<string, string> ids, out int? season, out int? episode)
    {
        season = null;
        episode = null;
        var isShow = root.Name.Equals("tvshow", StringComparison.OrdinalIgnoreCase);
        var isEpisode = root.Name.Equals("episodedetails", StringComparison.OrdinalIgnoreCase);

        // A show file's IDs name the show; a film file's name the film. An episode file's IDs name the episode, which are not matched on.
        if (!isEpisode)
        {
            foreach (var node in root.ChildNodes.OfType<XmlElement>())
            {
                var value = node.InnerText?.Trim();
                if (string.IsNullOrEmpty(value))
                {
                    continue;
                }

                switch (node.Name.ToLowerInvariant())
                {
                    case "uniqueid":
                        Add(ids, node.GetAttribute("type"), value, isShow);
                        break;
                    case "imdbid":
                    case "imdb":
                        Add(ids, "imdb", value, isShow);
                        break;
                    case "tmdbid":
                    case "tmdb":
                        Add(ids, "tmdb", value, isShow);
                        break;
                    case "tvdbid":
                    case "tvdb":
                        Add(ids, "tvdb", value, isShow);
                        break;
                    case "id":
                        // The oldest Kodi form: one bare <id>, an IMDb tt-number for a film and a TheTVDB number for a show.
                        if (ImdbValue(value) is not null)
                        {
                            Add(ids, "imdb", value, isShow);
                        }
                        else if (isShow)
                        {
                            Add(ids, "tvdb", value, isShow);
                        }

                        break;
                }
            }
        }
        else
        {
            season = WholeNumber(root.SelectSingleNode("season")?.InnerText);
            episode = WholeNumber(root.SelectSingleNode("episode")?.InnerText);
        }

        // A Film file must not feed a TheTVDB ID, a show file must not feed anything for a film: drop the kind that does not belong.
        if (kind == NfoTitleKind.Film)
        {
            ids.Remove(BridgeIdKeys.TvdbId);
        }
    }

    private static void Add(Dictionary<string, string> ids, string type, string value, bool isShow)
    {
        switch (type.Trim().ToLowerInvariant())
        {
            case "imdb":
                if (ImdbValue(value) is { } imdb)
                {
                    ids.TryAdd(BridgeIdKeys.ImdbId, imdb);
                }

                break;
            case "tmdb":
            case "themoviedb":
                if (DigitsValue(value) is { } tmdb)
                {
                    ids.TryAdd(BridgeIdKeys.TmdbId, tmdb);
                }

                break;
            case "tvdb":
            case "thetvdb":
                if (DigitsValue(value) is { } tvdb)
                {
                    ids.TryAdd(BridgeIdKeys.TvdbId, tvdb);
                }

                break;
        }
    }

    private static void ReadAddresses(string text, NfoTitleKind kind, bool showLevel, Dictionary<string, string> ids, bool requireOnlyAddresses)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var matches = new List<Match>();
        var leftover = text;
        foreach (var pattern in new[] { ImdbAddress(), TmdbAddress(), TvdbAddress() })
        {
            foreach (Match match in pattern.Matches(text))
            {
                matches.Add(match);
                leftover = leftover.Replace(match.Value, " ", StringComparison.Ordinal);
            }
        }

        if (matches.Count == 0)
        {
            return;
        }

        // A scene release note can mention an IMDb page among pages of text. Only a file that is nothing but addresses counts.
        if (requireOnlyAddresses && !string.IsNullOrWhiteSpace(leftover))
        {
            return;
        }

        foreach (var match in matches)
        {
            var site = match.Groups["site"].Value;
            var value = match.Groups["id"].Value;
            if (site == "imdb")
            {
                ids.TryAdd(BridgeIdKeys.ImdbId, value.ToLowerInvariant());
            }
            else if (site == "themoviedb")
            {
                ids.TryAdd(BridgeIdKeys.TmdbId, value);
            }
            else if (site == "thetvdb" && kind != NfoTitleKind.Film)
            {
                ids.TryAdd(BridgeIdKeys.TvdbId, value);
            }
        }
    }

    private static string? ImdbValue(string value)
    {
        var trimmed = value.Trim().ToLowerInvariant();
        return ImdbPattern().IsMatch(trimmed) ? trimmed : null;
    }

    private static string? DigitsValue(string value)
    {
        var trimmed = value.Trim();
        return DigitsPattern().IsMatch(trimmed) && trimmed.Length <= 12 ? trimmed.TrimStart('0') is { Length: > 0 } t ? t : null : null;
    }

    private static int? WholeNumber(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= 0 ? value : null;

    [GeneratedRegex(@"^tt\d{5,10}$", RegexOptions.CultureInvariant)]
    private static partial Regex ImdbPattern();

    [GeneratedRegex(@"^\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex DigitsPattern();

    [GeneratedRegex(@"https?://(?:www\.)?(?<site>imdb)\.com/title/(?<id>tt\d{5,10})/?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ImdbAddress();

    [GeneratedRegex(@"https?://(?:www\.)?(?<site>themoviedb)\.org/(?:movie|tv)/(?<id>\d+)[\w\-%/]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TmdbAddressRaw();

    [GeneratedRegex(@"https?://(?:www\.)?(?<site>thetvdb)\.com/\?[^\s]*?\bid=(?<id>\d+)[\w&=%\-]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TvdbAddressRaw();

    private static Regex TmdbAddress() => TmdbAddressRaw();

    private static Regex TvdbAddress() => TvdbAddressRaw();
}
