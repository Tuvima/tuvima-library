using Bunit;
using Bunit.TestDoubles;
using MediaEngine.Contracts.Playback;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Web.Components.Navigation;
using MediaEngine.Web.Components.Player;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Services.Ui;
using MediaEngine.Web.Services.WatchTogether;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>
/// What a person sees of Watch together: the small strip over the picture, the one window, the invitation card and the two profile switches.
/// The Engine and its live channel are hand-written stand-ins; no chat, reactions or Social exist here.
/// </summary>
public sealed class WatchTogetherComponentTests : AsyncBunitContext
{
    private static readonly Guid Me = Guid.Parse("00000000-0000-0000-0000-0000000000aa");
    private static readonly Guid Maya = Guid.Parse("00000000-0000-0000-0000-0000000000bb");
    private static readonly Guid Sam = Guid.Parse("00000000-0000-0000-0000-0000000000cc");
    private static readonly Guid Asset = Guid.Parse("00000000-0000-0000-0000-000000000a01");
    private static readonly Guid Work = Guid.Parse("00000000-0000-0000-0000-000000000b01");
    private static readonly Guid RoomId = Guid.Parse("00000000-0000-0000-0000-00000000c001");
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    private readonly FakeLive _live = new();
    private readonly ManualClock _clock = new();
    private readonly List<WatchTogetherStartRequestDto> _starts = [];
    private readonly List<WatchTogetherSettingsUpdateDto> _settingsSaved = [];
    private readonly List<(int? Height, int? People)> _estimates = [];
    private readonly List<Guid> _left = [];
    private readonly List<Guid> _joined = [];
    private IReadOnlyList<WatchTogetherRefusedInviteDto> _refused = [];
    private bool _awayOn = true;
    private bool _kidsProfile;
    private WatchTogetherState _state = default!;
    private readonly SessionWatchTogetherChatNoticeStore _notices = new();

    private static WatchTogetherSessionDto Room(long version = 1) => new()
    {
        SessionId = RoomId,
        AssetId = Asset,
        WorkId = Work,
        Version = version,
        Members =
        [
            new() { ProfileId = Me, DisplayName = "Me", IsHost = true },
            new() { ProfileId = Maya, DisplayName = "Maya", IsBehind = true },
        ],
    };

