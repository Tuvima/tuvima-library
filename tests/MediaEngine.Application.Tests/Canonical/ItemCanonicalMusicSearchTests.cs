using MediaEngine.Application.Canonical;
using MediaEngine.Domain;

namespace MediaEngine.Application.Tests;

/// <summary>
/// Bug F50: a Match search for music says whether it looks for a track or an album, so MusicBrainz and Apple each run the search that
/// fits (and a typed query still reaches MusicBrainz, which needs more than a bare title).
/// </summary>
public sealed class ItemCanonicalMusicSearchTests
{
    private static CanonicalTargetPolicy Policy(string group) =>
        new("Music", group == "album" ? "container" : "work", group,
            [MetadataFieldConstants.Artist, MetadataFieldConstants.Album], [], [], [], [], true, true, true);

    [Fact]
    public void ATypedTrackQuery_BecomesATitleSearchForTracks()
    {
        var fields = RetailSearchPlanner.BuildRetailSearchFields(Policy("track"), new Dictionary<string, string>(), "Karma Police");

        Assert.NotNull(fields);
        Assert.Equal("Karma Police", fields[MetadataFieldConstants.Title]);
        Assert.Equal("track", fields[RetailSearchPlanner.MusicSearchScopeKey]);
    }

    [Fact]
    public void ATypedAlbumQuery_BecomesAnAlbumSearch()
    {
        var fields = RetailSearchPlanner.BuildRetailSearchFields(Policy("album"), new Dictionary<string, string>(), "  Smile Empty Soul ");

        Assert.NotNull(fields);
        Assert.Equal("Smile Empty Soul", fields[MetadataFieldConstants.Album]);
        Assert.Equal("Smile Empty Soul", fields[MetadataFieldConstants.Title]);
        Assert.Equal("album", fields[RetailSearchPlanner.MusicSearchScopeKey]);
    }

    [Fact]
    public void AnAlbumSearchFromTheItemsOwnDetails_KeepsItsFieldsAndSaysItIsForAlbums()
    {
        var draft = new Dictionary<string, string>
        {
            [MetadataFieldConstants.Album] = "GNX",
            [MetadataFieldConstants.Artist] = "Kendrick Lamar",
            [MetadataFieldConstants.TrackNumber] = "12",
        };

        var fields = RetailSearchPlanner.BuildRetailSearchFields(Policy("album"), draft, null);

        Assert.NotNull(fields);
        Assert.Equal("GNX", fields[MetadataFieldConstants.Album]);
        Assert.Equal("Kendrick Lamar", fields[MetadataFieldConstants.Artist]);
        Assert.False(fields.ContainsKey(MetadataFieldConstants.TrackNumber));
        Assert.Equal("album", fields[RetailSearchPlanner.MusicSearchScopeKey]);
    }

    [Fact]
    public void AnotherKindOfSearch_IsLeftAsItWas()
    {
        var movies = new CanonicalTargetPolicy("Movies", "work", "movie",
            [MetadataFieldConstants.Title], [], [], [], [], true, true, true);

        Assert.Null(RetailSearchPlanner.BuildRetailSearchFields(movies, new Dictionary<string, string>(), "Dune"));
    }
}
