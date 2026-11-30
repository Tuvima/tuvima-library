using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Components.Shared;

namespace MediaEngine.Web.Tests;

/// <summary>The plain words and icons for a library addition's media type, kept as one helper for every screen that lists additions.</summary>
public sealed class IngestionMediaLabelsTests
{
    [Theory]
    [InlineData(null, "Unknown")]
    [InlineData("", "Unknown")]
    [InlineData("TV", "TV Show")]
    [InlineData("Music", "Album")]
    [InlineData("Movies", "Movie")]
    [InlineData("Audiobooks", "Audiobook")]
    [InlineData("Comics", "Comic")]
    [InlineData("Books", "Book")]
    [InlineData("Photos", "Photos")]
    public void FriendlyType_NamesTheTypeInPlainWords(string? mediaType, string expected)
    {
        Assert.Equal(expected, IngestionMediaLabels.FriendlyType(mediaType));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void DisplayTitleFor_ABlankTitle_SaysTheEngineWording(string? title)
    {
        Assert.Equal("Identifying media", IngestionMediaLabels.DisplayTitleFor(title));
    }

    [Fact]
    public void DisplayTitleFor_ANamedTitle_IsKept()
    {
        Assert.Equal("Dune", IngestionMediaLabels.DisplayTitleFor("Dune"));
    }

    [Fact]
    public void MediaIcon_GivesEachTypeItsOwnIconAndAnUnknownTypeTheDefault()
    {
        Assert.Equal(AppMaterialIcons.Outlined.Tv, IngestionMediaLabels.MediaIcon("TV"));
        Assert.Equal(AppMaterialIcons.Outlined.MenuBook, IngestionMediaLabels.MediaIcon("Books"));
        Assert.Equal(AppMaterialIcons.Outlined.PlayCircle, IngestionMediaLabels.MediaIcon(null));
        Assert.Equal(AppMaterialIcons.Outlined.PlayCircle, IngestionMediaLabels.MediaIcon("Something new"));
    }

    [Fact]
    public void WaitingAvailability_IsTheValueTheEngineSendsWhileAToolIsMissing()
    {
        Assert.Equal("waiting_for_tools", IngestionMediaLabels.WaitingAvailability);
    }
}
