namespace MediaEngine.Domain.Constants;

/// <summary>
/// Available highlight colours for the EPUB reader.
/// Values are CSS hex colour codes stored directly in the database.
/// </summary>
public static class HighlightColor
{
    public const string Yellow = "#EAB308";
    public const string Blue = "#60A5FA";
    public const string Green = "#34D399";
    public const string Pink = "#F472B6";
    public const string Purple = "#A78BFA";

    // Additional Readest colors are valid in Notebook, outside the native reader picker.
    public const string Red = "#ff0000";
    public const string Orange = "#ff8800";
    public const string Cyan = "#00bcd4";
    public const string Olive = "#808000";
    public const string Gray = "#9e9e9e";

    /// <summary>Native reader highlight colours.</summary>
    public static readonly string[] All = [Yellow, Blue, Green, Pink, Purple];
}
