using Bunit;
using MediaEngine.Web.Components.Player;
using MediaEngine.Web.Components.Shared;

namespace MediaEngine.Web.Tests;

public sealed class AppRangeSliderTests : LocalizedBunitContext
{
    [Fact]
    public void ReadOnlyBookProgressUsesSharedRailWithoutSeekInput()
    {
        var cut = Render<AppRangeSlider>(parameters => parameters
            .Add(component => component.Min, 0)
            .Add(component => component.Max, 100)
            .Add(component => component.Value, 42)
            .Add(component => component.ReadOnly, true)
            .Add(component => component.ShowTicks, false)
            .Add(component => component.AriaLabel, "Book progress"));

        var progress = cut.Find("[role='progressbar']");
        Assert.Equal("Book progress", progress.GetAttribute("aria-label"));
        Assert.Equal("42", progress.GetAttribute("aria-valuenow"));
        Assert.Contains("42%", progress.GetAttribute("style"));
        Assert.Empty(cut.FindAll("input[type='range']"));
        Assert.Empty(cut.FindAll(".playback-range-slider__thumb"));
        Assert.Empty(cut.FindAll(".playback-range-slider__ticks"));
        Assert.Empty(cut.FindAll(".playback-range-slider__labels"));
    }

    [Fact]
    public void ALabelledRangeSliderIsAFieldWithHelpAndTheMinimumCurrentAndMaximumUnderIt()
    {
        var cut = Render<AppRangeSlider>(parameters => parameters
            .Add(component => component.Label, "Text size")
            .Add(component => component.AriaLabel, "Text size")
            .Add(component => component.HelpText, "How large the words are.")
            .Add(component => component.ShowBounds, true)
            .Add(component => component.ShowTicks, false)
            .Add(component => component.Min, 12)
            .Add(component => component.Max, 32)
            .Add(component => component.Step, 1)
            .Add(component => component.Value, 18));

        var field = cut.Find("div.app-slider");
        Assert.Contains("app-tone--primary", field.ClassList);
        Assert.Equal("Text size", field.QuerySelector(".app-field__label")!.TextContent);
        Assert.Equal("How large the words are.", field.QuerySelector(".app-field__help")!.TextContent);
        var input = field.QuerySelector("input[type='range']")!;
        Assert.Equal("Text size", input.GetAttribute("aria-label"));
        Assert.Contains("app-slider__input", field.QuerySelector(".playback-range-slider")!.ClassList);

        var marks = field.QuerySelectorAll(".app-slider__bounds > *").ToList();
        Assert.Equal(new[] { "12", "18", "32" }, marks.Select(mark => mark.TextContent.Trim()));
        Assert.Contains("app-slider__mark--first", marks[0].ClassList);
        Assert.Equal("strong", marks[1].LocalName);
        Assert.Contains("app-slider__mark--current", marks[1].ClassList);
        Assert.Contains("app-slider__mark--last", marks[2].ClassList);
        Assert.Contains("--app-slider-position: 30%", marks[1].GetAttribute("style"));
    }

    [Fact]
    public void ARangeSliderWithoutALabelStaysTheBareSliderWithNoFieldAroundIt()
    {
        var cut = Render<AppRangeSlider>(parameters => parameters
            .Add(component => component.Min, 0)
            .Add(component => component.Max, 10)
            .Add(component => component.Value, 4)
            .Add(component => component.ShowTicks, false));

        Assert.Empty(cut.FindAll(".app-slider"));
        Assert.Empty(cut.FindAll(".app-slider__bounds"));
        Assert.DoesNotContain("app-slider__input", cut.Markup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("dock", "playback-range-slider--dock")]
    [InlineData("phone", "playback-range-slider--phone")]
    [InlineData("popup", "playback-range-slider--popup")]
    [InlineData("video", "playback-range-slider--video")]
    public void RangeSliderUsesExplicitSurfaceRecipe(string surface, string expectedClass)
    {
        var cut = Render<AppRangeSlider>(parameters => parameters
            .Add(component => component.Min, 0)
            .Add(component => component.Max, 1)
            .Add(component => component.Value, 0.5)
            .Add(component => component.Surface, surface)
            .Add(component => component.ShowTicks, false));

        Assert.Contains(expectedClass, cut.Markup, StringComparison.Ordinal);
        Assert.NotNull(cut.Find("input[type='range']"));
    }

    [Fact]
    public void ContextRowKeepsCurrentArtworkAndIdentityActionSeparate()
    {
        var clicked = false;
        var cut = Render<PlaybackContextRow>(parameters => parameters
            .Add(component => component.Title, "Current chapter")
            .Add(component => component.Subtitle, "A Better Problem to Have")
            .Add(component => component.ArtworkUrl, "/stream/artwork/item-1?role=cover")
            .Add(component => component.Duration, "42:17")
            .Add(component => component.IsCurrent, true)
            .Add(component => component.IsPlaying, false)
            .Add(component => component.OnClick, () => clicked = true));

        var row = cut.Find("[data-playback-current='true']");
        Assert.Equal("true", row.GetAttribute("aria-current"));
        Assert.Equal("/stream/artwork/item-1?role=cover&size=t", cut.Find("img").GetAttribute("src")); // Drawn 56px: the tiny copy.
        Assert.Contains("/stream/artwork/item-1?role=cover&size=s 2x", cut.Find("img").GetAttribute("srcset"), StringComparison.Ordinal); // Sharper screens get the next copy up.
        Assert.Contains("playback-context-row__activity", row.InnerHtml);
        cut.Find(".playback-context-row__identity").Click();
        Assert.True(clicked);
        Assert.Contains("42:17", row.TextContent);
    }

    [Fact]
    public void ContextRowHistoryKeepsTimeAndActionsInFixedColumnsWithoutDuration()
    {
        var cut = Render<PlaybackContextRow>(parameters => parameters
            .Add(component => component.Title, "Chapter 4")
            .Add(component => component.Variant, "history")
            .Add(component => component.LeadingText, "8:42 PM")
            .Add(component => component.Actions, builder => builder.AddMarkupContent(0, "<button>Replay</button>")));

        var row = cut.Find(".playback-context-row--history");
        Assert.Contains("--playback-context-leading-width:80px", row.GetAttribute("style"));
        Assert.Contains("8:42 PM", row.TextContent);
        Assert.Single(cut.FindAll(".playback-context-row__actions button"));
        Assert.DoesNotContain("playback-context-row__duration", row.InnerHtml);

        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/MediaEngine.Web/Components/Shared/PlaybackContextRow.razor.css"));
        var css = File.ReadAllText(root);
        Assert.Contains("var(--playback-context-duration-width, 56px)", css, StringComparison.Ordinal);
        Assert.Contains("grid-column:4; width:44px", css, StringComparison.Ordinal);
    }

    [Fact]
    public void InlinePlaybackSheetUsesRegionSemantics()
    {
        JSInterop.SetupModule("./js/playback-tooltip.js").Mode = JSRuntimeMode.Loose;
        var cut = Render<PlaybackToolSheet>(parameters => parameters
            .Add(component => component.Title, "Queue")
            .Add(component => component.Modal, false));

        var region = cut.Find("section[role='region']");
        Assert.Equal("Queue", region.GetAttribute("aria-label"));
        Assert.Null(region.GetAttribute("aria-modal"));
    }
}
