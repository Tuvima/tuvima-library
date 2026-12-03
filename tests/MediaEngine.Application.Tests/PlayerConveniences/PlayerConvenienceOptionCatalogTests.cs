using MediaEngine.Application.PlayerConveniences;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Application.Tests;

/// <summary>The one list of skipping and skip-length choices every client draws (spec player-conveniences D4, D5, D8).</summary>
public sealed class PlayerConvenienceOptionCatalogTests
{
    [Fact]
    public void ANewPerson_AsksBeforeSkippingAndKeepsTheTenAndThirtySecondDefaults()
    {
        var list = PlayerConvenienceOptionCatalog.Build(null);

        Assert.All(list.Options.Where(option => option.Id.StartsWith("auto_skip", StringComparison.Ordinal)), option => Assert.Equal(AutoSkipModes.Ask, option.Value));
        Assert.Equal("10", Row(list, PlayerConvenienceOptionIds.SkipBackSeconds).Value);
        Assert.Equal("30", Row(list, PlayerConvenienceOptionIds.SkipForwardSeconds).Value);
    }

    [Fact]
    public void TheSkipLengths_AreTheOnesTheSpecOffers()
    {
        var list = PlayerConvenienceOptionCatalog.Build(new WatchingSettingsDto());

        Assert.Equal(["5", "10", "15", "30"], Row(list, PlayerConvenienceOptionIds.SkipBackSeconds).Choices.Select(choice => choice.Value));
        Assert.Equal(["10", "15", "30", "60"], Row(list, PlayerConvenienceOptionIds.SkipForwardSeconds).Choices.Select(choice => choice.Value));
    }

    [Fact]
    public void EachMarkerKind_OffersOffAskAndAuto()
    {
        var list = PlayerConvenienceOptionCatalog.Build(null);

        foreach (var id in new[] { PlayerConvenienceOptionIds.AutoSkipIntro, PlayerConvenienceOptionIds.AutoSkipCredits, PlayerConvenienceOptionIds.AutoSkipRecap, PlayerConvenienceOptionIds.AutoSkipCommercials })
        {
            Assert.Equal([AutoSkipModes.Off, AutoSkipModes.Ask, AutoSkipModes.Auto], Row(list, id).Choices.Select(choice => choice.Value));
        }
    }

    [Fact]
    public void ApplyingAChoice_ChangesOnlyThatSetting()
    {
        var watching = new WatchingSettingsDto();

        Assert.True(PlayerConvenienceOptionCatalog.TryApply(watching, PlayerConvenienceOptionIds.AutoSkipIntro, "AUTO"));
        Assert.True(PlayerConvenienceOptionCatalog.TryApply(watching, PlayerConvenienceOptionIds.SkipBackSeconds, "15"));

        Assert.Equal(AutoSkipModes.Auto, watching.AutoSkipIntro);
        Assert.Equal(AutoSkipModes.Ask, watching.AutoSkipCredits);
        Assert.Equal(15, watching.SkipBackSeconds);
        Assert.Equal(30, watching.SkipForwardSeconds);
    }

    [Theory]
    [InlineData(PlayerConvenienceOptionIds.SkipBackSeconds, "12")]
    [InlineData(PlayerConvenienceOptionIds.SkipBackSeconds, "60")]
    [InlineData(PlayerConvenienceOptionIds.SkipForwardSeconds, "90")]
    [InlineData(PlayerConvenienceOptionIds.SkipForwardSeconds, "-5")]
    [InlineData(PlayerConvenienceOptionIds.AutoSkipRecap, "sometimes")]
    [InlineData("not_an_option", "ask")]
    public void AValueTheListDoesNotOffer_IsRefusedAndChangesNothing(string id, string value)
    {
        var watching = new WatchingSettingsDto();

        Assert.False(PlayerConvenienceOptionCatalog.TryApply(watching, id, value));

        Assert.Equal(10, watching.SkipBackSeconds);
        Assert.Equal(30, watching.SkipForwardSeconds);
        Assert.Equal(AutoSkipModes.Ask, watching.AutoSkipRecap);
    }

    private static VideoOptionDto Row(VideoPlaybackOptionsDto list, string id) => Assert.Single(list.Options, option => option.Id == id);
}
