using Dapper;
using MediaEngine.Api.Services.Details;
using MediaEngine.Api.Services.Details.Internals;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Application.ReadServices;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Services;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// A Videos series (a course or saved channel folder) opens as a show page even when nothing online knows it:
/// no cover, no cast, no description, no year, and with or without sections.
/// </summary>
public sealed class VideoSeriesDetailTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_video_series_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly DetailComposerService _composer;

    public VideoSeriesDetailTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        var collections = new CollectionRepository(_database);
        var browse = new CollectionBrowseReadService(collections, _database, NullLogger<CollectionBrowseReadService>.Instance);
        var catalog = new CollectionCatalogReadService(
            collections,
            new SeriesManifestRepository(_database),
            new PersonRepository(_database),
            new ArtworkPaletteService(),
            new CollectionMediaLookupReadService(_database),
            _database,
            NullLogger<CollectionCatalogReadService>.Instance);
        _composer = new DetailComposerService(
            _database,
            new LibraryItemRepository(_database),
            new PersonRepository(_database),
            new EntityAssetRepository(_database),
            new CanonicalValueArrayRepository(_database),
            new SeriesManifestRepository(_database),
            new PersonCreditReadService(
                new CanonicalValueArrayRepository(_database),
                new PersonRepository(_database),
                _database),
            collectionBrowse: browse,
            collectionCatalog: catalog,
            profiles: new ProfileRepository(_database));
    }

    [Fact]
    public async Task ACourseWithSectionsAndNoOnlineDetailsOpensAsAShowPage()
    {
        var series = SeedSeries(sections: true);

        var page = await ComposeAsync(series);

        Assert.NotNull(page);
        Assert.Equal(DetailEntityType.TvShow, page!.EntityType);
        Assert.Equal(series.ToString("D"), page.Id);
    }

    [Fact]
    public async Task ACoursePage_NamesEachSectionByItsFolder_InTheEditorsOrder_NeverByTheCollectionTitle()
    {
        // Issue 998: every row of the dropdown repeated the collection's name because videos carry a section number, not a name.
        // The folders are named and ordered as the editor lists them: real order (not alphabetical), each with its own videos.
        var series = SeedSeries(sections: true, sectionTitles: ["Week 2", "Basics"]);

        var page = await ComposeAsync(series);

        var groups = page!.SequencePlacement!.Groups;
        Assert.Equal(["Week 2", "Basics"], groups.Select(group => group.Title));
        Assert.Equal([3, 3], groups.Select(group => group.ItemCount));
        Assert.Equal(2, groups.Select(group => group.Key).Distinct().Count());
        Assert.DoesNotContain(groups, group => group.Title == page.Title);
    }

    [Fact]
    public async Task ACourseWithSectionsAndALooseVideo_ListsTheLooseVideoAfterTheSectionsAsVideos()
    {
        var series = SeedSeries(sections: true, sectionTitles: ["Week 1", "Week 2"]);
        InsertLesson(series, 1, 9, numbersOnWork: true);

        var page = await ComposeAsync(series);

        Assert.Equal(["Week 1", "Week 2", "Videos"], page!.SequencePlacement!.Groups.Select(group => group.Title));
    }

    [Fact]
    public async Task ACourseWithLessonsDirectlyInItAndNoOnlineDetailsOpensAsAShowPage()
    {
        var series = SeedSeries(sections: false);

        var page = await ComposeAsync(series);

        Assert.NotNull(page);
        Assert.Equal(DetailEntityType.TvShow, page!.EntityType);
    }

    [Fact]
    public async Task ACourseWhoseLessonNumbersAreOnlyOnTheirFilesOpensAsAShowPage()
    {
        // A Videos lesson takes its number from its file name, so the number is stored on the file and the lesson itself has none.
        var series = SeedSeries(sections: false, numbersOnWork: false);

        var page = await ComposeAsync(series);

        Assert.NotNull(page);
        Assert.Equal(DetailEntityType.TvShow, page!.EntityType);
    }

    [Fact]
    public async Task ACourseSpeaksOfVideos_NeverOfSeasonsOrEpisodes()
    {
        var series = SeedSeries(sections: false);

        var page = await ComposeAsync(series);

        var sequence = page!.SequencePlacement;
        Assert.NotNull(sequence);
        Assert.Equal("Video", sequence!.ItemLabel);
        Assert.Equal("Videos", sequence.ItemPluralLabel);
        Assert.DoesNotContain(sequence.Groups, group => group.Title.StartsWith("Season", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACoursePage_NeverUsesSeasonEpisodeShowOrAPositionInAnyLabelItShows(bool sections)
    {
        var series = SeedSeries(sections);

        var page = await ComposeAsync(series);

        Assert.NotNull(page);
        var said = new List<(string Where, string? Text)>
        {
            ("subtitle", page!.Subtitle),
            ("kind fact", page.Facts?.MediaKind),
            ("primary module", page.PrimaryModule.Title),
        };
        said.AddRange(page.PrimaryActions.Select(action => ("primary button", (string?)action.Label)));
        said.AddRange(page.Metadata.Select(pill => ("pill " + pill.Kind, (string?)pill.Label)));
        var sequence = page.SequencePlacement;
        Assert.NotNull(sequence);
        said.Add(("container label", sequence!.ContainerLabel));
        said.Add(("item label", sequence.ItemLabel));
        said.Add(("items label", sequence.ItemPluralLabel));
        said.Add(("group label", sequence.GroupLabel));
        said.AddRange(sequence.Groups.Select(group => ("section title", (string?)group.Title)));
        foreach (var (where, text) in said)
        {
            Assert.False(VideoFolderWording.UsesTvWording(text), $"The course page says \"{text}\" in its {where}.");
        }

        Assert.Equal("Video folder", page.Facts?.MediaKind);
        Assert.Equal("Video folder", page.Subtitle); // the folder only: the count shows once, with the list
        Assert.Equal("Play", Assert.Single(page!.PrimaryActions).Label);
        Assert.DoesNotContain(page.Metadata, pill => pill.Kind == "episode_count"); // the count shows once, with the list (issue 1040)
        Assert.Equal("Folder", sequence.ContainerLabel);
        Assert.Equal("Section", sequence.GroupLabel);
    }

    [Fact]
    public void AnUnnamedSectionTakesTheFolderName_SoTheDropdownNeverReadsJustVideos() =>
        Assert.Equal("Python Course", DetailCompositionOrchestrator.VideoSectionTitle(null, "Python Course"));

    [Theory]
    [InlineData(null, "Videos")]
    [InlineData("Season 1", "Videos")]
    [InlineData("Week 2", "Week 2")]
    public void ASectionKeepsItsFolderName_AnythingElseIsJustVideos(string? groupTitle, string expected) =>
        Assert.Equal(expected, DetailCompositionOrchestrator.VideoSectionTitle(groupTitle, "Videos"));

    [Theory]
    [InlineData(DetailEntityType.Collection)]
    [InlineData(DetailEntityType.MovieSeries)]
    [InlineData(DetailEntityType.Work)]
    [InlineData(DetailEntityType.TvShow)]
    public async Task AVideosSeriesFolderOpenedUnderAnyOtherAddressOpensTheShowPage(DetailEntityType asked)
    {
        var series = SeedSeries(sections: true);

        var resolved = await _composer.ResolveVideoSeriesTypeAsync(asked, series);
        var page = await ComposeAsync(series, resolved);

        Assert.Equal(DetailEntityType.TvShow, resolved);
        Assert.NotNull(page);
        Assert.Equal(DetailEntityType.TvShow, page!.EntityType);
    }

    [Fact]
    public async Task AVideoInsideASeriesAndATvShowKeepTheirOwnAddress()
    {
        var series = SeedSeries(sections: false);
        Guid lesson;
        Guid tvShow = Guid.NewGuid();
        using (var connection = _database.CreateConnection())
        {
            lesson = connection.ExecuteScalar<Guid>("SELECT id FROM works WHERE parent_work_id = @series LIMIT 1;", new { series });
            connection.Execute("INSERT INTO works (id, media_type, work_kind, curator_state) VALUES (@tvShow, 'TV', 'parent', 'accepted');", new { tvShow });
        }

        Assert.Equal(DetailEntityType.Work, await _composer.ResolveVideoSeriesTypeAsync(DetailEntityType.Work, lesson));
        Assert.Equal(DetailEntityType.Collection, await _composer.ResolveVideoSeriesTypeAsync(DetailEntityType.Collection, tvShow));
        Assert.Equal(DetailEntityType.Collection, await _composer.ResolveVideoSeriesTypeAsync(DetailEntityType.Collection, Guid.NewGuid()));
        Assert.Equal(DetailEntityType.Person, await _composer.ResolveVideoSeriesTypeAsync(DetailEntityType.Person, series));
    }

    private async Task<DetailPageViewModel?> ComposeAsync(Guid id, DetailEntityType type = DetailEntityType.TvShow) =>
        await _composer.BuildAuthorizedAsync(
            type,
            id,
            DetailPresentationContext.Watch,
            CancellationToken.None,
            null,
            Profile.SeedProfileId,
            new DetailActionAuthorizationContext(true, true));

    private Guid SeedSeries(bool sections, bool numbersOnWork = true, string[]? sectionTitles = null)
    {
        var series = Guid.NewGuid();
        using (var connection = _database.CreateConnection())
        {
            connection.Execute(
                "INSERT INTO works (id, media_type, work_kind, curator_state) VALUES (@series, 'Videos', 'parent', 'accepted');",
                new { series });
        }

        var parents = new List<Guid>();
        if (sections)
        {
            for (var index = 1; index <= 2; index++)
            {
                var section = Guid.NewGuid();
                using var connection = _database.CreateConnection();
                connection.Execute(
                    "INSERT INTO works (id, parent_work_id, media_type, work_kind, curator_state, ordinal, ordinal_sort) VALUES (@section, @series, 'Videos', 'parent', 'accepted', @index, @index);",
                    new { section, series, index });
                if (sectionTitles is not null)
                {
                    connection.Execute(
                        "INSERT INTO canonical_values (entity_id, key, value, last_scored_at) VALUES (@section, 'title', @title, CURRENT_TIMESTAMP);",
                        new { section, title = sectionTitles[index - 1] });
                }

                parents.Add(section);
            }
        }
        else
        {
            parents.Add(series);
        }

        var sectionNumber = 1;
        foreach (var parent in parents)
        {
            for (var episode = 1; episode <= 3; episode++)
            {
                InsertLesson(parent, sections ? sectionNumber : 1, episode, numbersOnWork);
            }

            sectionNumber++;
        }

        return series;
    }

    private void InsertLesson(Guid parent, int section, int episode, bool numbersOnWork)
    {
        var workId = Guid.NewGuid();
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute("""
            INSERT INTO works (id, parent_work_id, media_type, work_kind, curator_state, ordinal, ordinal_sort)
            VALUES (@workId, @parent, 'Videos', 'child', 'accepted', @episode, @episode);
            INSERT INTO editions (id, work_id) VALUES (@editionId, @workId);
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, presented_at)
            VALUES (@assetId, @editionId, @hash, @path, CURRENT_TIMESTAMP);
            INSERT INTO canonical_values (entity_id, key, value, last_scored_at)
            VALUES (@assetId, 'title', @title, CURRENT_TIMESTAMP),
                   (@assetId, 'season_number', @section, CURRENT_TIMESTAMP),
                   (@assetId, 'episode_number', @episode, CURRENT_TIMESTAMP);
            INSERT INTO canonical_values (entity_id, key, value, last_scored_at)
            SELECT @workId, key, value, CURRENT_TIMESTAMP FROM canonical_values
            WHERE @numbersOnWork = 1 AND entity_id = @assetId AND key IN ('season_number', 'episode_number');
            """, new
        {
            workId,
            numbersOnWork = numbersOnWork ? 1 : 0,
            parent,
            editionId,
            assetId,
            episode = episode.ToString(),
            section = section.ToString(),
            hash = Guid.NewGuid().ToString("N"),
            path = $"C:/library/{assetId:N}.mp4",
            title = $"Lesson {episode}",
        });
    }

    public void Dispose()
    {
        TestTemp.ReleaseSqlitePool(_databasePath);
        try { _database.Dispose(); } catch (ObjectDisposedException) { /* Already closed by the pool sweep. */ }
        try { File.Delete(_databasePath); } catch (IOException) { /* The OS temp sweep removes a handle SQLite releases late. */ }
    }
}
