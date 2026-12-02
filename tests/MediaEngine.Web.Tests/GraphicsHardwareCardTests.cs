using Bunit;
using MediaEngine.Contracts.Playback;
using MediaEngine.Contracts.Settings;
using MediaEngine.Contracts.Setup;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Components.Setup;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>
/// Playback path WP5 (spec D11, section 4): the Graphics hardware row in first-run setup, which says the same words as System &gt; Tools and never blocks Continue;
/// Settings &gt; Playback &gt; Quality only points to System &gt; Tools (spec system-tools-tab D2).
/// </summary>
public sealed class GraphicsHardwareCardTests : AsyncBunitContext
{
    private int _tests;

    public GraphicsHardwareCardTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddLocalization();
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.TestPlaybackHardwareAsync), _ =>
            {
                _tests++;
                return Task.FromResult<GraphicsHardwareDto?>(null);
            });
        }));
    }

    private static GraphicsHardwareDto Works(bool processorOnly = false, DateTimeOffset? testedAt = null) => new()
    {
        Outcome = GraphicsHardwareOutcomes.Works,
        CardName = "NVIDIA GeForce RTX 5080",
        Accelerator = "NVIDIA NVENC",
        ProcessorOnlyChosen = processorOnly,
        TestedAt = testedAt,
    };

    private static GraphicsHardwareDto Failed() => new()
    {
        Outcome = GraphicsHardwareOutcomes.Failed,
        CardName = "NVIDIA GeForce RTX 5080",
        Reason = "The graphics driver is too old for this card or this FFmpeg.",
        Detail = "h264_nvenc: Driver does not support the required nvenc API version.",
    };

    // ---- Settings > Playback > Quality ----

    [Fact]
    public void PlaybackQuality_ShowsOneLinePointingToSystemTools_AndNeverAsksTheEngine()
    {
        var cut = Render<GraphicsHardwareCard>();

        Assert.Equal("/settings/system/tools", cut.Find("a").GetAttribute("href"));
        Assert.Contains("graphics card", cut.Markup, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(cut.FindAll("[data-graphics-hardware-test]"));
        Assert.Equal(0, _tests);
    }

    // ---- First-run setup: the Graphics hardware row ----

    [Fact]
    public void SetupRow_ForACardThatWorks_SaysTheSameWordsAsSettings()
    {
        var cut = RenderSetup(Works());

        Assert.Equal("NVIDIA GeForce RTX 5080 · encoding works", cut.Find("[data-testid=capacity-hardware]").TextContent.Trim());
    }

    [Fact]
    public void SetupRow_ForNoGraphicsEncoding_SaysLibraryWillUseTheProcessor()
    {
        var cut = RenderSetup(new GraphicsHardwareDto { Outcome = GraphicsHardwareOutcomes.None });

        Assert.Equal("No graphics encoding found · Library will use the processor", cut.Find("[data-testid=capacity-hardware]").TextContent.Trim());
    }

    [Fact]
    public void SetupRow_ForAFailedTest_SaysWhatFailedAndThatTheProcessorWillBeUsed()
    {
        var cut = RenderSetup(Failed());

        Assert.Equal(
            "Found, but the test failed: the graphics driver is too old for this card or this FFmpeg. Library will use the processor.",
            cut.Find("[data-testid=capacity-hardware]").TextContent.Trim());
    }

    [Fact]
    public void SetupRow_BeforeFFmpegIsReady_WaitsAndNeverBlocksContinue()
    {
        var cut = RenderSetup(null);

        Assert.Equal("Checked automatically once FFmpeg is ready", cut.Find("[data-testid=capacity-hardware]").TextContent.Trim());
        Assert.Contains(cut.FindAll("button"), button => button.TextContent.Contains("Continue", StringComparison.Ordinal) && !button.HasAttribute("disabled"));
    }

    [Fact]
    public void SetupRow_ForAFailedTest_StillOffersContinue()
    {
        var cut = RenderSetup(Failed());

        Assert.Contains(cut.FindAll("button"), button => button.TextContent.Contains("Continue", StringComparison.Ordinal) && !button.HasAttribute("disabled"));
    }

    [Fact]
    public void SetupRule_FFmpegCountsAsReadyOnlyWhenItsRowIsReady()
    {
        Assert.True(SetupToolRules.IsFfmpegReady(Tools(Ffmpeg(ToolRequirementStates.Ready))));
        Assert.False(SetupToolRules.IsFfmpegReady(Tools(Ffmpeg(ToolRequirementStates.Downloading))));
        Assert.False(SetupToolRules.IsFfmpegReady(Tools(Ffmpeg(ToolRequirementStates.Missing))));
        Assert.False(SetupToolRules.IsFfmpegReady(null));
    }

    [Theory]
    [InlineData("The graphics driver is too old.", "the graphics driver is too old.")]
    [InlineData("FFmpeg could not use the graphics card.", "FFmpeg could not use the graphics card.")]
    [InlineData("No NVIDIA card could be opened for encoding.", "no NVIDIA card could be opened for encoding.")]
    [InlineData(null, "")]
    public void TheEnginesReason_ReadsAfterAColonWithoutLoweringNamesOrAcronyms(string? reason, string expected)
    {
        Assert.Equal(expected, GraphicsHardwareText.Lowered(reason));
    }

    private IRenderedComponent<SetupToolsStage> RenderSetup(GraphicsHardwareDto? graphics) =>
        Render<SetupToolsStage>(parameters => parameters
            .Add(p => p.Preflight, new SetupPreflightDto(true, false, string.Empty, "win-x64", "X64", "X64", [],
                Tools(Ffmpeg(graphics is null ? ToolRequirementStates.Downloading : ToolRequirementStates.Ready))))
            .Add(p => p.Graphics, graphics));

    private static ToolRequirementsDto Tools(params ToolRequirementDto[] rows) => new(
        ToolInstallKinds.Source,
        DateTimeOffset.UnixEpoch,
        false,
        rows);

    private static ToolRequirementDto Ffmpeg(string state) =>
        new(ToolRequirementIds.Ffmpeg, "FFmpeg", "tool", ToolRequirementLevels.Required, state,
            "Videos, music and audiobooks wait until FFmpeg is available.", null, string.Empty, null, 0, false, false, false, null);
}
