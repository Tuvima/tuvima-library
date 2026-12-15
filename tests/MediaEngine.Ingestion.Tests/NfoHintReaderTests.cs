using MediaEngine.Domain;
using MediaEngine.Ingestion.Detection;

namespace MediaEngine.Ingestion.Tests;

/// <summary>Reading IDs from NFO files with real temp files: no network.</summary>
public sealed class NfoHintReaderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima-nfo-{Guid.NewGuid():N}");

    public NfoHintReaderTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Read_FilmWithStructuredIds_ReturnsTmdbAndImdb()
    {
        var film = Touch("Film (1999)/Film.mkv", "x");
        Touch("Film (1999)/Film.nfo", "<movie><title>Ignored</title><uniqueid type=\"tmdb\" default=\"true\">603</uniqueid><uniqueid type=\"imdb\">tt0133093</uniqueid></movie>");

        var hints = NfoHintReader.Read(film, NfoTitleKind.Film);

        Assert.Equal("603", hints.BridgeIds[BridgeIdKeys.TmdbId]);
        Assert.Equal("tt0133093", hints.BridgeIds[BridgeIdKeys.ImdbId]);
    }

    [Fact]
    public void Read_FilmWithAddressOnlyFile_ReadsIdFromAddress()
    {
        var film = Touch("A/Film.mkv", "x");
        Touch("A/movie.nfo", "https://www.themoviedb.org/movie/603-the-matrix\n");

        Assert.Equal("603", NfoHintReader.Read(film, NfoTitleKind.Film).BridgeIds[BridgeIdKeys.TmdbId]);
    }

    [Fact]
    public void Read_FilmWithXmlThenAddress_ReadsBoth()
    {
        var film = Touch("A/Film.mkv", "x");
        Touch("A/Film.nfo", "<movie><title>T</title></movie>\nhttps://www.imdb.com/title/tt0133093/");

        Assert.Equal("tt0133093", NfoHintReader.Read(film, NfoTitleKind.Film).BridgeIds[BridgeIdKeys.ImdbId]);
    }

    [Fact]
    public void Read_MovieNfoInFolderWithTwoFilms_IsIgnored()
    {
        var film = Touch("Shared/One.mkv", "x");
        Touch("Shared/Two.mkv", "x");
        Touch("Shared/movie.nfo", "<movie><uniqueid type=\"tmdb\">1</uniqueid></movie>");

        Assert.False(NfoHintReader.Read(film, NfoTitleKind.Film).HasAnything);
    }

    [Fact]
    public void Read_ReleaseNoteNfo_IsIgnored()
    {
        var film = Touch("A/Film.mkv", "x");
        Touch("A/Film.nfo", "##### RELEASE #####\nGreat rip. More at https://www.imdb.com/title/tt0133093/ enjoy\n");

        Assert.False(NfoHintReader.Read(film, NfoTitleKind.Film).HasAnything);
    }

    [Fact]
    public void Read_OversizedFile_IsIgnored()
    {
        var film = Touch("A/Film.mkv", "x");
        Touch("A/Film.nfo", "<movie><uniqueid type=\"tmdb\">1</uniqueid><!--" + new string('a', 1_100_000) + "--></movie>");

        Assert.False(NfoHintReader.Read(film, NfoTitleKind.Film).HasAnything);
    }

    [Theory]
    [InlineData("tvdb_season_type", "DVD", "dvd")]
    [InlineData("episode_group_id", "a12bc", "a12bc")]
    public void Read_ShowOrderIsSeededAlongsideEpisodeNumbers(string key, string value, string expected)
    {
        var file = Touch("Show/Season 1/episode.mkv", "x");
        Touch("Show/tvshow.nfo", $"<tvshow><{key}>{value}</{key}></tvshow>");
        Touch("Show/Season 1/episode.nfo", "<episodedetails><season>1</season><episode>3</episode></episodedetails>");
        var hints = NfoHintReader.Read(file, NfoTitleKind.Episode);
        Assert.Empty(hints.BridgeIds);
        var claims = NfoClaimSeeder.Apply([], hints).Claims;
        Assert.Contains(claims, claim => claim.Key == key && claim.Value == expected);
        Assert.Contains(claims, claim => claim.Key == MetadataFieldConstants.EpisodeNumber && claim.Value == "3");
    }

    [Fact]
    public void Parse_OrderSelectorsCannotInjectPathsOrOverrideAtEpisodeLevel()
    {
        var hints = NfoHintReader.Parse("<tvshow><tvdb_season_type>unknown</tvdb_season_type><episode_group_id>../x</episode_group_id></tvshow>",
            NfoTitleKind.Episode, showLevel: true);
        Assert.False(hints.HasAnything);
        Assert.False(NfoHintReader.Parse("<episodedetails><tvdb_season_type>dvd</tvdb_season_type></episodedetails>",
            NfoTitleKind.Episode).HasAnything);
    }

    [Fact]
    public void Read_EpisodeUsesShowFileIdsAndEpisodeFileNumbers()
    {
        var episode = Touch("Show/Season 1/Show - s01e02.mkv", "x");
        Touch("Show/tvshow.nfo", "<tvshow><uniqueid type=\"tvdb\">81189</uniqueid></tvshow>");
        Touch("Show/Season 1/Show - s01e02.nfo", "<episodedetails><season>1</season><episode>2</episode><uniqueid type=\"tvdb\">999</uniqueid></episodedetails>");

        var hints = NfoHintReader.Read(episode, NfoTitleKind.Episode);

        Assert.Equal("81189", hints.BridgeIds[BridgeIdKeys.TvdbId]);
        Assert.Equal(1, hints.Season);
        Assert.Equal(2, hints.Episode);
    }

    [Fact]
    public void Read_FilmFileNamingTvdb_DropsTheTvdbId()
    {
        var film = Touch("A/Film.mkv", "x");
        Touch("A/Film.nfo", "<movie><uniqueid type=\"tvdb\">5</uniqueid><uniqueid type=\"tmdb\">6</uniqueid></movie>");

        var ids = NfoHintReader.Read(film, NfoTitleKind.Film).BridgeIds;

        Assert.DoesNotContain(BridgeIdKeys.TvdbId, ids.Keys);
        Assert.Equal("6", ids[BridgeIdKeys.TmdbId]);
    }

    [Fact]
    public void IsWrittenByLibrary_FileWithMarker_IsTrue()
    {
        var path = Touch("A/x.nfo", "<movie><!-- " + NfoHintReader.LibraryMarker + " --></movie>");
        Assert.True(NfoHintReader.IsWrittenByLibrary(path));
        Assert.False(NfoHintReader.IsWrittenByLibrary(Touch("A/y.nfo", "<movie/>")));
    }

    private string Touch(string relative, string content)
    {
        var path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }
}

