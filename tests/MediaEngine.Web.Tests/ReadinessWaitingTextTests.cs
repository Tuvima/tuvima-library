using MediaEngine.Contracts.Ingestion;
using MediaEngine.Web.Components.Settings;

namespace MediaEngine.Web.Tests;

/// <summary>
/// A row that is not Ready yet says what it is waiting for, and the words come from one helper so every place that
/// shows the row (the Activity log, the details drawer) says the same thing.
/// </summary>
public sealed class ReadinessWaitingTextTests
{
    [Theory]
    [InlineData("Movies", new[] { "matching" }, "Waiting for matching")]
    [InlineData("Movies", new[] { "matching", "artwork" }, "Waiting for matching and artwork")]
    [InlineData("TV", new[] { "placing" }, "Waiting for its show")]
    [InlineData("TV", new[] { "matching", "placing" }, "Waiting for matching and its show")]
    [InlineData("Music", new[] { "placing", "artwork" }, "Waiting for its album and artwork")]
    [InlineData("TV", new[] { "matching", "placing", "artwork" }, "Waiting for matching, its show and artwork")]
    [InlineData("Movies", new[] { "artwork" }, "Waiting for artwork")]
    public void TheKeys_BecomePlainWords(string mediaType, string[] keys, string expected)
    {
        Assert.Equal(expected, ReadinessWaitingText.Text(mediaType, keys));
    }

    [Theory]
    [InlineData("Movies", new string[0])]
    [InlineData("Movies", new[] { "placing" })]
    [InlineData("Books", new[] { "somethingNew" })]
    public void NothingToSay_ReturnsNull(string mediaType, string[] keys)
    {
        Assert.Null(ReadinessWaitingText.Text(mediaType, keys));
    }

    [Theory]
    [InlineData("Movies", "adding", new[] { "matching", "artwork" }, "Waiting for matching and artwork")]
    [InlineData("TV", "adding", new[] { "placing" }, "Waiting for its show")]
    [InlineData("Music", "adding", new[] { "placing" }, "Waiting for its album")]
    [InlineData("TV", "finishing", new[] { "matching", "placing" }, "Waiting for matching and its show")]
    public void NotReadyRow_SaysWhatItWaitsFor(string mediaType, string availability, string[] waitingFor, string expected)
    {
        Assert.Equal(expected, ReadinessWaitingText.StatusFor(Item(mediaType, availability, waitingFor)));
    }

    [Fact]
    public void ReadyRow_ShowsNoWaitingText()
    {
        Assert.Equal("Ready", ReadinessWaitingText.StatusFor(Item("Movies", "ready", [])));
    }

    [Fact]
    public void RowInReview_KeepsItsOwnStatusEvenIfReasonsArrive()
    {
        Assert.Equal("Adding", ReadinessWaitingText.StatusFor(Item("Movies", "review", ["matching"])));
    }

    private static IngestionMediaGroupDto Item(string mediaType, string availability, string[] waitingFor) => new()
    {
        Title = $"{mediaType} sample",
        MediaType = mediaType,
        Availability = availability,
        StatusLabel = availability == "ready" ? "Ready" : "Adding",
        WaitingFor = [.. waitingFor],
        FileCount = 1,
        Artwork = new() { State = "pending", Label = "Artwork queued" },
        Metadata = new() { State = "pending", Label = "Metadata queued" },
        People = new() { State = "pending", Label = "People queued" },
        Relationships = new() { State = "pending", Label = "Relationships queued" },
        TextTracks = new() { State = "pending", Label = "Subtitles queued" },
    };
}
