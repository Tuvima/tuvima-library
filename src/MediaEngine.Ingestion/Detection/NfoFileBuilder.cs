using System.Globalization;
using System.Security;
using System.Text;

namespace MediaEngine.Ingestion.Detection;

/// <summary>What Library writes into one NFO file (spec "Write NFO files" D3). No pictures, cast, watch state, ratings or personal data.</summary>
public sealed record NfoFileContent(
    NfoFileShape Shape,
    string? Title,
    int? Year,
    string? Description,
    int? Season,
    int? Episode,
    string? TmdbId,
    string? TvdbId,
    string? ImdbId);

public enum NfoFileShape
{
    Movie,
    TvShow,
    Episode,
}

/// <summary>Builds the text of an NFO file in the layout Kodi, Jellyfin and Emby read, with the marker that says Library wrote it.</summary>
public static class NfoFileBuilder
{
    public static string Build(NfoFileContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var root = content.Shape switch
        {
            NfoFileShape.Movie => "movie",
            NfoFileShape.TvShow => "tvshow",
            _ => "episodedetails",
        };

        var text = new StringBuilder();
        text.Append("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>\n");
        text.Append("<!-- ").Append(NfoHintReader.LibraryMarker).Append(" -->\n");
        text.Append('<').Append(root).Append(">\n");
        Line(text, "title", content.Title);
        if (content.Year is { } year)
        {
            Line(text, "year", year.ToString(CultureInfo.InvariantCulture));
        }

        Line(text, "plot", content.Description);
        if (content.Shape == NfoFileShape.Episode)
        {
            if (content.Season is { } season)
            {
                Line(text, "season", season.ToString(CultureInfo.InvariantCulture));
            }

            if (content.Episode is { } episode)
            {
                Line(text, "episode", episode.ToString(CultureInfo.InvariantCulture));
            }
        }

        UniqueId(text, "tmdb", content.TmdbId, isDefault: content.Shape == NfoFileShape.Movie);
        UniqueId(text, "tvdb", content.TvdbId, isDefault: content.Shape != NfoFileShape.Movie);
        UniqueId(text, "imdb", content.ImdbId, isDefault: false);
        text.Append("</").Append(root).Append(">\n");
        return text.ToString();
    }

    private static void Line(StringBuilder text, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            text.Append("  <").Append(name).Append('>').Append(SecurityElement.Escape(StripControl(value.Trim()))).Append("</").Append(name).Append(">\n");
        }
    }

    private static void UniqueId(StringBuilder text, string type, string? value, bool isDefault)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            text.Append("  <uniqueid type=\"").Append(type).Append('"').Append(isDefault ? " default=\"true\"" : string.Empty).Append('>')
                .Append(SecurityElement.Escape(StripControl(value.Trim()))).Append("</uniqueid>\n");
        }
    }

    // Characters XML cannot hold (stray control codes in a scraped description) would make the whole file unreadable.
    private static string StripControl(string value) =>
        new(value.Where(c => c is '\t' or '\n' or '\r' || (c >= ' ' && c != '￾' && c != '￿' && !char.IsSurrogate(c))).ToArray());
}