public sealed class NfoFileBuilderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima-nfob-{Guid.NewGuid():N}");

    public NfoFileBuilderTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Build_Movie_IsReadBackByTheReaderWithTheSameIds()
    {
        var film = Path.Combine(_root, "Film.mkv");
        File.WriteAllText(film, "x");
        var text = NfoFileBuilder.Build(new NfoFileContent(NfoFileShape.Movie, "Fish & <Chips>", 1999, "Plot", null, null, "603", null, "tt0133093"));
        File.WriteAllText(Path.Combine(_root, "Film.nfo"), text);

        var hints = NfoHintReader.Read(film, NfoTitleKind.Film);

        Assert.Equal("603", hints.BridgeIds[BridgeIdKeys.TmdbId]);
        Assert.Equal("tt0133093", hints.BridgeIds[BridgeIdKeys.ImdbId]);
        Assert.Contains(NfoHintReader.LibraryMarker, text);
        Assert.Contains("Fish &amp; &lt;Chips&gt;", text);
        Assert.DoesNotContain("<thumb", text);
    }

    [Fact]
    public void Build_TvShowAndEpisode_ReadBackShowIdAndNumbers()
    {
        var episode = Path.Combine(_root, "Show", "Season 1", "S01E02.mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(episode)!);
        File.WriteAllText(episode, "x");
        File.WriteAllText(Path.Combine(_root, "Show", "tvshow.nfo"), NfoFileBuilder.Build(new NfoFileContent(NfoFileShape.TvShow, "Show", 2010, null, null, null, null, "81189", null)));
        File.WriteAllText(Path.ChangeExtension(episode, ".nfo"), NfoFileBuilder.Build(new NfoFileContent(NfoFileShape.Episode, "Ep", null, null, 1, 2, null, null, null)));

        var hints = NfoHintReader.Read(episode, NfoTitleKind.Episode);

        Assert.Equal("81189", hints.BridgeIds[BridgeIdKeys.TvdbId]);
        Assert.Equal(1, hints.Season);
        Assert.Equal(2, hints.Episode);
    }
}
