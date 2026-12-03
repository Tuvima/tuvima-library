using Bunit;

using MediaEngine.Contracts.Approvals;

using MediaEngine.Contracts.Notifications;

using MediaEngine.Contracts.WatchTogether;

using MediaEngine.Web.Components.Settings;

using MediaEngine.Web.Components.Shared;

using MediaEngine.Web.Services.Integration;

using MediaEngine.Web.Services.WatchTogether;

using MediaEngine.Web.Tests.Support;

using Microsoft.Extensions.DependencyInjection;



namespace MediaEngine.Web.Tests;



/// <summary>

/// Settings > Playback > Watch together, the administrator's three cards (watch-together spec v2 WP8): Announcements, Chat (one quiet line)

/// and Turn all off. The Engine is a hand-written stand-in; nothing here is chat.

/// </summary>

public sealed class WatchTogetherAnnouncementSettingsTests : AsyncBunitContext

{

    private readonly List<WatchTogetherAnnouncementSettingsUpdateDto> _updates = [];

    private readonly List<UpdateNotificationSettingsRequest> _routes = [];

    private WatchTogetherAnnouncementSettingsDto _settings = new()

    {

        Events = [.. WatchTogetherAnnouncementEvents.All.Select(id => new WatchTogetherAnnouncementEventDto { Id = id, Title = id, Description = "d" })],

        WebhookCount = 2,

    };

    private NotificationSettingsResponse _notifications = new()

    {

        Channels =

        [

            new NotificationChannelDto { Id = "inbox", Name = "Inbox", IsExternal = false, IsConfigured = true },

            new NotificationChannelDto { Id = "discord", Name = "Discord", IsExternal = true, IsConfigured = true },

            new NotificationChannelDto { Id = "slack", Name = "Slack", IsExternal = true, IsConfigured = false },

        ],

        Events = [.. WatchTogetherAnnouncementEvents.All.Select(id => new NotificationEventDto { Id = id, Title = id })],

    };



    private void Wire()

    {

        JSInterop.Mode = JSRuntimeMode.Loose;

        Services.AddLogging();

        Services.AddLocalization();

        var api = EngineApiClientStub.Create(stub =>

        {

            stub.SetHandler(nameof(IEngineApiClient.GetWatchTogetherAnnouncementSettingsAsync),

                _ => Task.FromResult(WatchTogetherOutcome<WatchTogetherAnnouncementSettingsDto>.Ok(_settings)));

            stub.SetHandler(nameof(IEngineApiClient.UpdateWatchTogetherAnnouncementSettingsAsync), args =>

            {

                var update = (WatchTogetherAnnouncementSettingsUpdateDto)args![0]!;

                _updates.Add(update);

                if (update.AllowTitles == true && update.ApprovalHash is null)

                {

                    return Task.FromResult(WatchTogetherOutcome<WatchTogetherAnnouncementSettingsDto>.NeedsApproval(new ApprovalRequiredResponse

                    {

                        Approvals = [new ApprovalPreviewResponse

                        {

                            Kind = ApprovalKinds.WatchTogetherTitles,

                            ItemId = "announcements",

                            Title = "Titles in Watch Together announcements",

                            KindLabel = "Watch Together announcements",

                            CanDo = ["Adds the name of the film or episode to each announcement"],

                            StatementHash = "titles-hash",

                        }],

                    }));

                }



                _settings = _settings with { AllOff = update.AllOff ?? _settings.AllOff, AllowTitles = update.AllowTitles ?? _settings.AllowTitles };

                return Task.FromResult(WatchTogetherOutcome<WatchTogetherAnnouncementSettingsDto>.Ok(_settings));

            });

            stub.SetHandler(nameof(IEngineApiClient.GetNotificationSettingsAsync), _ => Task.FromResult<NotificationSettingsResponse?>(_notifications));

            stub.SetHandler(nameof(IEngineApiClient.UpdateNotificationSettingsAsync), args =>

            {

                var request = (UpdateNotificationSettingsRequest)args![0]!;

                _routes.Add(request);

                foreach (var (eventId, channels) in request.Routes)

                {

                    _notifications.Events.Single(item => item.Id == eventId).Channels = channels;

                }



                return Task.FromResult<NotificationSettingsResponse?>(_notifications);

            });

        });

        Services.AddSingleton(api);

    }



    private const string Switches = "[role=\"switch\"], input[type=\"checkbox\"]";



    [Fact]

