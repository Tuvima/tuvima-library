namespace MediaEngine.Domain.Services;

/// <summary>Groups songs by artist so a song with several credited artists is listed under every one of them (spec music-similar-songs-and-radio D6).</summary>
public static class CreditedArtistGrouping
{
    /// <summary>
    /// One group per credited artist (main and featured, the name compared without regard to case), each holding every item that credits them.
    /// An item credited to nobody is left out. The groups keep the order artists are first met.
    /// </summary>
    public static IReadOnlyList<IGrouping<string, T>> GroupByArtist<T>(IEnumerable<T> items, Func<T, string?> artistText) =>
        [.. items
            .SelectMany(item => ArtistCreditParser.Names(ArtistCreditParser.Parse(artistText(item))).Select(name => (Name: name, Item: item)))
            .GroupBy(pair => pair.Name, pair => pair.Item, StringComparer.OrdinalIgnoreCase)];
}
