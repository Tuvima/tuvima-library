using Bunit;
using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Components.Player;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The Dashboard side of the player conveniences (spec player-conveniences): this show's choice laid over the profile's, the auto-skip choice
/// per kind of segment, the notice that runs once, the nudge steps, and the small controls under the Audio and Subtitles lists.
/// </summary>
public sealed class PlayerConveniencesTests : AsyncBunitContext
{
    public PlayerConveniencesTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddLocalization();
        Services.AddNativeUiServices();
    }

    // ---- The effective settings ----

    [Fact]
    public void WithNoShowChoice_TheProfilesOwnSettingsAreUsedAsTheyAre()
    {
        var profile = new SubtitleLanguageSettingsDto { AudioLanguage = "French" };

        var effective = PlayerConvenienceRules.Effective(profile, new PlaybackConveniencesDto { LanguageSource = PlaybackChoiceSources.Profile });

        Assert.Same(profile, effective);
    }

    [Fact]
    public void AShowChoice_IsLaidOverACopyAndNeverWritesOverTheProfile()
    {
        var profile = new SubtitleLanguageSettingsDto { AudioLanguage = "English", DefaultSubtitleLanguage = "English", ForcedSubtitlesMode = PlaybackPreferenceValues.Never };
        var conveniences = new PlaybackConveniencesDto
        {
            AudioLanguage = "Japanese",
            SubtitleLanguage = "German",
            LanguageSource = PlaybackChoiceSources.Show,
            ShowChoiceSaved = true,
        };

        var effective = PlayerConvenienceRules.Effective(profile, conveniences)!;

        Assert.NotSame(profile, effective);
        Assert.Equal("Japanese", effective.AudioLanguage);
        Assert.Equal("German", effective.DefaultSubtitleLanguage);
        Assert.Equal(PlaybackPreferenceValues.Always, effective.ForcedSubtitlesMode);
        Assert.Equal("English", profile.AudioLanguage);
        Assert.Equal(PlaybackPreferenceValues.Never, profile.ForcedSubtitlesMode);
    }

    [Fact]
    public void AShowThatChoseSubtitlesOff_StartsWithSubtitlesOff()
    {
        var profile = new SubtitleLanguageSettingsDto { ForcedSubtitlesMode = PlaybackPreferenceValues.Always };
        var conveniences = new PlaybackConveniencesDto { SubtitleLanguage = "off", LanguageSource = PlaybackChoiceSources.Show, ShowChoiceSaved = true };

        Assert.Equal(PlaybackPreferenceValues.Never, PlayerConvenienceRules.Effective(profile, conveniences)!.ForcedSubtitlesMode);
    }

    [Fact]
    public void AShowOnlyStyle_ReplacesTheLookForThatShowOnly()
    {
        var profile = new SubtitleLanguageSettingsDto { SubtitleSize = PlaybackPreferenceValues.Medium };
        var conveniences = new PlaybackConveniencesDto
        {
            StyleIsShowOnly = true,
            Style = new SubtitleStyleDto { Size = PlaybackPreferenceValues.Large, Color = "Yellow", BackgroundColor = "Black", BackgroundOpacity = 0, Position = PlaybackPreferenceValues.Top },
        };

        var effective = PlayerConvenienceRules.Effective(profile, conveniences)!;

        Assert.Equal(PlaybackPreferenceValues.Large, effective.SubtitleSize);
        Assert.Equal("Yellow", effective.SubtitleColor);
        Assert.False(effective.SubtitleBackground);
        Assert.Equal(PlaybackPreferenceValues.Top, effective.SubtitlePosition);
        Assert.Equal(PlaybackPreferenceValues.Medium, profile.SubtitleSize);
    }

    // ---- Auto-skip ----

    [Theory]
    [InlineData("intro", "auto")]
    [InlineData("recap", "off")]
    [InlineData("credits", "auto")]
    [InlineData("post_credits", "auto")]
    [InlineData("commercial", "off")]
    public void TheModeOfASegment_IsTheOneChosenForItsKind(string kind, string expected)
    {
        var modes = new AutoSkipModesDto { Intro = "auto", Recap = "off", Credits = "auto", Commercials = "off" };

        Assert.Equal(expected, PlayerConvenienceRules.AutoSkipMode(kind, modes));
    }

    [Fact]
    public void AnUnknownKindOrNoChoice_KeepsTheSkipButton()
    {
        Assert.Equal(AutoSkipModes.Ask, PlayerConvenienceRules.AutoSkipMode("something-new", new AutoSkipModesDto { Intro = "auto" }));
        Assert.Equal(AutoSkipModes.Ask, PlayerConvenienceRules.AutoSkipMode("intro", null));
    }

    [Fact]
    public void ASegmentGetsOneNotice_AndNeverAnotherAfterUndo()
    {
        var session = new AutoSkipSession();
        var intro = Guid.NewGuid();

        Assert.True(session.TryBegin(intro));
        Assert.Equal(intro, session.NoticeFor);

        session.Undo();

        Assert.Null(session.NoticeFor);
        Assert.False(session.TryBegin(intro));
        Assert.Null(session.NoticeFor);
    }

    [Fact]
    public void ASegmentThatAlreadySkipped_IsNotSkippedTwice()
    {
        var session = new AutoSkipSession();
        var credits = Guid.NewGuid();
        session.TryBegin(credits);
        session.Complete();

        Assert.False(session.TryBegin(credits));
    }

    [Fact]
    public void ANewFilm_StartsWithNoNoticesBehindIt()
    {
        var session = new AutoSkipSession();
        var intro = Guid.NewGuid();
        session.TryBegin(intro);
        session.Reset();

        Assert.Null(session.NoticeFor);
        Assert.True(session.TryBegin(intro));
    }

    // ---- The nudge ----

    [Theory]
    [InlineData(0, 1, 0.1)]
    [InlineData(0.3, -1, 0.2)]
    [InlineData(0, -3, -0.3)]
    [InlineData(119.95, 5, 120)]
    [InlineData(-119.95, -5, -120)]
    public void TheNudge_MovesInTenthsAndStopsAtTheEnginesLimit(double current, int steps, double expected) =>
        Assert.Equal(expected, PlayerConvenienceRules.Nudge(current, steps), 3);

    [Theory]
    [InlineData(0, "On time")]
    [InlineData(0.3, "0.3 seconds later")]
    [InlineData(-1.2, "1.2 seconds earlier")]
    public void TheNudge_IsDescribedInPlainWords(double seconds, string expected) =>
        Assert.Equal(expected, PlayerConvenienceRules.NudgeWords(seconds));

    // ---- The controls under the Audio and Subtitles lists ----

    [Fact]
    public void WithNoShowAndNoSubtitles_OnlyTheTrackNamesAreOffered()
    {
        var cut = Render<AudioSubtitlesConveniences>(parameters => parameters
            .Add(c => c.CanUseForShow, false)
            .Add(c => c.HasSubtitles, false));

        Assert.Empty(cut.FindAll("[data-asc-use-for-show]"));
        Assert.Empty(cut.FindAll("[data-asc-timing]"));
        Assert.Empty(cut.FindAll("[data-asc-rename]"));
    }

    [Fact]
    public async Task TheNudgeButtons_ReportOneStepEarlierOrLater()
    {
        var steps = new List<int>();
        var cut = Render<AudioSubtitlesConveniences>(parameters => parameters
            .Add(c => c.HasSubtitles, true)
            .Add(c => c.OffsetSeconds, 0.3)
            .Add(c => c.OnNudge, EventCallback.Factory.Create<int>(this, step => steps.Add(step))));

        await cut.InvokeAsync(() => cut.Find("[data-asc-nudge=earlier]").Click());
        await cut.InvokeAsync(() => cut.Find("[data-asc-nudge=later]").Click());

        Assert.Equal([-1, 1], steps);
        Assert.Equal("0.3", cut.Find("[data-asc-offset]").GetAttribute("data-asc-offset"));
        Assert.Contains("0.3 seconds later", cut.Find("[data-asc-offset]").TextContent);
    }

    [Fact]
    public void ResetAndSync_AreOfferedOnlyWhenTheyCanDoSomething()
    {
        var plain = Render<AudioSubtitlesConveniences>(parameters => parameters.Add(c => c.HasSubtitles, true).Add(c => c.OffsetSeconds, 0));
        Assert.Empty(plain.FindAll("[data-asc-nudge=reset]"));
        Assert.Empty(plain.FindAll("[data-asc-sync]"));

        var nudged = Render<AudioSubtitlesConveniences>(parameters => parameters
            .Add(c => c.HasSubtitles, true).Add(c => c.OffsetSeconds, -0.4).Add(c => c.CanSync, true).Add(c => c.SyncMessage, "Can't sync automatically, use the nudge."));
        Assert.Single(nudged.FindAll("[data-asc-nudge=reset]"));
        Assert.Single(nudged.FindAll("[data-asc-sync]"));
        Assert.Contains("use the nudge", nudged.Find("[data-asc-sync-message]").TextContent);
    }

    [Fact]
    public async Task UseForThisShow_ReportsTheNewState()
    {
        bool? chosen = null;
        var cut = Render<AudioSubtitlesConveniences>(parameters => parameters
            .Add(c => c.CanUseForShow, true)
            .Add(c => c.ShowChoiceSaved, false)
            .Add(c => c.UseForShowChanged, EventCallback.Factory.Create<bool>(this, value => chosen = value)));

        await cut.InvokeAsync(() => cut.Find("[data-asc-use-for-show] input[role=switch]").Change(true));

        Assert.True(chosen);
    }

    [Fact]
    public async Task ARenameOfATrack_ReportsItsKindKeyAndNewName()
    {
        TrackRename? renamed = null;
        var cut = Render<AudioSubtitlesConveniences>(parameters => parameters
            .Add(c => c.RenameTargets, [new TrackRenameTarget(PlaybackTrackKinds.Audio, "a:1", "English, 5.1", false)])
            .Add(c => c.OnRename, EventCallback.Factory.Create<TrackRename>(this, value => renamed = value)));

        await cut.InvokeAsync(() => cut.Find("[data-asc-rename] select").Change("audio|a:1"));
        await cut.InvokeAsync(() => cut.Find("[data-asc-rename] input[type=text]").Input("Director talk"));
        await cut.InvokeAsync(() => cut.Find("[data-asc-rename-save]").Click());

        Assert.Equal(new TrackRename(PlaybackTrackKinds.Audio, "a:1", "Director talk"), renamed);
        Assert.Empty(cut.FindAll("[data-asc-rename-reset]"));
    }

    [Fact]
    public async Task ATrackWithAnOwnName_CanGoBackToTheEnginesWords()
    {
        TrackRename? renamed = null;
        var cut = Render<AudioSubtitlesConveniences>(parameters => parameters
            .Add(c => c.RenameTargets, [new TrackRenameTarget(PlaybackTrackKinds.Subtitle, "s:3", "My name", true)])
            .Add(c => c.OnRename, EventCallback.Factory.Create<TrackRename>(this, value => renamed = value)));

        await cut.InvokeAsync(() => cut.Find("[data-asc-rename] select").Change("subtitle|s:3"));
        await cut.InvokeAsync(() => cut.Find("[data-asc-rename-reset]").Click());

        Assert.Equal(new TrackRename(PlaybackTrackKinds.Subtitle, "s:3", null), renamed);
    }

    // ---- The look of the subtitles, for this show only ----

    [Fact]
    public void TheThisShowOnlySwitch_IsOfferedOnlyWhenTheTitleHasAShow()
    {
        var without = Render<SubtitleAppearanceView>(parameters => parameters.Add(c => c.Look, new SubtitleLanguageSettingsDto()).Add(c => c.CanThisShowOnly, false));
        var with = Render<SubtitleAppearanceView>(parameters => parameters.Add(c => c.Look, new SubtitleLanguageSettingsDto()).Add(c => c.CanThisShowOnly, true));

        Assert.Empty(without.FindAll("[data-sav-this-show-only]"));
        Assert.Single(with.FindAll("[data-sav-this-show-only]"));
    }

    [Fact]
    public async Task TheThisShowOnlySwitch_ReportsTheNewChoice()
    {
        bool? chosen = null;
        var cut = Render<SubtitleAppearanceView>(parameters => parameters
            .Add(c => c.Look, new SubtitleLanguageSettingsDto())
            .Add(c => c.CanThisShowOnly, true)
            .Add(c => c.ThisShowOnlyChanged, EventCallback.Factory.Create<bool>(this, value => chosen = value)));

        await cut.InvokeAsync(() => cut.Find("[data-sav-this-show-only] input[role=switch]").Change(true));

        Assert.True(chosen);
    }
}
