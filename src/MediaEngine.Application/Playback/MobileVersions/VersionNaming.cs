namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>A version file recognised by name: the film it belongs to and which version it is.</summary>
public sealed record ParsedVersionName(string BaseName, VersionLabel Label);

/// <summary>
/// The names of the copies that live beside a film (spec D15, the Plex and Jellyfin version pattern):
/// <c>Title (Year) - Mobile.mp4</c> and <c>Title (Year) - High.mp4</c>. The labels are fixed words.
/// </summary>
public static class VersionNaming
{
    public const string Extension = ".mp4";

    private const string Separator = " - ";

    /// <summary>The file name of a version, for a film's base name like <c>Dune (2021)</c> (no extension).</summary>
    public static string Name(string baseTitleYear, VersionLabel label)
    {
        if (string.IsNullOrWhiteSpace(baseTitleYear))
        {
            throw new ArgumentException("A version needs the film's base name.", nameof(baseTitleYear));
        }
        return baseTitleYear.Trim() + Separator + LabelText(label) + Extension;
    }

    /// <summary>
    /// Recognises a version file by its name (a bare name or a path), so the scanner never imports it as a second film.
    /// Returns null for anything else, including a name with nothing before the label.
    /// </summary>
    public static ParsedVersionName? TryParseVersion(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var name = fileName.Trim();
        var lastSeparator = name.LastIndexOfAny(['/', '\\']);
        if (lastSeparator >= 0)
        {
            name = name[(lastSeparator + 1)..];
        }
        if (!name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        name = name[..^Extension.Length];

        foreach (var label in Enum.GetValues<VersionLabel>())
        {
            var suffix = Separator + LabelText(label);
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                var baseName = name[..^suffix.Length].Trim();
                return baseName.Length == 0 ? null : new ParsedVersionName(baseName, label);
            }
        }
        return null;
    }

    public static string LabelText(VersionLabel label) => label switch
    {
        VersionLabel.Mobile => "Mobile",
        VersionLabel.High => "High",
        _ => throw new ArgumentOutOfRangeException(nameof(label)),
    };
}
