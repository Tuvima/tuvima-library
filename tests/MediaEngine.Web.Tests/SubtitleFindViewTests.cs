using Bunit;
using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Components.Player;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>
/// Video player follow-ups D9 to D12 and review mock-ups D7: Find subtitles is the shared pick-a-result window (search box filled in with the title and
/// year, best match first and selected, Use this), searched once as it opens in the profile's language, with a plain sentence for every outcome
/// written by the Dashboard. The Engine is a hand-written stub that records every call.
/// </summary>
public sealed class SubtitleFindViewTests : AsyncBunitContext
{
    private static readonly Guid Asset = Guid.NewGuid();
    private readonly List<(string Kind, string? Language, string? Query)> _searches = [];
    private readonly List<ChooseTextTrackAlternativeRequest> _chosen = [];
    private readonly List<Guid> _markedWrong = [];
    private readonly List<Guid?> _tracksChanged = [];
    private readonly List<string> _previewed = [];
    private TextTrackAlternativeDto? _previewAnswer;

    public SubtitleFindViewTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddNativeUiServices();
        Services.AddSingleton(new PlaybackTransientToolCoordinator());
        Render<AppPopoverHost>();
    }

    private static TextTrackAlternativeDto Item(string id, bool current = false, double confidence = 0.93, bool hearingImpaired = false, string release = "The.Long.Way.Home.2019.1080p.BluRay.x264") =>
        new()
        {
            provider = "subdl",
            provider_name = "SubDL",
            source_id = id,
            language = "en",
            is_timed = true,
            confidence = confidence,
            is_hearing_impaired = hearingImpaired,
            release_name = release,
            is_current = current,
        };

    private static TextTrackAlternativesResponse Found(params TextTrackAlternativeDto[] items) =>
        new() { asset_id = Asset, kind = "Subtitles", status = "Found", source_name = "SubDL", language = "en", items = items };

    private static TextTrackAlternativesResponse Status(string status, string? source = "SubDL") =>
        new() { asset_id = Asset, kind = "Subtitles", status = status, source_name = source, message = "an internal sentence the view must never show" };

    private IEngineApiClient Api(Func<TextTrackAlternativesResponse?> answer) => EngineApiClientStub.Create(stub =>
    {
        stub.SetHandler(nameof(IEngineApiClient.GetTextTrackAlternativesAsync), args =>
        {
            _searches.Add(((string)args![1]!, (string?)args[3], (string?)args[4]));
            return Task.FromResult(answer());
        });
        stub.SetHandler(nameof(IEngineApiClient.GetTextTrackAlternativePreviewAsync), args =>
        {
            _previewed.Add((string)args![3]!);
            return Task.FromResult<TextTrackAlternativePreviewResponse?>(_previewAnswer is null
                ? new() { asset_id = Asset, status = "Unavailable" }
                : new() { asset_id = Asset, status = "Found", item = _previewAnswer });
        });
        stub.SetHandler(nameof(IEngineApiClient.ChooseTextTrackAlternativeAsync), args =>
        {
            _chosen.Add((ChooseTextTrackAlternativeRequest)args![1]!);
            return Task.FromResult<TextTrackChoiceResponse?>(new() { asset_id = Asset, status = "Updated", track_id = Guid.Parse("11111111-1111-1111-1111-111111111111") });
        });
        stub.SetHandler(nameof(IEngineApiClient.MarkTextTrackWrongAsync), args =>
        {
            _markedWrong.Add((Guid)args![1]!);
            return Task.FromResult<TextTrackChoiceResponse?>(new() { asset_id = Asset, status = "Updated" });
        });
    });

    private SubtitleFindPresenter Presenter(IEngineApiClient api, TimeSpan? wait = null)
    {
        var presenter = new SubtitleFindPresenter(api, wait) { TracksChanged = id => { _tracksChanged.Add(id); return Task.CompletedTask; } };
        presenter.Bind(Asset);
        return presenter;
    }

    private async Task<IRenderedComponent<AudioSubtitlesPanel>> OpenFindAsync(
        SubtitleFindPresenter presenter,
        bool administrator = false,
        bool episode = false,
        bool noSource = false,
        SubtitleLanguageSettingsDto? look = null,
        string searchText = "Ferrari 2023")
    {
        var cut = Render<AudioSubtitlesPanel>(parameters => parameters
            .Add(p => p.Find, presenter)
            .Add(p => p.IsAdministrator, administrator)
            .Add(p => p.IsEpisode, episode)
            .Add(p => p.NoSubtitleSource, noSource)
            .Add(p => p.Look, look)
            .Add(p => p.FindSearchText, searchText)
            .Add(p => p.FindCoverUrl, "/engine-image/stream/entity/work/11111111-1111-1111-1111-111111111111/cover?size=m"));
        var panel = cut.FindComponent<PlaybackPanel>();
        await cut.InvokeAsync(() => panel.Instance.OpenAsync(true));
        cut.WaitForElement("[data-audio-subtitles]");
        await cut.Find("[data-asa-action='find']").ClickAsync();
        cut.WaitForElement("[data-pick-dialog]");
        return cut;
    }

    private static string Row(string id) => $"[data-pick-result='subdl:{id}']";

    [Fact]
    public async Task FindSubtitles_OpensTheSharedWindow_WithTheTitleAndASearchBoxFilledInWithTitleAndYear()
    {
        var api = Api(() => Found(Item("a")));
        var cut = await OpenFindAsync(Presenter(api));
        cut.WaitForElement("[data-pick-results]");

        Assert.Equal("Find subtitles", cut.Find("dialog h2").TextContent);
        Assert.Equal("Ferrari 2023", cut.Find("[data-pick-box]").GetAttribute("value"));
        Assert.Equal("Search", cut.Find("[data-pick-search]").TextContent.Trim());
        Assert.Equal("portrait", cut.Find("[data-pick-dialog]").GetAttribute("data-pick-cover"));
        Assert.Equal(["Cancel", "Use this"], cut.FindAll("[data-pick-action]").Select(button => button.TextContent.Trim()));
    }

    [Theory]
    [InlineData(0.89, "warn")]
    [InlineData(0.82 + 0.10 + 0.01 - 0.03, "ok")]
    [InlineData(0.90, "ok")]
    [InlineData(0.91, "ok")]
    public async Task ReleaseConfidenceBoundary(double confidence, string tone)
    {
        var cut = await OpenFindAsync(Presenter(Api(() => Found(Item("a", confidence: confidence)))));
        cut.WaitForElement(Row("a") + $" [data-pick-check='{tone}']");
        Assert.Equal(["a"], _previewed);
    }

    [Fact]
    public async Task TheBestMatchIsFirst_WearsTheBestMatchPill_AndStartsSelected()
    {
        var api = Api(() => Found(Item("a"), Item("b", release: "The.Long.Way.Home.2019.2160p.UHD.BluRay.x265"), Item("c", confidence: 0.84, release: "WEB-DL.720p")));
        var cut = await OpenFindAsync(Presenter(api));

        cut.WaitForElement("[data-pick-results]");

        var rows = cut.FindAll("[data-pick-result]");
        Assert.Equal(["subdl:a", "subdl:b", "subdl:c"], rows.Select(row => row.GetAttribute("data-pick-result")));
        Assert.Equal("true", rows[0].GetAttribute("aria-checked"));
        Assert.Contains("is-selected", rows[0].ClassList);
        Assert.Equal(["false", "false"], rows.Skip(1).Select(row => row.GetAttribute("aria-checked")));
        Assert.Single(cut.FindAll("[data-pick-best]"));
        Assert.Equal("Best match", rows[0].QuerySelector("[data-pick-best]")!.TextContent);
        Assert.Equal("WEB-DL.720p", rows[2].QuerySelector(".app-pick-result__title")!.TextContent);
        Assert.Equal("Timing may differ. Words could appear early or late.", rows[2].QuerySelector("[data-pick-check='warn']")!.TextContent);
        Assert.Equal("Made for your file", rows[0].QuerySelector("[data-pick-check='ok']")!.TextContent);
        // A subtitle result does not say which poster it belongs to, so a row has no picture.
        Assert.Empty(rows[0].QuerySelectorAll("img"));
        Assert.Equal("Your choice applies to everyone watching this title.", cut.Find("[data-sfv-note]").TextContent);
    }

    private static TextTrackAlternativeDto WithLines(TextTrackAlternativeDto item, double? film = null, double? endsAt = null, string? check = null, double? difference = null) =>
        item with
        {
            preview_lines =
            [
                new() { at_seconds = 62, text = "Good evening." },
                new() { at_seconds = 65, text = "You are late." },
                new() { at_seconds = 70, text = "Traffic." },
            ],
            item_length_seconds = film,
            ends_at_seconds = endsAt,
            length_check = check,
            length_difference_seconds = difference,
        };

    [Fact]
    public async Task SpeechTimingOverridesReleaseGuessAndHighlightsTheStrongerMeasuredMatch()
    {
        var a = WithLines(Item("a")) with { speech_overlap_percent = 53 };
        var b = WithLines(Item("b")) with { speech_overlap_percent = 87, speech_offset_ms = -1600 };
        var cut = await OpenFindAsync(Presenter(Api(() => Found(a, b))));
        cut.WaitForElement("[data-pick-results]");
        Assert.Contains("53% speech overlap", cut.Find(Row("a") + " [data-pick-check='warn']").TextContent);
        Assert.Contains("87% speech overlap after auto-sync", cut.Find(Row("b") + " [data-pick-check='ok']").TextContent);
        Assert.Single(cut.FindAll(Row("b") + " [data-pick-best]"));
        Assert.Equal("true", cut.Find(Row("a")).GetAttribute("aria-checked"));
    }

    [Fact]
    public async Task TheBestMatchShowsItsFirstLinesWithTimes_AndOtherRowsOfferAPreviewLink()
    {
        var best = WithLines(Item("a"), film: 7200, endsAt: 7000, check: "Fits", difference: -200);
        var cut = await OpenFindAsync(Presenter(Api(() => Found(best, Item("b")))));
        cut.WaitForElement("[data-pick-results]");

        var pane = cut.Find("[data-pick-pane-lines]");
        Assert.Equal(["1:02Good evening.", "1:05You are late.", "1:10Traffic."], pane.QuerySelectorAll(".app-pick-result__line").Select(line => line.TextContent));
        Assert.Equal("Fits the film", cut.Find(Row("a") + " [data-pick-check='ok']:last-child").TextContent);
        Assert.Equal("Preview", cut.Find(Row("b") + " [data-pick-preview]").TextContent);
        Assert.Empty(cut.FindAll(Row("a") + " [data-pick-preview]"));
    }

    [Fact]
    public async Task SelectingAnotherRow_ReadsExactlyThatOneFile_AndFillsInTheTimingCheck()
    {
        _previewAnswer = WithLines(Item("b"), film: 7200, endsAt: 6300, check: "Off", difference: -900);
        var cut = await OpenFindAsync(Presenter(Api(() => Found(WithLines(Item("a")), Item("b"), Item("c")))));
        cut.WaitForElement("[data-pick-results]");

        await cut.Find(Row("b")).ClickAsync();

        cut.WaitForAssertion(() => Assert.Equal("Ends 15 minutes short of the film", cut.Find(Row("b") + " [data-pick-check='warn']:last-child").TextContent));
        Assert.Equal(["b"], _previewed);
        Assert.Equal("Good evening.", cut.Find("[data-pick-pane-lines] .app-pick-result__line").TextContent.Replace("1:02", string.Empty));
        // Selecting the same row again reads nothing more.
        await cut.Find(Row("b")).ClickAsync();
        Assert.Equal(["b"], _previewed);
    }

    [Fact]
    public async Task ClickingASecondRowWhileTheFirstIsStillBeingRead_ReadsThatRowToo()
    {
        var gate = new TaskCompletionSource();
        _previewAnswer = WithLines(Item("x"), film: 7200, endsAt: 7100, check: "Fits", difference: -100);
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetTextTrackAlternativesAsync), _ =>
                Task.FromResult<TextTrackAlternativesResponse?>(Found(WithLines(Item("a")), Item("b"), Item("c"))));
            stub.SetHandler(nameof(IEngineApiClient.GetTextTrackAlternativePreviewAsync), args =>
            {
                var id = (string)args![3]!;
                _previewed.Add(id);
                async Task<TextTrackAlternativePreviewResponse?> Read()
                {
                    if (id == "b")
                    {
                        await gate.Task;
                    }
                    return new() { asset_id = Asset, status = "Found", item = _previewAnswer! with { source_id = id } };
                }
                return Read();
            });
        });
        var cut = await OpenFindAsync(Presenter(api));
        cut.WaitForElement("[data-pick-results]");

        // The first read stays open (its click handler waits for it), so it is started without being awaited.
        var firstClick = cut.Find(Row("b")).ClickAsync();
        await cut.Find(Row("c")).ClickAsync();

        cut.WaitForAssertion(() => Assert.Contains("Good evening.", cut.Find("[data-pick-pane]").TextContent));
        Assert.Equal(["b", "c"], _previewed);
        gate.SetResult();
        await firstClick;
    }

    [Fact]
    public async Task APreviewThatCannotBeRead_SaysSoOnThatRow_AndTheRowCanStillBeUsed()
    {
        _previewAnswer = null;
        var cut = await OpenFindAsync(Presenter(Api(() => Found(WithLines(Item("a")), Item("b")))));
        cut.WaitForElement("[data-pick-results]");

        await cut.Find(Row("b")).ClickAsync();

        cut.WaitForAssertion(() => Assert.Equal("Could not read this one", cut.Find(Row("b") + " [data-pick-preview]").TextContent));
        Assert.False(cut.Find("[data-pick-action='use']").HasAttribute("disabled"));
    }

    [Fact]
    public async Task ASubtitleRowNamesNoSourceAndShowsNoPicture()
    {
        var cut = await OpenFindAsync(Presenter(Api(() => Found(WithLines(Item("a"))))));
        cut.WaitForElement("[data-pick-results]");

        Assert.DoesNotContain("SubDL", cut.Find("[data-pick-results]").TextContent);
        Assert.Empty(cut.FindAll("[data-pick-results] img"));
    }

    [Fact]
    public async Task TheSearchRunsOnceWhenTheWindowOpens_NotWhenThePanelOpens()
    {
        var api = Api(() => Found(Item("a")));
        var presenter = Presenter(api);
        var cut = Render<AudioSubtitlesPanel>(parameters => parameters.Add(p => p.Find, presenter));
        var panel = cut.FindComponent<PlaybackPanel>();
        await cut.InvokeAsync(() => panel.Instance.OpenAsync(true));
        cut.WaitForElement("[data-audio-subtitles]");
        Assert.Empty(_searches);

        await cut.Find("[data-asa-action='find']").ClickAsync();
        cut.WaitForElement("[data-pick-results]");

        Assert.Single(_searches);
        Assert.Equal("subtitles", _searches[0].Kind);
        Assert.Null(_searches[0].Query);
    }

    [Fact]
    public async Task EditingTheBoxAndPressingSearch_AsksTheSourcesAgainWithTheNewText()
    {
        var api = Api(() => Found(Item("a")));
        var cut = await OpenFindAsync(Presenter(api));
        cut.WaitForElement("[data-pick-results]");

        cut.Find("[data-pick-box]").Input("Ferrari 1998");
        await cut.Find("[data-pick-search]").ClickAsync();

        cut.WaitForAssertion(() => Assert.Equal(2, _searches.Count));
        Assert.Null(_searches[0].Query);
        Assert.Equal("Ferrari 1998", _searches[1].Query);
        cut.WaitForElement("[data-pick-results]");
        Assert.Equal("Ferrari 1998", cut.Find("[data-pick-box]").GetAttribute("value"));
    }

    [Fact]
    public async Task ChoosingAResultFromATextSearch_SendsTheSameTextSoTheEngineFindsItAgain()
    {
        var api = Api(() => Found(Item("a"), Item("b")));
        var cut = await OpenFindAsync(Presenter(api));
        cut.WaitForElement("[data-pick-results]");

        cut.Find("[data-pick-box]").Input("Ferrari 1998");
        await cut.Find("[data-pick-search]").ClickAsync();
        cut.WaitForAssertion(() => Assert.Equal(2, _searches.Count));
        cut.WaitForElement("[data-pick-results]");
        await cut.Find(Row("b")).ClickAsync();
        await cut.Find("[data-pick-action='use']").ClickAsync();

        cut.WaitForAssertion(() => Assert.Single(_chosen));
        Assert.Equal("Ferrari 1998", _chosen[0].query);
    }

    [Fact]
    public async Task ChoosingAResultFromTheItemsOwnSearch_SendsNoText()
    {
        var api = Api(() => Found(Item("a"), Item("b")));
        var cut = await OpenFindAsync(Presenter(api));
        cut.WaitForElement("[data-pick-results]");

        await cut.Find(Row("b")).ClickAsync();
        await cut.Find("[data-pick-action='use']").ClickAsync();

        cut.WaitForAssertion(() => Assert.Single(_chosen));
        Assert.Null(_chosen[0].query);
    }

    [Fact]
    public async Task ASourceThatCannotBeSearchedByWords_SaysSoInPlainWords_AndHowToGetBack()
    {
        var api = Api(() => new TextTrackAlternativesResponse { asset_id = Asset, kind = "Subtitles", status = "TextSearchUnsupported", source_name = "SubDL" });
        var cut = await OpenFindAsync(Presenter(api));

        var why = cut.WaitForElement("[data-subtitles-state='TextSearchUnsupported']");

        Assert.Contains("SubDL can only find subtitles for the movie or episode itself, not by words you type.", why.TextContent);
        Assert.Contains("Put the original text back to search for this movie itself.", why.TextContent);
    }

    [Fact]
    public async Task PressingSearchOnABoxThatWasNotEdited_SendsNoText()
    {
        var api = Api(() => Found(Item("a")));
        var cut = await OpenFindAsync(Presenter(api));
        cut.WaitForElement("[data-pick-results]");

        await cut.Find("[data-pick-search]").ClickAsync();

        cut.WaitForAssertion(() => Assert.Equal(2, _searches.Count));
        Assert.Null(_searches[1].Query);
    }

    [Fact]
    public async Task UseThis_ChoosesTheSelectedResult_TellsTheHostTheTracksChanged_AndClosesTheWindow()
    {
        var api = Api(() => Found(Item("a", current: true), Item("b")));
        var cut = await OpenFindAsync(Presenter(api));
        cut.WaitForElement("[data-pick-results]");

        await cut.Find(Row("b")).ClickAsync();
        Assert.Equal("true", cut.Find(Row("b")).GetAttribute("aria-checked"));
        await cut.Find("[data-pick-action='use']").ClickAsync();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-pick-dialog]")));
        var choice = Assert.Single(_chosen);
        Assert.Equal(("subtitles", "subdl", "b", "English"), (choice.kind, choice.provider, choice.source_id, choice.language));
        Assert.Equal([Guid.Parse("11111111-1111-1111-1111-111111111111")], _tracksChanged.Select(id => id!.Value));
    }

    [Fact]
    public async Task TheResultInUse_SaysInUseNow_AndCannotBeChosenAgain()
    {
        var api = Api(() => Found(Item("a", current: true), Item("b")));
        var cut = await OpenFindAsync(Presenter(api));
        cut.WaitForElement("[data-pick-results]");

        Assert.Equal("In use now", cut.Find(Row("a") + " [data-pick-note]").TextContent);
        Assert.True(cut.Find("[data-pick-action='use']").HasAttribute("disabled"));
        Assert.Empty(_chosen);
    }

    [Fact]
    public async Task AFailedDownload_SaysSo_KeepsTheWindowOpen_AndTheListStays()
    {
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetTextTrackAlternativesAsync), _ => Task.FromResult<TextTrackAlternativesResponse?>(Found(Item("a"), Item("b"))));
            stub.SetHandler(nameof(IEngineApiClient.ChooseTextTrackAlternativeAsync), _ => Task.FromResult<TextTrackChoiceResponse?>(new() { status = "Unavailable" }));
        });
        var cut = await OpenFindAsync(Presenter(api));
        cut.WaitForElement("[data-pick-results]");

        await cut.Find(Row("b")).ClickAsync();
        await cut.Find("[data-pick-action='use']").ClickAsync();

        cut.WaitForAssertion(() => Assert.Equal("Could not download this one", cut.Find("[data-pick-problem]").TextContent));
        Assert.Equal("status", cut.Find("[data-pick-problem]").GetAttribute("role"));
        Assert.Equal(2, cut.FindAll("[data-pick-result]").Count);
        Assert.Empty(_tracksChanged);
    }

    [Fact]
    public async Task Cancel_ClosesTheWindowWithoutChoosingAnything()
    {
        var api = Api(() => Found(Item("a"), Item("b")));
        var cut = await OpenFindAsync(Presenter(api));
        cut.WaitForElement("[data-pick-results]");

        await cut.Find("[data-pick-action='cancel']").ClickAsync();

        Assert.Empty(cut.FindAll("[data-pick-dialog]"));
        Assert.Empty(_chosen);
    }

    [Fact]
    public async Task ThisOneIsWrong_MarksTheTrackInUseWrong_ReloadsTheTracks_AndSearchesAgain()
    {
        var current = Guid.NewGuid();
        var api = Api(() => Found(Item("a", current: true), Item("b")));
        var presenter = Presenter(api);
        presenter.CurrentTrackFor = provider => provider == "subdl" ? current : null;
        var cut = await OpenFindAsync(presenter);
        cut.WaitForElement("[data-pick-results]");

        await cut.Find("[data-sfv-action='wrong']").ClickAsync();

        cut.WaitForAssertion(() => Assert.Equal(2, _searches.Count));
        Assert.Equal([current], _markedWrong);
        Assert.Single(_tracksChanged);
    }

    [Fact]
    public async Task TheSearchStartsInTheProfilesPreferredSubtitleLanguage()
    {
        var api = Api(() => Found(Item("a")));
        var look = new SubtitleLanguageSettingsDto { DefaultSubtitleLanguage = "French", AlternateSubtitleLanguages = ["German"] };

        var cut = await OpenFindAsync(Presenter(api), look: look);
        cut.WaitForElement("[data-pick-results]");

        Assert.Equal("French", _searches[0].Language);
        var options = cut.FindAll("[data-sfv-language] option").Select(option => option.TextContent).ToList();
        Assert.Equal(["French", "German"], options.Take(2));
        Assert.Contains("English", options);
        Assert.Equal(options.Count, options.Distinct().Count());
    }

    [Fact]
    public async Task ChangingTheLanguage_SearchesAgainInThatLanguage()
    {
        var api = Api(() => Found(Item("a")));
        var cut = await OpenFindAsync(Presenter(api));
        cut.WaitForElement("[data-pick-results]");

        await cut.Find("[data-sfv-language] select").ChangeAsync(new ChangeEventArgs { Value = "Spanish" });

        cut.WaitForAssertion(() => Assert.Equal(2, _searches.Count));
        Assert.Equal("English", _searches[0].Language);
        Assert.Equal("Spanish", _searches[1].Language);
    }

    [Fact]
    public async Task ASearchThatTakesLong_SaysStillSearching_KeepsTheLanguageChoice_AndThenShowsTheAnswer()
    {
        var gate = new TaskCompletionSource<TextTrackAlternativesResponse?>();
        var api = EngineApiClientStub.Create(stub => stub.SetHandler(nameof(IEngineApiClient.GetTextTrackAlternativesAsync), _ => gate.Task));
        var cut = await OpenFindAsync(Presenter(api, TimeSpan.FromMilliseconds(60)));

        Assert.Equal("Searching…", cut.Find("[data-pick-state='searching']").TextContent);
        cut.WaitForAssertion(() => Assert.Equal("Still searching…", cut.Find("[data-pick-state='searching']").TextContent));
        Assert.NotNull(cut.Find("[data-sfv-language] select"));

        gate.SetResult(Found(Item("a")));
        cut.WaitForElement("[data-pick-results]");
    }

    [Theory]
    [InlineData("NoneFound", false, "No English subtitles were found for this movie.", "Try another language.")]
    [InlineData("NoneFound", true, "No English subtitles were found for this episode.", "Try another language.")]
    [InlineData("NoSourceOn", false, "No subtitle source is switched on.", "")]
    [InlineData("SourceKeyRequired", false, "SubDL did not accept its key.", "")]
    [InlineData("IdentityUnverified", true, "This episode could not be matched for an online search.", "Searching needs the show to be matched and a movie database key switched on.")]
    [InlineData("IdentityUnverified", false, "This movie could not be matched for an online search.", "Searching needs the movie to be matched.")]
    [InlineData("LimitReached", false, "SubDL has reached its limit for now. Try again later.", "")]
    [InlineData("Unavailable", false, "SubDL could not be reached.", "")]
    [InlineData("Blocked", false, "This library never looks anything up online.", "")]
    [InlineData("NotAllowed", false, "Your profile cannot search for subtitles.", "")]
    [InlineData("LanguageUnknown", false, "That language is not supported for subtitle search.", "")]
    public async Task EveryOutcome_ShowsItsOwnSentence_NotTheEnginesMessage(string status, bool episode, string headline, string detail)
    {
        var api = Api(() => Status(status));
        var cut = await OpenFindAsync(Presenter(api), episode: episode);

        var reason = cut.WaitForElement($"[data-subtitles-state='{status}']");

        Assert.Equal("status", reason.GetAttribute("role"));
        Assert.Equal(headline, reason.QuerySelector("b")!.TextContent);
        Assert.Equal(detail, reason.QuerySelector("span")?.TextContent ?? string.Empty);
        Assert.DoesNotContain("internal sentence", cut.Markup);
        Assert.True(cut.Find("[data-pick-action='use']").HasAttribute("disabled"));
    }

    [Fact]
    public async Task AnEngineThatCannotBeReached_SaysTheSearchCouldNotBeCompleted_WithTryAgain()
    {
        var calls = 0;
        var api = Api(() => ++calls == 1 ? null : Found(Item("a")));
        var cut = await OpenFindAsync(Presenter(api));

        var reason = cut.WaitForElement("[data-subtitles-state='Failed']");

        Assert.Equal("The search could not be completed.", reason.QuerySelector("b")!.TextContent);
        await cut.Find("[data-sfv-action='retry']").ClickAsync();
        cut.WaitForElement("[data-pick-results]");
        Assert.Equal(2, _searches.Count);
    }

    [Theory]
    [InlineData("Unavailable", true)]
    [InlineData("LimitReached", false)]
    public async Task OnlyTheUnreachableSourceOffersTryAgain(string status, bool offersRetry)
    {
        var api = Api(() => Status(status));
        var cut = await OpenFindAsync(Presenter(api));

        cut.WaitForElement($"[data-subtitles-state='{status}']");

        Assert.Equal(offersRetry, cut.FindAll("[data-sfv-action='retry']").Count == 1);
    }

    [Theory]
    [InlineData("NoSourceOn", true, true)]
    [InlineData("SourceKeyRequired", true, true)]
    [InlineData("NoSourceOn", false, false)]
    [InlineData("SourceKeyRequired", false, false)]
    [InlineData("NoneFound", true, false)]
    [InlineData("LimitReached", true, false)]
    public async Task AdministratorsGetThePluginsLinkForTheTwoSourceStates_AndNobodyElseDoes(string status, bool administrator, bool linked)
    {
        var api = Api(() => Status(status));
        var cut = await OpenFindAsync(Presenter(api), administrator: administrator);

        cut.WaitForElement($"[data-subtitles-state='{status}']");

        Assert.Equal(linked, cut.FindAll("a[href='/settings/plugins']").Count == 1);
    }

    [Fact]
    public async Task WhenTheOpeningCheckSaysNoSourceIsOn_NothingIsSearched()
    {
        var api = Api(() => Found(Item("a")));
        var cut = await OpenFindAsync(Presenter(api), noSource: true, administrator: true);

        Assert.Equal("No subtitle source is switched on.", cut.Find("[data-subtitles-state='NoSourceOn'] b").TextContent);
        Assert.NotNull(cut.Find("a[href='/settings/plugins']"));
        await cut.Find("[data-pick-search]").ClickAsync();
        Assert.Empty(_searches);
    }
}
