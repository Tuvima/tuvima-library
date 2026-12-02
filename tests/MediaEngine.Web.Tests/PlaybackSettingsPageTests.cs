using System.Security.Claims;
using System.Text.Json;
using Bunit;
using MediaEngine.Contracts.Playback;
using MediaEngine.Contracts.Profiles;
using MediaEngine.Domain.Services;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Models.ViewDTOs;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Services.Ui;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Web.Tests;

public sealed class PlaybackSettingsPageTests : AsyncBunitContext
{
    private static readonly Guid ActiveId = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid OtherId = Guid.Parse("00000000-0000-0000-0000-0000000000a2");

    private readonly CountingAccessor _accessor = new(UserPlaybackSettingsDto.CreateDefaults(ActiveId));
    private readonly List<(Guid Profile, string Call)> _apiCalls = [];
    private readonly List<UserPlaybackSettingsDto> _saved = [];
    private readonly List<(Guid Profile, string Level)> _spoilerSaves = [];
    private bool _spoilerSaveFails;
    private UserPlaybackSettingsDto? _otherSettings = UserPlaybackSettingsDto.CreateDefaults(OtherId);
    private readonly CapturingLoggerProvider _logs = new();
    private bool _putThrows;
    private VideoPlaybackOptionsDto _videoOptions = new();
    private readonly List<(string Id, string Value)> _conveniencesSaved = [];
    private VideoPlaybackOptionsDto _conveniences = ConveniencesList(introMode: "ask");
    private UserPlaybackSettingsDto? _remote = UserPlaybackSettingsDto.CreateDefaults(ActiveId);