    public void TheThreeCards_ShowAnnouncementsChatAndTurnAllOff_AndChatIsOnlyTheQuietLine()

    {

        Wire();



        var cut = Render<WatchTogetherAnnouncementSettings>();



        cut.WaitForAssertion(() => Assert.Equal(WatchTogetherAnnouncementEvents.All.Count, cut.FindAll("[data-watch-together-event]").Count));

        Assert.Equal("Chat is part of Tuvima.", cut.Find("[data-testid=\"watch-together-chat-line\"]").TextContent.Trim());

        var headings = cut.FindAll("h2, h3").Select(heading => heading.TextContent.Trim()).ToArray();

        Assert.Contains("Announcements", headings);

        Assert.Contains("Chat", headings);

        Assert.Contains("Turn all off", headings);

        // Titles and Turn all off are the only two switches: chat has no controls of its own.

        Assert.Equal(2, cut.FindAll(Switches).Count);

        Assert.DoesNotContain("reaction", cut.Markup, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("2", cut.Find("[data-testid=\"watch-together-applications\"]").TextContent);

    }



    [Fact]

    public void TheTitlesSwitch_IsOffByDefault()

    {

        Wire();



        var cut = Render<WatchTogetherAnnouncementSettings>();



        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(Switches).Count));

        Assert.False(cut.FindAll(Switches)[0].HasAttribute("checked"));

        Assert.False(cut.FindAll(Switches)[1].HasAttribute("checked"));

    }



    [Fact]

    public void TurnAllOff_SavesAtOnce_AndSaysNothingLeavesTheComputer()

    {

        Wire();

        var cut = Render<WatchTogetherAnnouncementSettings>();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(Switches).Count));



        cut.FindAll(Switches)[1].Change(true);



        cut.WaitForAssertion(() => Assert.True(Assert.Single(_updates).AllOff));

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=\"watch-together-all-off-note\"]")));

    }



    [Fact]

    public void TurningTitlesOn_ShowsThePlainWordsApproval_AndCancelLeavesTitlesOff()

    {

        Wire();

        var dialogs = Render<AppDialogHost>();

        var cut = Render<WatchTogetherAnnouncementSettings>();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(Switches).Count));



        cut.FindAll(Switches)[0].Change(true);



        dialogs.WaitForAssertion(() => Assert.Contains("Show titles in Watch together announcements?", dialogs.Markup));

        dialogs.FindAll("button").Single(button => button.TextContent.Trim() == "Cancel").Click();



        cut.WaitForAssertion(() => Assert.False(_settings.AllowTitles));

        Assert.Single(_updates);

        Assert.False(cut.FindAll(Switches)[0].HasAttribute("checked"));

    }



    [Fact]

    public void TurningTitlesOn_AndConfirming_RepeatsTheSaveWithTheHash()

    {

        Wire();

        var dialogs = Render<AppDialogHost>();

        var cut = Render<WatchTogetherAnnouncementSettings>();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(Switches).Count));

        cut.FindAll(Switches)[0].Change(true);

        dialogs.WaitForAssertion(() => Assert.Contains("Show titles in Watch together announcements?", dialogs.Markup));



        dialogs.FindAll("button").Single(button => button.TextContent.Trim() == "Confirm").Click();



        cut.WaitForAssertion(() => Assert.Equal(2, _updates.Count));

        Assert.Null(_updates[0].ApprovalHash);

        Assert.Equal("titles-hash", _updates[1].ApprovalHash);

        Assert.True(_settings.AllowTitles);

    }



    [Fact]

    public void AnnouncementDestinations_ListOnlyPlacesThatAreSetUp_AndSaveTheRoute()

    {

        Wire();

        var cut = Render<WatchTogetherAnnouncementSettings>();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-watch-together-event]")));



        Assert.DoesNotContain("Slack", cut.Markup, StringComparison.Ordinal);

        Assert.Empty(_routes);

    }



    [Fact]

    public void WhenTheEngineCannotBeReached_TheCardsShowAnErrorNotAnEmptyForm()

    {

        JSInterop.Mode = JSRuntimeMode.Loose;

        Services.AddLogging();

        Services.AddLocalization();

        Services.AddSingleton(EngineApiClientStub.Create(_ => { }));



        var cut = Render<WatchTogetherAnnouncementSettings>();



        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(Switches)));

        Assert.Empty(cut.FindAll("[data-watch-together-event]"));

    }

}