    private void Wire(bool administrator = true)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddSingleton(TestSessions.For(kids: false, administrator: administrator));
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetWatchTogetherInviteesAsync), _ =>
                Task.FromResult(WatchTogetherOutcome<WatchTogetherInviteeListDto>.Ok(new()
                {
                    AwayAccessOn = _awayOn,
                    Invitees =
                    [
                        new() { ProfileId = Maya, DisplayName = "Maya", IsOnline = true, AwayReady = true },
                        new() { ProfileId = Sam, DisplayName = "Sam", IsOnline = false, AwayReady = false },
                    ],
                })));
            stub.SetHandler(nameof(IEngineApiClient.GetWatchTogetherEstimateAsync), args =>
            {
                _estimates.Add(((int?)args![0], (int?)args[1]));
                return Task.FromResult(WatchTogetherOutcome<WatchTogetherBandwidthEstimateDto>.Ok(new()
                {
                    PerPersonText = "About 4 Mbps each",
                    TotalText = "About 8 Mbps in all",
                }));
            });
            stub.SetHandler(nameof(IEngineApiClient.StartWatchTogetherAsync), args =>
            {
                _starts.Add((WatchTogetherStartRequestDto)args![0]!);
                return Task.FromResult(WatchTogetherOutcome<WatchTogetherStartResultDto>.Ok(new() { Session = Room(), NotInvited = _refused }));
            });
            stub.SetHandler(nameof(IEngineApiClient.LeaveWatchTogetherAsync), args =>
            {
                _left.Add((Guid)args![0]!);
                return Task.FromResult(WatchTogetherOutcome<bool>.Ok(true));
            });
            stub.SetHandler(nameof(IEngineApiClient.JoinWatchTogetherAsync), args =>
            {
                _joined.Add((Guid)args![0]!);
                return Task.FromResult(WatchTogetherOutcome<WatchTogetherSessionDto>.Ok(Room(2)));
            });
            stub.SetHandler(nameof(IEngineApiClient.GetWatchTogetherInvitesAsync),
                _ => Task.FromResult(WatchTogetherOutcome<WatchTogetherInviteListDto>.Ok(new())));
            stub.SetHandler(nameof(IEngineApiClient.GetWatchTogetherSettingsAsync), args =>
                Task.FromResult(WatchTogetherOutcome<WatchTogetherSettingsDto>.Ok(new() { ProfileId = (Guid)args![0]!, IsKidsProfile = _kidsProfile })));
            stub.SetHandler(nameof(IEngineApiClient.UpdateWatchTogetherSettingsAsync), args =>
            {
                var update = (WatchTogetherSettingsUpdateDto)args![1]!;
                _settingsSaved.Add(update);
                return Task.FromResult(WatchTogetherOutcome<WatchTogetherSettingsDto>.Ok(new()
                {
                    ProfileId = (Guid)args[0]!,
                    IsKidsProfile = _kidsProfile,
                    AllowInvites = update.AllowInvites ?? true,
                    KidsMayJoin = update.KidsMayJoin ?? false,
                    AnnounceSessions = update.AnnounceSessions ?? true,
                }));
            });
            stub.SetHandler(nameof(IEngineApiClient.GetLibraryItemDetailAsync), _ => Task.FromResult<MediaEngine.Web.Models.ViewDTOs.LibraryItemDetailViewModel?>(null));
        });
        _state = new WatchTogetherState(api, _live, new FixedProfile(Me), _clock);
        Services.AddSingleton(api);
        Services.AddSingleton<MediaEngine.Web.Services.WatchTogether.IWatchTogetherChatNoticeStore>(_notices);
        Services.AddSingleton(_state);
        Services.AddSingleton<IAppDialogService>(new PlaylistChoiceDialogService());
        Services.AddSingleton(new PlaybackSessionController(null!, null!, preferences: new ProfilePreferences(Me)));
        Services.AddSingleton<WatchTogetherLauncher>();
    }

    private sealed class ProfilePreferences(Guid profile) : IUserPlaybackPreferencesAccessor
    {
        public Guid? ActiveProfileId => profile;
        public Task<UserPlaybackSettingsDto?> GetAsync(CancellationToken ct = default) => Task.FromResult<UserPlaybackSettingsDto?>(UserPlaybackSettingsDto.CreateDefaults(profile));
        public void UpdateCache(UserPlaybackSettingsDto settings) { }
        public void Invalidate() { }
    }

    private sealed class Dialog : IAppDialogContext
    {
        public Guid Id { get; } = Guid.NewGuid();
        public AppDialogOptions Options { get; } = new();
        public string? PresentationClass => null;
        public AppDialogResult? Result { get; private set; }
        public void Close(AppDialogResult? result = null) => Result = result;
        public void Cancel() => Result = AppDialogResult.Cancel();
        public Task CloseAsync(AppDialogResult? result = null) { Result = result; return Task.CompletedTask; }
        public Task CancelAsync() => CloseAsync(AppDialogResult.Cancel());
        public Task SetOptionsAsync(AppDialogOptions options) => Task.CompletedTask;
        public Task SetPresentationClassAsync(string? value) => Task.CompletedTask;
        public void SetCloseGuard(Func<Task<bool>>? guard) { }
        public IDisposable RegisterCloseGuard(Func<Task<bool>> guard) => new Nothing();
        private sealed class Nothing : IDisposable { public void Dispose() { } }
    }

    [Fact]
    public void TheStrip_DrawsNothingOutsideARoom()
    {
        Wire();

        var cut = Render<WatchTogetherStrip>();

        Assert.Empty(cut.FindAll("[data-watch-together-strip]"));
    }

    [Fact]
    public async Task TheStrip_ShowsTheBadgeEveryoneInTheRoomAndWhoJustPausedForThreeSeconds()
    {
        Wire();
        await _state.StartAsync(Asset, Work, hostOnlyControl: false, []);
        var cut = Render<WatchTogetherStrip>();

        Assert.NotNull(cut.Find("[data-watch-together-badge]"));
        Assert.Equal(2, cut.FindAll("[data-watch-together-member]").Count);
        Assert.Empty(cut.FindAll("[data-watch-together-action]"));

        _live.PushChanged(new WatchTogetherSessionDto
        {
            SessionId = RoomId,
            AssetId = Asset,
            Version = 3,
            State = WatchTogetherPlayStates.Paused,
            Members = Room().Members,
            LastAction = new() { ProfileId = Maya, DisplayName = "Maya", Action = WatchTogetherControlActions.Pause, AtUtc = Now },
        });
        cut.WaitForAssertion(() => Assert.Equal("Maya paused", cut.Find("[data-watch-together-action]").TextContent.Trim()));

        _clock.Current = Now.AddSeconds(3.5);
        Assert.Null(_state.ActionLabel);
    }

    [Fact]
    public async Task TheStrip_SaysCatchingUpOnlyWhenTheAdviceSaysSo_AndLeavingGoesThroughTheEngine()
    {
        Wire();
        await _state.StartAsync(Asset, Work, hostOnlyControl: false, []);
        var cut = Render<WatchTogetherStrip>();
        Assert.Empty(cut.FindAll("[data-watch-together-catching-up]"));

        cut.Find("[data-watch-together-leave]").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-watch-together-strip]")));
        Assert.Equal([RoomId], _left);
    }

    [Fact]
    public async Task TheDialog_ListsPeopleAndStartsOneRoomWithTheOnesPicked()
    {
        Wire();
        var dialog = new Dialog();
        var cut = Render<WatchTogetherDialog>(p => p
            .AddCascadingValue<IAppDialogContext>(dialog)
            .Add(c => c.AssetId, Asset)
            .Add(c => c.WorkId, Work)
            .Add(c => c.TitleText, "Dune"));

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-watch-together-person]").Count));
        cut.Find($"[data-watch-together-person=\"{Maya}\"] input[type=\"checkbox\"]").Change(true);
        cut.Find("[data-watch-together-start]").Click();

        cut.WaitForAssertion(() => Assert.NotNull(dialog.Result));
        var start = Assert.Single(_starts);
        Assert.Equal(Asset, start.AssetId);
        Assert.Equal(Work, start.WorkId);
        Assert.Equal([Maya], start.InviteProfileIds);
        await Task.CompletedTask;
    }

    [Fact]
    public void TheDialog_ShowsTheBandwidthLineOnlyOnceSomeoneIsPickedAndAwayIsOn()
    {
        Wire();
        var cut = Render<WatchTogetherDialog>(p => p
            .AddCascadingValue<IAppDialogContext>(new Dialog())
            .Add(c => c.AssetId, Asset)
            .Add(c => c.HeightPixels, 720));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-watch-together-person]").Count));
        Assert.Empty(cut.FindAll("[data-watch-together-estimate]"));

        cut.Find($"[data-watch-together-person=\"{Maya}\"] input[type=\"checkbox\"]").Change(true);

        cut.WaitForAssertion(() => Assert.Contains("About 4 Mbps each", cut.Find("[data-watch-together-estimate]").TextContent));
        Assert.Equal((720, 1), Assert.Single(_estimates));
    }

    [Fact]
    public void TheDialog_NamesFriendsWhoAreNotSetUpForAway_AndOffersTheRemoteAccessLinkToAdministratorsOnly()
    {
        Wire(administrator: true);
        var admin = Render<WatchTogetherDialog>(p => p.AddCascadingValue<IAppDialogContext>(new Dialog()).Add(c => c.AssetId, Asset));
        admin.WaitForAssertion(() => Assert.Contains("Sam", admin.Find("[data-watch-together-away-note]").TextContent));
        Assert.Contains("not set up for away", admin.Find("[data-watch-together-away-note]").TextContent);
        Assert.Contains("/settings/network/remote", admin.Find("[data-watch-together-away-note] a").GetAttribute("href"));

        var other = new WatchTogetherComponentTests();
        other.Wire(administrator: false);
        var cut = other.Render<WatchTogetherDialog>(p => p.AddCascadingValue<IAppDialogContext>(new Dialog()).Add(c => c.AssetId, Asset));
        cut.WaitForAssertion(() => Assert.Contains("not set up for away", cut.Find("[data-watch-together-away-note]").TextContent));
        Assert.Empty(cut.FindAll("[data-watch-together-away-note] a"));
    }

    [Fact]
    public void TheDialog_SaysWhoCouldNotBeInvitedInPlainWords_AndKeepsTheRoomOpen()
    {
        Wire();
        _refused = [new WatchTogetherRefusedInviteDto { ProfileId = Sam, Reason = "no-access", Message = "Sam cannot watch this title." }];
        var dialog = new Dialog();
        var cut = Render<WatchTogetherDialog>(p => p.AddCascadingValue<IAppDialogContext>(dialog).Add(c => c.AssetId, Asset));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-watch-together-person]").Count));
        cut.Find($"[data-watch-together-person=\"{Sam}\"] input[type=\"checkbox\"]").Change(true);
        cut.Find("[data-watch-together-start]").Click();

        cut.WaitForAssertion(() => Assert.Contains("Sam: Sam cannot watch this title.", cut.Markup));
        Assert.Null(dialog.Result);
    }

    [Fact]
    public async Task TheInvitation_AppearsFromTheLiveChannel_AndJoinOpensThePlayerForThatTitle()
    {
        Wire();
        var nav = Services.GetRequiredService<NavigationManager>();
        var cut = Render<WatchTogetherInviteBanner>();
        Assert.Empty(cut.FindAll("[data-watch-together-invite]"));

        _live.PushInvited(new WatchTogetherInviteDto { SessionId = RoomId, AssetId = Asset, WorkId = Work, HostDisplayName = "Maya", InvitedAtUtc = Now });
        cut.WaitForAssertion(() => Assert.Contains("Maya invited you to watch together", cut.Find("[data-watch-together-invite]").TextContent));

        cut.Find("[data-watch-together-join]").Click();

        cut.WaitForAssertion(() => Assert.EndsWith($"/watch/player/{Work:D}", nav.Uri));
        Assert.Equal([RoomId], _joined);
        await Task.CompletedTask;
    }

    [Fact]
    public void ProfileSettings_ShowAllowInvitesToEveryoneAndTheKidsSwitchOnlyOnAnotherPersonsKidsProfile()
    {
        Wire();
        _kidsProfile = true;

        var own = Render<WatchTogetherProfileSettings>(p => p.Add(c => c.ProfileId, Me).Add(c => c.IsSelf, true));
        own.WaitForAssertion(() => Assert.NotNull(own.Find("[data-profile-section=\"watch-together\"]")));
        Assert.Single(own.FindAll("[role=\"switch\"], input[type=\"checkbox\"]"));

        var parent = Render<WatchTogetherProfileSettings>(p => p.Add(c => c.ProfileId, Maya).Add(c => c.IsSelf, false));
        parent.WaitForAssertion(() => Assert.Equal(3, parent.FindAll("[role=\"switch\"], input[type=\"checkbox\"]").Count));
    }

    [Fact]
    public async Task ProfileSettings_ShowTheChatCardRowOnlyToAPersonWhoAgreedToIt_AndShowItAgainClearsTheAnswer()
    {
        Wire();
        var other = Render<WatchTogetherProfileSettings>(p => p.Add(c => c.ProfileId, Me).Add(c => c.IsSelf, true));
        other.WaitForAssertion(() => Assert.NotNull(other.Find("[data-profile-section=\"watch-together\"]")));
        Assert.Empty(other.FindAll("[data-watch-together-chat-card-row]"));

        await _notices.MarkFirstUseSeenAsync(Me);
        var cut = Render<WatchTogetherProfileSettings>(p => p.Add(c => c.ProfileId, Me).Add(c => c.IsSelf, true));
        cut.WaitForAssertion(() => Assert.Contains("Chat card seen", cut.Find("[data-watch-together-chat-card-row]").TextContent));

        cut.Find("[data-watch-together-chat-card-again]").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-watch-together-chat-card-row]")));
        Assert.False(await _notices.HasSeenFirstUseAsync(Me));
    }

    [Fact]
    public async Task ProfileSettings_NeverShowTheChatCardRowOnSomeoneElsesProfile()
    {
        Wire();
        _kidsProfile = true;
        await _notices.MarkFirstUseSeenAsync(Maya);

        var parent = Render<WatchTogetherProfileSettings>(p => p.Add(c => c.ProfileId, Maya).Add(c => c.IsSelf, false));
        parent.WaitForAssertion(() => Assert.NotNull(parent.Find("[data-profile-section=\"watch-together\"]")));

        Assert.Empty(parent.FindAll("[data-watch-together-chat-card-row]"));
    }

    [Fact]
    public void ProfileSettings_SaveTheKidsSwitchAtOnce()
    {
        Wire();
        _kidsProfile = true;
        var cut = Render<WatchTogetherProfileSettings>(p => p.Add(c => c.ProfileId, Maya).Add(c => c.IsSelf, false));
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("[role=\"switch\"], input[type=\"checkbox\"]").Count));

        cut.FindAll("[role=\"switch\"], input[type=\"checkbox\"]")[1].Change(true);

        cut.WaitForAssertion(() => Assert.Equal(true, Assert.Single(_settingsSaved).KidsMayJoin));
    }

    [Fact]
    public void ProfileSettings_SaveTheAnnounceSwitchForAKidsProfileAtOnce()
    {
        Wire();
        _kidsProfile = true;
        var cut = Render<WatchTogetherProfileSettings>(p => p.Add(c => c.ProfileId, Maya).Add(c => c.IsSelf, false));
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("[role=\"switch\"], input[type=\"checkbox\"]").Count));

        cut.FindAll("[role=\"switch\"], input[type=\"checkbox\"]")[2].Change(false);

        cut.WaitForAssertion(() => Assert.Equal(false, Assert.Single(_settingsSaved).AnnounceSessions));
    }

    [Fact]
    public void TheTitlePageMenuEntry_IsKeyedAndLabelledForTheWatchTogetherAction()
    {
        Assert.Equal("watch-together", WatchTogetherDetailAction.Key);
    }
}