    public PlaybackSettingsPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddLocalization();
        Services.AddLogging(logging => logging.AddProvider(_logs));
        Services.AddSingleton<IUserPlaybackPreferencesAccessor>(_accessor);
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetProfilesAsync), _ => Task.FromResult(new List<ProfileViewModel>
            {
                new(ActiveId, "Test User", "#C9922E", "Administrator", DateTimeOffset.UtcNow),
                new(OtherId, "Mira", "#336699", "StandardProfile", DateTimeOffset.UtcNow),
            }));
            stub.SetHandler(nameof(IEngineApiClient.GetPlaybackSettingsAsync), args =>
            {
                var id = (Guid)args![0]!;
                _apiCalls.Add((id, "get"));
                return Task.FromResult(Copy(id == OtherId ? _otherSettings : id == ActiveId ? _remote : UserPlaybackSettingsDto.CreateDefaults(id)));
            });
            stub.SetHandler(nameof(IEngineApiClient.GetVideoPlaybackOptionsAsync), _ => Task.FromResult<VideoPlaybackOptionsDto?>(_videoOptions));
            stub.SetHandler(nameof(IEngineApiClient.GetPlayerConvenienceOptionsAsync), _ => Task.FromResult<VideoPlaybackOptionsDto?>(_conveniences));
            stub.SetHandler(nameof(IEngineApiClient.SetPlayerConvenienceOptionAsync), args =>
            {
                var id = (string)args![0]!;
                var value = (string)args[1]!;
                _conveniencesSaved.Add((id, value));
                _conveniences = id == "auto_skip_intro" ? ConveniencesList(value) : _conveniences;
                return Task.FromResult<VideoPlaybackOptionsDto?>(_conveniences);
            });
            stub.SetHandler(nameof(IEngineApiClient.SaveSpoilerLevelAsync), args =>
            {
                var id = (Guid)args![0]!;
                var level = (string)args[1]!;
                _spoilerSaves.Add((id, level));
                return Task.FromResult<ProfileSpoilerPreferenceDto?>(
                    _spoilerSaveFails ? null : new ProfileSpoilerPreferenceDto { ProfileId = id, SpoilerLevel = level });
            });
            stub.SetHandler(nameof(IEngineApiClient.UpdatePlaybackSettingsAsync), args =>
            {
                var id = (Guid)args![0]!;
                _apiCalls.Add((id, "put"));
                if (_putThrows)
                {
                    return Task.FromException<UserPlaybackSettingsDto?>(new HttpRequestException("The Engine dropped the connection."));
                }

                Store(id, (UserPlaybackSettingsDto)args[1]!);
                return Task.FromResult<UserPlaybackSettingsDto?>((UserPlaybackSettingsDto)args[1]!);
            });
        });
        Services.AddSingleton(api);
        Services.AddSingleton(new DashboardSessionAccessor());
        Services.AddScoped<BrowserPlaybackCapabilityReporter>();
        var profiles = new ActiveProfileSessionService(null!, api, authenticationStateProvider: new ProfileAuthentication(ActiveId));
        Services.AddSingleton(profiles);
        Services.AddSingleton(new UIOrchestratorService(api, new UniverseStateContainer(), profiles, new ConfigurationManager(), NullLogger<UIOrchestratorService>.Instance));
        Render<AppPopoverHost>();
    }

    [Fact]
    public void WatchingMode_NoLongerShowsTheRowsThePlayerOwns()
    {
        var cut = Render<PlaybackSettingsPage>();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Resume where you left off", cut.Markup);
            // Unified player v2 D19: Autoplay next episode is in the Episodes panel; the "Chapter marks" row stays here.
            Assert.DoesNotContain("Autoplay next episode", cut.Markup);
            // Unified player v2 D14: speed and the subtitle look live in the player, not here. Skip lengths and auto-skip are back as one section (player conveniences D4, D5).
            Assert.Contains("Skip back", cut.Find("[data-playback-section='skipping']").TextContent);
            Assert.Contains("Skip forward", cut.Find("[data-playback-section='skipping']").TextContent);
            Assert.DoesNotContain("Subtitle appearance", cut.Markup);
            Assert.DoesNotContain("Text size", cut.Markup);
            Assert.DoesNotContain("Show bookmarks on the bar", cut.Markup);
            // Resume, Bar, Spoilers, Video quality and devices, On this device, Skipping and skip lengths, Subtitles and audio.
            Assert.Equal(7, cut.FindAll(".app-settings-group").Count);
            Assert.DoesNotContain("Default playback speed", cut.Markup);
            Assert.DoesNotContain("Audiobook default speed", cut.Markup);
            Assert.DoesNotContain("Adjust text while reading", cut.Markup);
            Assert.DoesNotContain("Choose tracks in the player", cut.Markup);
        });
    }

    private static VideoPlaybackOptionsDto WithBrowserChoices() => new()
    {
        Options =
        [
            new VideoOptionDto { Id = VideoOptionIds.VideoQuality, Label = "Video quality", Kind = VideoOptionKinds.Choice, Scope = VideoOptionScopes.Profile, Value = "Auto", DefaultValue = "Auto", Choices = [new VideoOptionChoiceDto { Value = "Auto", Label = "Automatic" }] },
            new VideoOptionDto { Id = VideoOptionIds.MaxResolution, Label = "Maximum resolution", Kind = VideoOptionKinds.Choice, Scope = VideoOptionScopes.Device, Value = "auto", DefaultValue = "auto", Choices = [new VideoOptionChoiceDto { Value = "auto", Label = "Automatic" }] },
            new VideoOptionDto { Id = VideoOptionIds.HardwareDecoding, Label = "Hardware decoding", Kind = VideoOptionKinds.Toggle, Scope = VideoOptionScopes.Device, Value = "on", DefaultValue = "on" },
            new VideoOptionDto { Id = VideoOptionIds.SurroundSound, Label = "Surround sound", Kind = VideoOptionKinds.Toggle, Scope = VideoOptionScopes.Device, Value = "on", DefaultValue = "on" },
            new VideoOptionDto { Id = VideoOptionIds.DeviceAbilities, Label = "What this device can play", Kind = VideoOptionKinds.Summary, Scope = VideoOptionScopes.Device, Value = "Plays H.264" },
            new VideoOptionDto { Id = VideoOptionIds.CheckAgain, Label = "Check again", Kind = VideoOptionKinds.Action, Scope = VideoOptionScopes.Device },
        ],
    };

    [Fact]
    public void OwnProfile_ShowsTheThreeChoicesForThisBrowserUnderOnThisDevice()
    {
        _videoOptions = WithBrowserChoices();
        var cut = Render<PlaybackSettingsPage>();

        cut.WaitForAssertion(() =>
        {
            var group = cut.Find("[data-playback-section='on-this-device']");
            Assert.Contains("On this device", group.TextContent, StringComparison.Ordinal);
            Assert.Equal(
                [VideoOptionIds.MaxResolution, VideoOptionIds.HardwareDecoding, VideoOptionIds.SurroundSound, VideoOptionIds.DeviceAbilities, VideoOptionIds.CheckAgain],
                group.QuerySelectorAll("[data-video-option]").Select(row => row.GetAttribute("data-video-option")));
            Assert.Contains("What this device can play", group.TextContent, StringComparison.Ordinal);
            Assert.Contains("Check again", group.TextContent, StringComparison.Ordinal);
            // The person's own rows stay in their own group.
            Assert.DoesNotContain("Maximum resolution", cut.Find("#video-quality").TextContent, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void AnotherProfilesPreferences_DoNotShowTheChoicesAboutThisBrowser()
    {
        _videoOptions = WithBrowserChoices();
        var cut = Render<PlaybackSettingsPage>(parameters => parameters.Add(page => page.ProfileId, OtherId));

        cut.WaitForAssertion(() => Assert.Contains("Resume where you left off", cut.Markup));
        Assert.Empty(cut.FindAll("[data-playback-section='on-this-device']"));
        Assert.DoesNotContain("On this device", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Maximum resolution", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Spoilers_OwnProfile_OffersUpToWhereIAmFirstAndSelectedByDefault()
    {
        var cut = Render<PlaybackSettingsPage>();

        cut.WaitForAssertion(() =>
        {
            var row = cut.Find("[data-spoiler-level]");
            Assert.Contains("Spoilers", cut.Markup);
            var buttons = row.QuerySelectorAll(".app-segmented-control__item");
            Assert.Equal(new[] { "Up to where I am", "Everything" }, buttons.Select(button => button.TextContent.Trim()).ToArray());
            Assert.Equal("true", buttons[0].GetAttribute("aria-pressed"));
            Assert.Equal("false", buttons[1].GetAttribute("aria-pressed"));
        });
    }

    [Fact]
    public void Spoilers_ChoosingEverything_SavesThroughTheOwnSpoilerActionAndLeavesThePlaybackSaveAlone()
    {
        var cut = Render<PlaybackSettingsPage>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-spoiler-level]")));

        cut.FindAll("[data-spoiler-level] .app-segmented-control__item").Single(button => button.TextContent.Trim() == "Everything").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal([(ActiveId, "everything")], _spoilerSaves);
            Assert.Equal("true", cut.FindAll("[data-spoiler-level] .app-segmented-control__item")[1].GetAttribute("aria-pressed"));
            Assert.Equal("everything", _accessor.Last!.General.SpoilerLevel);
        });
        Assert.DoesNotContain(_apiCalls, call => call.Call == "put");
    }

    [Fact]
    public void Spoilers_WhenTheEngineRefuses_ShowsTheErrorAndKeepsTheOldChoice()
    {
        _spoilerSaveFails = true;
        var cut = Render<PlaybackSettingsPage>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-spoiler-level]")));

        cut.FindAll("[data-spoiler-level] .app-segmented-control__item").Single(button => button.TextContent.Trim() == "Everything").Click();

        cut.WaitForAssertion(() => Assert.Contains("The spoiler setting could not be saved.", cut.Markup));
        Assert.Equal("true", cut.FindAll("[data-spoiler-level] .app-segmented-control__item")[0].GetAttribute("aria-pressed"));
        // Told once, in place, as an alert; never again as a pop-up notice.
        Assert.Single(cut.FindAll(".tl-alert-error"));
    }

    [Fact]
    public void Spoilers_AreNotOfferedWhenAnAdministratorEditsAnotherProfile()
    {
        var cut = Render<PlaybackSettingsPage>(parameters => parameters.Add(page => page.ProfileId, OtherId));

        cut.WaitForAssertion(() => Assert.Contains("How Mira watches.", cut.Markup));
        Assert.Empty(cut.FindAll("[data-spoiler-level]"));
        Assert.Equal(3, cut.FindAll(".app-settings-group").Count);
    }

    [Fact]
    public void OwnProfile_ReadsAndSavesThroughTheAccessorPath()
    {
        var cut = Render<PlaybackSettingsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Resume where you left off", cut.Markup));

        cut.Find("input[aria-label='Resume where you left off']").Change(false);

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(1, _accessor.GetCalls);
            Assert.Equal(1, _accessor.UpdateCalls);
            Assert.False(_accessor.Last!.General.ResumePlayback);
            Assert.Contains((ActiveId, "put"), _apiCalls);
        });
    }

    [Fact]
    public void OtherProfile_UsesProfileIdClientCallsAndLeavesTheAccessorAlone()
    {
        var cut = Render<PlaybackSettingsPage>(parameters => parameters.Add(page => page.ProfileId, OtherId));
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("How Mira watches.", cut.Markup);
            Assert.Contains("/settings/household/" + OtherId, cut.Markup);
        });

        cut.Find("input[aria-label='Resume where you left off']").Change(false);

        cut.WaitForAssertion(() =>
        {
            Assert.Contains((OtherId, "get"), _apiCalls);
            Assert.Contains((OtherId, "put"), _apiCalls);
            Assert.DoesNotContain(_apiCalls, call => call.Profile == ActiveId);
            Assert.Equal(0, _accessor.GetCalls);
            Assert.Equal(0, _accessor.UpdateCalls);
        });
    }

    [Fact]
    public void OtherProfile_ThatTheEngineRefusesShowsAMessageAndNoControls()
    {
        _otherSettings = null;

        var cut = Render<PlaybackSettingsPage>(parameters => parameters.Add(page => page.ProfileId, OtherId));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("You can't change this person's settings.", cut.Markup);
            Assert.Empty(cut.FindAll("input"));
        });
    }

    [Fact]
    public void SubtitlesGroup_IsTheSubtitlesAnchorWithFiveSelectsAndNoAppearanceRows()
    {
        var cut = Render<PlaybackSettingsPage>();

        cut.WaitForAssertion(() =>
        {
            var group = cut.Find("#subtitles");
            Assert.Contains("Subtitles &amp; audio", group.InnerHtml);
            Assert.Equal(new[] { "Audio language", "Subtitle language", "Second subtitle language", "Lyrics language", "Show subtitles" },
                SubtitleSelects(cut).Select(select => (string)select.Instance.AdditionalAttributes!["aria-label"]).ToArray());
            Assert.Contains("Auto (only when audio is not my language)", group.InnerHtml);
            Assert.DoesNotContain("Position", group.InnerHtml);
            Assert.DoesNotContain("Style", group.InnerHtml);
        });
    }

    [Fact]
    public async Task LanguageAndShowSubtitlesSelects_SaveTheDisplayNameAndTheEngineValues()
    {
        var cut = Render<PlaybackSettingsPage>();
        cut.WaitForAssertion(() => Assert.Equal(5, SubtitleSelects(cut).Count));

        await cut.InvokeAsync(() => SelectNamed(cut, "Audio language").Instance.ValueChanged.InvokeAsync("Japanese"));
        await cut.InvokeAsync(() => SelectNamed(cut, "Subtitle language").Instance.ValueChanged.InvokeAsync("Spanish"));
        await cut.InvokeAsync(() => SelectNamed(cut, "Show subtitles").Instance.ValueChanged.InvokeAsync(PlaybackPreferenceValues.Never));

        cut.WaitForAssertion(() =>
        {
            var last = _accessor.Last!.Subtitles;
            Assert.Equal("Japanese", last.AudioLanguage);
            Assert.Equal("Spanish", last.DefaultSubtitleLanguage);
            Assert.Equal(PlaybackPreferenceValues.Never, last.ForcedSubtitlesMode);
        });
    }

    [Fact]
    public async Task OtherProfile_SavesSubtitleChoicesThroughTheProfileIdClientCall()
    {
        var cut = Render<PlaybackSettingsPage>(parameters => parameters.Add(page => page.ProfileId, OtherId));
        cut.WaitForAssertion(() => Assert.Contains("How Mira watches.", cut.Markup));

        await cut.InvokeAsync(() => SelectNamed(cut, "Show subtitles").Instance.ValueChanged.InvokeAsync(PlaybackPreferenceValues.Always));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains((OtherId, "put"), _apiCalls);
            Assert.DoesNotContain(_apiCalls, call => call.Profile == ActiveId);
            Assert.Equal(PlaybackPreferenceValues.Always, _saved.Last().Subtitles.ForcedSubtitlesMode);
            Assert.Equal(0, _accessor.GetCalls);
            Assert.Equal(0, _accessor.UpdateCalls);
        });
    }

    [Fact]
    public void SavedLanguageOutsideTheCommonList_IsStillOffered()
    {
        _accessor.Settings.Subtitles.DefaultSubtitleLanguage = "Klingon";

        var cut = Render<PlaybackSettingsPage>();

        cut.WaitForAssertion(() => Assert.Contains("Klingon", SelectNamed(cut, "Subtitle language").Markup));
    }

    [Fact]
    public void SubtitlesFragment_ScrollsTheGroupIntoViewOnceItHasLoaded()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("/settings/playback#subtitles");

        Render<PlaybackSettingsPage>();

        JSInterop.VerifyInvoke("tuvimaEditorScrollTo");
    }

    [Fact]
    public void OwnProfile_WhenTheEngineCannotBeReached_ShowsRetryAndNoControlsAndNeverSavesDefaults()
    {
        _accessor.Unavailable = true;

        var cut = Render<PlaybackSettingsPage>();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Playback settings could not be loaded.", cut.Markup);
            Assert.NotEmpty(cut.FindAll(".app-error-state__retry"));
            Assert.Empty(cut.FindAll("input"));
            Assert.Empty(cut.FindAll(".app-settings-group"));
        });
        Assert.DoesNotContain(_apiCalls, call => call.Call == "put");

        _accessor.Unavailable = false;
        cut.Find(".app-error-state__retry").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll(".app-error-state"));
            Assert.Contains("Resume where you left off", cut.Markup);
        });
    }

    [Fact]
    public void Save_MergesOnlyTheChangedFieldIntoTheCurrentSettings()
    {
        var cut = Render<PlaybackSettingsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Resume where you left off", cut.Markup));
        // Another tab changed these fields after this page opened.
        _remote!.General.ResumePlayback = false;
        _remote.Subtitles.AudioLanguage = "Japanese";
        _remote.Listening.SkipBackSeconds = 30;

        cut.Find("input[aria-label='Resume where you left off']").Change(false);

        cut.WaitForAssertion(() =>
        {
            var saved = _saved.Last();
            Assert.False(saved.General.ResumePlayback);
            Assert.False(saved.General.ResumePlayback);
            Assert.Equal("Japanese", saved.Subtitles.AudioLanguage);
            Assert.Equal(30, saved.Listening.SkipBackSeconds);
        });
    }

    [Fact]
    public void OtherProfile_Save_MergesOnlyTheChangedFieldIntoTheCurrentSettings()
    {
        var cut = Render<PlaybackSettingsPage>(parameters => parameters.Add(page => page.ProfileId, OtherId));
        cut.WaitForAssertion(() => Assert.Contains("How Mira watches.", cut.Markup));
        _otherSettings!.General.ResumePlayback = false;

        cut.Find("input[aria-label='Resume where you left off']").Change(false);

        cut.WaitForAssertion(() =>
        {
            Assert.Contains((OtherId, "put"), _apiCalls);
            Assert.False(_saved.Last().General.ResumePlayback);
            Assert.False(_saved.Last().General.ResumePlayback);
        });
    }

    [Fact]
    public void Save_WhenTheCurrentSettingsCannotBeReRead_ShowsTheErrorAndSavesNothing()
    {
        var cut = Render<PlaybackSettingsPage>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("input")));
        _remote = null;

        cut.Find("input[aria-label='Resume where you left off']").Change(false);

        cut.WaitForAssertion(() => Assert.Contains("Playback settings could not be saved.", cut.Markup));
        Assert.DoesNotContain(_apiCalls, call => call.Call == "put");
        Assert.Equal(0, _accessor.UpdateCalls);
    }

    // What the Engine holds for each profile. Reads return a copy and writes replace it, as over HTTP.
    private static UserPlaybackSettingsDto? Copy(UserPlaybackSettingsDto? source) => source is null
        ? null
        : JsonSerializer.Deserialize<UserPlaybackSettingsDto>(JsonSerializer.Serialize(source, MediaEngineJson.Web), MediaEngineJson.Web);

    private void Store(Guid id, UserPlaybackSettingsDto settings)
    {
        _saved.Add(settings);
        if (id == OtherId)
        {
            _otherSettings = settings;
        }
        else
        {
            _remote = settings;
        }
    }

    private static IRenderedComponent<AppSelect> SelectNamed(IRenderedComponent<PlaybackSettingsPage> cut, string label) =>
        cut.FindComponents<AppSelect>().Single(select => (string)select.Instance.AdditionalAttributes!["aria-label"] == label);

    [Fact]
    public void Load_WhenTheEngineCallThrows_LogsTheFailureAndShowsTheErrorWithNoControls()
    {
        _accessor.Throws = true;

        var cut = Render<PlaybackSettingsPage>();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Playback settings could not be loaded.", cut.Markup);
            Assert.Empty(cut.FindAll("input"));
        });
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Exception is HttpRequestException);
    }

    [Fact]
    public void Skipping_OwnProfile_ShowsTheEngineServedRowsInTheirOwnSection()
    {
        var cut = Render<PlaybackSettingsPage>();

        cut.WaitForAssertion(() =>
        {
            var section = cut.Find("[data-playback-section='skipping']");
            Assert.Contains("Intros", section.TextContent, StringComparison.Ordinal);
            Assert.Equal(["ask"], section.QuerySelectorAll("[data-video-option='auto_skip_intro'] select").Select(select => select.GetAttribute("value")!).ToArray());
            Assert.Equal(["10", "15", "30", "60"], section.QuerySelectorAll("[data-video-option='skip_forward_seconds'] option").Select(option => option.GetAttribute("value")!).ToArray());
        });
    }

    [Fact]
    public void Skipping_ChoosingAutoSkipForIntros_SavesThatOneChoiceThroughTheEngine()
    {
        var cut = Render<PlaybackSettingsPage>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-video-option='auto_skip_intro'] select")));

        cut.Find("[data-video-option='auto_skip_intro'] select").Change("auto");

        cut.WaitForAssertion(() => Assert.Equal([("auto_skip_intro", "auto")], _conveniencesSaved));
    }

    /// <summary>The selects of the Subtitles and audio group; the skipping rows above it are the Engine-served list, drawn by their own panel.</summary>
    private static IReadOnlyList<IRenderedComponent<AppSelect>> SubtitleSelects(IRenderedComponent<PlaybackSettingsPage> cut) =>
        [.. cut.FindComponents<AppSelect>().Where(select => select.Instance.AdditionalAttributes?.ContainsKey("aria-label") == true
            && (string)select.Instance.AdditionalAttributes["aria-label"] is not ("Intros" or "Skip back" or "Skip forward"))];

    private static VideoPlaybackOptionsDto ConveniencesList(string introMode) => new()
    {
        Title = "Skipping and skip lengths",
        Options =
        [
            ConveniencesRow("auto_skip_intro", "Intros", introMode, ["off", "ask", "auto"]),
            ConveniencesRow("skip_back_seconds", "Skip back", "10", ["5", "10", "15", "30"]),
            ConveniencesRow("skip_forward_seconds", "Skip forward", "30", ["10", "15", "30", "60"]),
        ],
    };

    private static VideoOptionDto ConveniencesRow(string id, string label, string value, string[] choices) => new()
    {
        Id = id,
        Label = label,
        Kind = VideoOptionKinds.Choice,
        Scope = VideoOptionScopes.Profile,
        Value = value,
        DefaultValue = value,
        Choices = [.. choices.Select(choice => new VideoOptionChoiceDto { Value = choice, Label = choice })],
    };

    [Fact]
    public void Save_WhenTheEngineCallThrows_LogsTheFailureAndShowsTheError()
    {
        var cut = Render<PlaybackSettingsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Resume where you left off", cut.Markup));
        _putThrows = true;

        cut.Find("input[aria-label='Resume where you left off']").Change(false);

        cut.WaitForAssertion(() => Assert.Contains("Playback settings could not be saved.", cut.Markup));
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Exception is HttpRequestException);
        Assert.Single(cut.FindAll(".tl-alert-error"));
    }

    [Fact]
    public void Save_WhenItWorks_ShowsNoAlertAndNoNotice_BecauseTheSwitchAlreadyShowsTheNewChoice()
    {
        var cut = Render<PlaybackSettingsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Resume where you left off", cut.Markup));

        cut.Find("input[aria-label='Resume where you left off']").Change(false);

        cut.WaitForAssertion(() => Assert.False(_saved.Last().General.ResumePlayback));
        Assert.Empty(cut.FindAll(".tl-alert-error"));
    }

    [Fact]
    public void OtherProfile_Save_WhenTheCurrentSettingsBelongToAnotherProfile_SavesNothingAndStartsAgain()
    {
        var cut = Render<PlaybackSettingsPage>(parameters => parameters.Add(page => page.ProfileId, OtherId));
        cut.WaitForAssertion(() => Assert.Contains("How Mira watches.", cut.Markup));
        var readsBefore = _apiCalls.Count(call => call.Call == "get");
        _otherSettings = UserPlaybackSettingsDto.CreateDefaults(Guid.NewGuid());

        cut.Find("input[aria-label='Resume where you left off']").Change(false);

        cut.WaitForAssertion(() =>
        {
            // One read to merge into, one to start again; the second is refused because it is not Mira's either.
            Assert.True(_apiCalls.Count(call => call.Call == "get") >= readsBefore + 2);
            Assert.Contains("Playback settings could not be loaded.", cut.Markup);
        });
        Assert.DoesNotContain(_apiCalls, call => call.Call == "put");
    }

    private sealed class CountingAccessor(UserPlaybackSettingsDto settings) : IUserPlaybackPreferencesAccessor
    {
        public UserPlaybackSettingsDto Settings => settings;
        public int GetCalls { get; private set; }
        public int UpdateCalls { get; private set; }
        public UserPlaybackSettingsDto? Last { get; private set; }
        public Guid? ActiveProfileId => settings.ProfileId;

        /// <summary>When set, the accessor answers null, as it does when the Engine cannot be reached.</summary>
        public bool Unavailable { get; set; }
        public bool Throws { get; set; }

        public Task<UserPlaybackSettingsDto?> GetAsync(CancellationToken ct = default)
        {
            GetCalls++;
            if (Throws)
            {
                throw new HttpRequestException("The Engine dropped the connection.");
            }

            return Task.FromResult<UserPlaybackSettingsDto?>(Unavailable ? null : settings);
        }

        public void UpdateCache(UserPlaybackSettingsDto next)
        {
            UpdateCalls++;
            Last = next;
        }

        public void Invalidate() { }
    }

    private sealed class ProfileAuthentication(Guid profileId) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("tuvima:active_profile_id", profileId.ToString("D"))], "test"))));
    }
}
