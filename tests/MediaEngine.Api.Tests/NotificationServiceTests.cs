using MediaEngine.Application.Notifications;
using MediaEngine.Application.Plugins;
using MediaEngine.Application.Tools;
using MediaEngine.Contracts.Notifications;
using MediaEngine.Contracts.Settings;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// The notification service (Developer tools spec WP23): who hears about an event and by which channel, quiet hours, the
/// one-a-minute limit, a failing channel switching itself off, and the three sources that raise events.
/// </summary>
public sealed class NotificationServiceTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"tuvima_notification_service_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _db;
    private readonly NotificationRepository _repository;
    private readonly MutableClock _clock = new(Start);
    private readonly SpyEvents _events = new();
    private readonly SpyChannel _email = new(NotificationChannelIds.Email, "Email");
    private readonly SpyChannel _phone = new("channel:phone", "Phone alerts");
    private readonly NotificationService _service;
    private readonly NotificationSettingsAccessor _settings;

    public NotificationServiceTests()
    {
        DapperConfiguration.Configure();
        _db = new DatabaseConnection(_dbPath);
        _db.InitializeSchema();
        _db.RunStartupChecks();
        _repository = new NotificationRepository(_db);
        _settings = new NotificationSettingsAccessor(_repository, _clock);
        _service = new NotificationService(_repository, _settings, [_email, _phone], [], [], new ChannelTypeCatalogue(), _events, new NotificationSummaryService(_repository, _clock), _clock, NullLogger<NotificationService>.Instance);
    }

    public void Dispose()
    {
        _db.Dispose();
        foreach (var path in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task AFailedBackup_ReachesTheEmailChannelOnce_WithoutAnyAccountHoldingAnEmail()
    {
        await _service.DispatchAsync(new NotificationRequest(NotificationEventIds.BackupFailed, "manual", "The drive is full."), CancellationToken.None);

        Assert.Single(_email.Sent);
        var inbox = Assert.Single(await _repository.ListAsync(10));
        Assert.Equal("The drive is full.", inbox.Body);
    }

    [Fact]
    public async Task ByDefault_OnlyAGenericLineLeavesTheComputer_AndDetailsGoOutOnlyWhenChosen()
    {
        await _service.DispatchAsync(new NotificationRequest(NotificationEventIds.PluginBroken, "p1", "Fandom Lore stopped working: it crashed."), CancellationToken.None);

        var generic = Assert.Single(_email.Sent);
        Assert.Equal("A plugin stopped working", generic.Message.Title);
        Assert.DoesNotContain("Fandom Lore", generic.Message.Body, StringComparison.Ordinal);

        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Null(await _service.UpdateSettingsAsync(new UpdateNotificationSettingsRequest { ChannelDetails = { [NotificationChannelIds.Email] = true } }, CancellationToken.None));
        await _service.DispatchAsync(new NotificationRequest(NotificationEventIds.PluginBroken, "p1", "Fandom Lore stopped working: it crashed."), CancellationToken.None);

        Assert.Contains("Fandom Lore", _email.Sent[1].Message.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWatchTogetherAnnouncement_GoesNowhereUntilTheAdministratorRoutesIt()
    {
        await _service.DispatchAsync(new NotificationRequest(MediaEngine.Contracts.WatchTogether.WatchTogetherAnnouncementEvents.Started, "session", "Alex started a Watch Together session.", DetailMayLeave: true), CancellationToken.None);

        Assert.Empty(_phone.Sent);
        Assert.Empty(_email.Sent);
        Assert.Empty(await _repository.ListAsync(10));
        Assert.Empty(_events.Drafts);
    }

    [Fact]
    public async Task ARoutedWatchTogetherAnnouncement_ReachesAChatChannelAsItsPlainLine_EvenWithDetailsOffForThatChannel()
    {
        const string eventId = MediaEngine.Contracts.WatchTogether.WatchTogetherAnnouncementEvents.Started;
        await _service.UpdateSettingsAsync(new UpdateNotificationSettingsRequest { Routes = { [eventId] = ["channel:phone"] } }, CancellationToken.None);

        await _service.DispatchAsync(new NotificationRequest(eventId, "session", "Alex started a Watch Together session.", DetailMayLeave: true), CancellationToken.None);

        var sent = Assert.Single(_phone.Sent);
        Assert.Equal("A Watch Together session started", sent.Message.Title);
        Assert.Equal("Alex started a Watch Together session.", sent.Message.Body);
        // The service itself does not also offer a bare event to webhooks: the announcer raises the one with names.
        Assert.Empty(_events.Drafts);
    }

    [Fact]
    public async Task AnAnnouncementThatIsNotMarkedSafeToLeave_StillGoesOutAsOnlyTheGenericLine()
    {
        const string eventId = MediaEngine.Contracts.WatchTogether.WatchTogetherAnnouncementEvents.Joined;
        await _service.UpdateSettingsAsync(new UpdateNotificationSettingsRequest { Routes = { [eventId] = ["channel:phone"] } }, CancellationToken.None);

        await _service.DispatchAsync(new NotificationRequest(eventId, "session", "Alex joined a Watch Together session."), CancellationToken.None);

        Assert.Equal("Open your Library to see what happened.", Assert.Single(_phone.Sent).Message.Body);
    }

    [Fact]
    public async Task APhoneChannel_SendsAlongsideEmail_WithoutAnyAccountHoldingAnEmail()
    {
        await _service.UpdateSettingsAsync(new UpdateNotificationSettingsRequest
        {
            Routes = { [NotificationEventIds.BackupFailed] = [NotificationChannelIds.Dashboard, NotificationChannelIds.Email, "channel:phone"] },
        }, CancellationToken.None);

        await _service.DispatchAsync(new NotificationRequest(NotificationEventIds.BackupFailed, "manual", "The drive is full."), CancellationToken.None);

        Assert.Single(_email.Sent);
        var sent = Assert.Single(_phone.Sent);
        Assert.Equal("A backup did not finish", sent.Message.Title);
    }

    [Fact]
    public async Task DetailsAreChosenPerChannel_ADetailedEmailLeavesAGenericPhoneAlert()
    {
        await _service.UpdateSettingsAsync(new UpdateNotificationSettingsRequest
        {
            Routes = { [NotificationEventIds.BackupFailed] = [NotificationChannelIds.Email, "channel:phone"] },
            ChannelDetails = { [NotificationChannelIds.Email] = true },
        }, CancellationToken.None);

        await _service.DispatchAsync(new NotificationRequest(NotificationEventIds.BackupFailed, "manual", "The drive at D: is full."), CancellationToken.None);

        Assert.Contains("D:", Assert.Single(_email.Sent).Message.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("D:", Assert.Single(_phone.Sent).Message.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARouteOrDetailsChoiceForAChannelThatDoesNotExist_IsRefused()
    {
        var problem = await _service.UpdateSettingsAsync(new UpdateNotificationSettingsRequest { ChannelDetails = { ["channel:missing"] = true } }, CancellationToken.None);

        Assert.NotNull(problem);
    }

    [Theory]
    [InlineData(NotificationEventIds.AccountNewDevice)]
    [InlineData(NotificationEventIds.SecurityFailedSignIns)]
    [InlineData(NotificationEventIds.LibraryDriveOffline)]
    [InlineData(NotificationEventIds.LibraryUpdateAvailable)]
    [InlineData(NotificationEventIds.EncodeFailedRepeatedly)]
    [InlineData(NotificationEventIds.MobileVersionsCleanupWarning)]
    public async Task EachNewEvent_IsInTheTable_AndLandsInTheInboxOnce(string eventId)
    {
        var definition = NotificationEventCatalogue.Find(eventId);
        Assert.NotNull(definition);

        await _service.DispatchAsync(new NotificationRequest(eventId, "x", "Something happened."), CancellationToken.None);

        var inbox = await _repository.ListAsync(10);
        Assert.Single(inbox);
        Assert.Empty(_phone.Sent);
        Assert.Equal(definition!.Title, inbox[0].Title);
    }

    [Theory]
    [InlineData(NotificationEventIds.AccountNewDevice)]
    [InlineData(NotificationEventIds.SecurityFailedSignIns)]
    [InlineData(NotificationEventIds.AccountInvited)]
    public async Task AccountSecurityEvents_CannotBeRoutedToEmail_AndNothingIsSaved(string eventId)
    {
        var problem = await _service.UpdateSettingsAsync(new UpdateNotificationSettingsRequest { Routes = { [eventId] = [NotificationChannelIds.Dashboard, NotificationChannelIds.Email] } }, CancellationToken.None);

        Assert.NotNull(problem);
        Assert.Null(await _repository.GetSettingAsync("settings"));
    }

    [Theory]
    [InlineData(NotificationEventIds.AccountNewDevice)]
    [InlineData(NotificationEventIds.SecurityFailedSignIns)]
    public async Task AccountSecurityEvents_NeverReachEmail_EvenWhenAnOldSavedRouteNamesIt_ButStillReachThePhoneAndTheInbox(string eventId)
    {
        var settings = new NotificationSettingsDocument();
        settings.Routes[eventId] = [NotificationChannelIds.Dashboard, NotificationChannelIds.Email, "channel:phone"];
        await _settings.SaveAsync(settings, CancellationToken.None);

        await _service.DispatchAsync(new NotificationRequest(eventId, "x", "Something happened."), CancellationToken.None);

        Assert.Empty(_email.Sent);
        Assert.Equal(0, _email.Attempts);
        Assert.Single(_phone.Sent);
        Assert.Single(await _repository.ListAsync(10));
    }

    [Fact]
    public async Task TheSettingsPage_OffersNoEmailChoiceForAccountSecurityEvents_ButDoesForTheRest()
    {
        var response = await _service.GetSettingsAsync(CancellationToken.None);

        Assert.False(response.Events.Single(e => e.Id == NotificationEventIds.AccountNewDevice).EmailAllowed);
        Assert.False(response.Events.Single(e => e.Id == NotificationEventIds.SecurityFailedSignIns).EmailAllowed);
        Assert.True(response.Events.Single(e => e.Id == NotificationEventIds.BackupFailed).EmailAllowed);
        Assert.DoesNotContain(NotificationChannelIds.Email, response.Events.Single(e => e.Id == NotificationEventIds.AccountNewDevice).Channels);
    }

    [Fact]
    public async Task TheDailySummary_HoldsCalmEventsAndSendsOneMessageOnceADay()
    {
        await _service.UpdateSettingsAsync(new UpdateNotificationSettingsRequest
        {
            Routes = { [NotificationEventIds.BackupCompleted] = ["channel:phone"], [NotificationEventIds.BackupFailed] = ["channel:phone"] },
            DailySummary = new NotificationDailySummaryDto { Enabled = true, Time = "11:00" },
        }, CancellationToken.None);

        await _service.DispatchAsync(new NotificationRequest(NotificationEventIds.BackupCompleted, "a", "Backup one."), CancellationToken.None);
        await _service.DispatchAsync(new NotificationRequest(NotificationEventIds.BackupCompleted, "b", "Backup two."), CancellationToken.None);
        Assert.Empty(_phone.Sent);

        // Something wrong is never held for the summary.
        await _service.DispatchAsync(new NotificationRequest(NotificationEventIds.BackupFailed, "c", "Failed."), CancellationToken.None);
        Assert.Single(_phone.Sent);

        await _service.SendDueSummaryAsync(CancellationToken.None);
        await _service.SendDueSummaryAsync(CancellationToken.None);

        Assert.Equal(2, _phone.Sent.Count);
        Assert.Equal("Your Library today", _phone.Sent[1].Message.Title);
        Assert.DoesNotContain("Backup one", _phone.Sent[1].Message.Body, StringComparison.Ordinal);
        Assert.Contains("2 quiet update", _phone.Sent[1].Message.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheDailySummary_WaitsUntilItsTime()
    {
        await _service.UpdateSettingsAsync(new UpdateNotificationSettingsRequest
        {
            Routes = { [NotificationEventIds.BackupCompleted] = ["channel:phone"] },
            DailySummary = new NotificationDailySummaryDto { Enabled = true, Time = "18:00" },
        }, CancellationToken.None);
        await _service.DispatchAsync(new NotificationRequest(NotificationEventIds.BackupCompleted, "a", "Backup one."), CancellationToken.None);

        await _service.SendDueSummaryAsync(CancellationToken.None);
        Assert.Empty(_phone.Sent);

        _clock.Advance(TimeSpan.FromHours(7));
        await _service.SendDueSummaryAsync(CancellationToken.None);
        Assert.Single(_phone.Sent);
    }

    [Fact]
    public void FiveFailedSignInsInARow_AreReportedOnce()
    {
        var published = new List<NotificationRequest>();
        var watcher = new SignInWatcher(null!, new CapturingPublisher(published), _clock, NullLogger<SignInWatcher>.Instance);

        for (var i = 0; i < SignInWatcher.FailuresBeforeAlert - 1; i++)
        {
            watcher.Failed("someone@example.com");
        }

        Assert.Empty(published);
        watcher.Failed("someone@example.com");
        Assert.Single(published);
        Assert.Equal(NotificationEventIds.SecurityFailedSignIns, published[0].EventId);
    }

    [Fact]
    public void FailedSignIns_AreCountedPerNameWhateverTheCaseOrSpacing_AndImpossibleNamesAreNotCounted()
    {
        var published = new List<NotificationRequest>();
        var watcher = new SignInWatcher(null!, new CapturingPublisher(published), _clock, NullLogger<SignInWatcher>.Instance);

        // The same name typed five ways is one person being guessed at.
        foreach (var typed in new[] { "Sam Smith", "sam smith", "  SAM   SMITH ", "Sam  Smith", "sAm sMiTh" })
        {
            watcher.Failed(typed);
        }

        var alert = Assert.Single(published);
        Assert.Contains("sam smith", alert.Detail, StringComparison.OrdinalIgnoreCase);

        // A name no account could have (blank, too long, invisible characters) is ignored and never throws.
        published.Clear();
        for (var i = 0; i < SignInWatcher.FailuresBeforeAlert * 2; i++)
        {
            watcher.Failed(new string('a', 500));
            watcher.Failed("ow​ner");
            watcher.Failed("   ");
            watcher.Failed(null);
        }

        Assert.Empty(published);
    }

    private sealed class CapturingPublisher(List<NotificationRequest> sink) : INotificationPublisher
    {
        public void Publish(NotificationRequest request) => sink.Add(request);
    }

    [Fact]
    public async Task QuietHours_HoldBackOutsideMessages_ButTheInboxStillFills()
    {
        // The test clock reads noon, local time is UTC, so a window across noon is quiet.
        await _service.UpdateSettingsAsync(new UpdateNotificationSettingsRequest
        {
            QuietHours = new NotificationQuietHoursDto { Enabled = true, Start = "11:00", End = "13:00" },
        }, CancellationToken.None);

        await _service.DispatchAsync(new NotificationRequest(NotificationEventIds.BackupFailed, "manual", "x"), CancellationToken.None);

        Assert.Empty(_email.Sent);
        Assert.Single(await _repository.ListAsync(10));
    }

    [Fact]
    public async Task AQuietWindowThatCrossesMidnight_IsQuietAtNightAndNotByDay()
    {
        var settings = new NotificationSettingsDocument { QuietHoursEnabled = true, QuietStart = "22:00", QuietEnd = "07:00" };

        Assert.True(settings.IsQuiet(new DateTimeOffset(2026, 10, 21, 23, 30, 0, TimeSpan.Zero)));
        Assert.True(settings.IsQuiet(new DateTimeOffset(2026, 10, 21, 6, 59, 0, TimeSpan.Zero)));
        Assert.False(settings.IsQuiet(new DateTimeOffset(2026, 10, 21, 7, 0, 0, TimeSpan.Zero)));
        Assert.False(settings.IsQuiet(new DateTimeOffset(2026, 10, 21, 12, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public async Task OutsideMessages_AreLimitedToOneAMinutePerEvent_AndTheNextOneSaysHowManyWereHeldBack()
    {
        var request = new NotificationRequest(NotificationEventIds.BackupFailed, "manual", "Detail.");

        await _service.DispatchAsync(request, CancellationToken.None);
        await _service.DispatchAsync(request, CancellationToken.None);
        await _service.DispatchAsync(request, CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(61));
        await _service.DispatchAsync(request, CancellationToken.None);

        Assert.Equal(2, _email.Sent.Count);
        Assert.Contains("2 more like this were held back", _email.Sent[1].Message.Body, StringComparison.Ordinal);
        var inbox = Assert.Single(await _repository.ListAsync(10));
        Assert.Equal(4, inbox.OccurrenceCount);
    }

    [Fact]
    public async Task AChannelThatKeepsFailing_SwitchesItselfOff_ShowsNeedsAttention_AndStopsBeingTried()
    {
        _email.Fail = true;

        for (var i = 0; i < NotificationService.FailuresBeforeOff + 2; i++)
        {
            await _service.DispatchAsync(new NotificationRequest(NotificationEventIds.BackupFailed, "manual", "x"), CancellationToken.None);
            _clock.Advance(TimeSpan.FromMinutes(2));
        }

        Assert.Equal(NotificationService.FailuresBeforeOff, _email.Attempts);
        var settings = await _service.GetSettingsAsync(CancellationToken.None);
        var channel = Assert.Single(settings.Channels, candidate => candidate.Id == NotificationChannelIds.Email);
        Assert.Equal(NotificationChannelStates.Off, channel.State);
        Assert.Contains("Switched off", channel.StateLabel, StringComparison.Ordinal);

        _email.Fail = false;
        await _service.EnableChannelAsync(NotificationChannelIds.Email, CancellationToken.None);
        await _service.DispatchAsync(new NotificationRequest(NotificationEventIds.BackupFailed, "manual", "x"), CancellationToken.None);
        Assert.Equal(NotificationService.FailuresBeforeOff + 1, _email.Attempts);
    }

    [Fact]
    public async Task AChannelThatIsNotSetUp_IsSkippedAndNeverCountedAsFailing()
    {
        _email.Configured = false;

        await _service.DispatchAsync(new NotificationRequest(NotificationEventIds.BackupFailed, "manual", "x"), CancellationToken.None);

        Assert.Equal(0, _email.Attempts);
        Assert.Null(await _repository.GetChannelStateAsync(NotificationChannelIds.Email));
    }

    [Fact]
    public async Task SendTest_GoesStraightToTheChannel_AndAWorkingTestTurnsASwitchedOffChannelBackOn()
    {
        _email.Fail = true;
        await _repository.RecordChannelResultAsync(NotificationChannelIds.Email, false, "x", Start, 1);
        _email.Fail = false;

        var result = await _service.SendTestAsync(NotificationChannelIds.Email, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Single(_email.Sent);
        Assert.Equal(NotificationChannelStates.Healthy, (await _repository.GetChannelStateAsync(NotificationChannelIds.Email))!.State);
    }

    [Fact]
    public async Task SettingsThatNameAnUnknownEventOrChannel_AreRefusedAndNothingIsSaved()
    {
        var unknownEvent = await _service.UpdateSettingsAsync(new UpdateNotificationSettingsRequest { Routes = { ["nope"] = [NotificationChannelIds.Email] } }, CancellationToken.None);
        var unknownChannel = await _service.UpdateSettingsAsync(new UpdateNotificationSettingsRequest { Routes = { [NotificationEventIds.BackupFailed] = ["pager"] } }, CancellationToken.None);
        var badTime = await _service.UpdateSettingsAsync(new UpdateNotificationSettingsRequest { QuietHours = new NotificationQuietHoursDto { Enabled = true, Start = "late", End = "07:00" } }, CancellationToken.None);

        Assert.NotNull(unknownEvent);
        Assert.NotNull(unknownChannel);
        Assert.NotNull(badTime);
        Assert.Null(await _repository.GetSettingAsync("settings"));
    }

    [Fact]
    public async Task AnEventRoutedNowhere_LeavesNoTrace()
    {
        await _service.DispatchAsync(new NotificationRequest("ingestion.completed", "", "x"), CancellationToken.None);

        Assert.Empty(await _repository.ListAsync(10));
        Assert.Empty(_email.Sent);
    }

    [Fact]
    public async Task TheStartupToolsCheck_RaisesOneEventPerMissingRequiredTool_AndNoneForOptionalOnes()
    {
        var publisher = new SpyPublisher();
        var tools = new FixedTools(new ToolRequirementsDto(ToolInstallKinds.Source, Start, true,
        [
            new ToolRequirementDto("ffmpeg", "FFmpeg", "tool", ToolRequirementLevels.Required, ToolRequirementStates.Missing, "Video cannot be prepared.", null, "Install FFmpeg.", null, 3, true, false, false, null),
            new ToolRequirementDto("tesseract", "Tesseract", "tool", ToolRequirementLevels.Optional, ToolRequirementStates.Missing, "Scanned pages are not read.", null, "Install it.", null, 0, true, false, false, null),
        ]));
        var service = new ToolRequirementsStartupService(tools, new NoAutoInstaller(), publisher, NullLogger<ToolRequirementsStartupService>.Instance);

        await service.StartAsync(CancellationToken.None);
        await Task.Delay(300);
        await service.StopAsync(CancellationToken.None);

        var raised = Assert.Single(publisher.Requests);
        Assert.Equal(NotificationEventIds.ToolMissing, raised.EventId);
        Assert.Equal("ffmpeg", raised.Subject);
        Assert.Contains("Video cannot be prepared.", raised.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ABrokenPluginProblem_IsReportedOnce_AndNeedsAttentionIsNotReportedAtAll()
    {
        var reports = new List<string>();
        var status = new PluginHostStatus(TimeProvider.System, reports.Add);

        status.SetProblem("storage", PluginHostSeverity.NeedsAttention, "Almost full");
        status.SetProblem("events", PluginHostSeverity.Broken, "Stopped receiving events");
        status.SetProblem("events", PluginHostSeverity.Broken, "Stopped receiving events");
        status.SetProblem("events", PluginHostSeverity.Broken, "Stopped after crashing");

        Assert.Equal(["Stopped receiving events", "Stopped after crashing"], reports);
    }

    [Fact]
    public async Task ThePublisher_NeverBlocks_AndDropsTheOldestWhenAFloodFillsTheLine()
    {
        var queue = new NotificationQueue();

        for (var i = 0; i < 1000; i++)
        {
            queue.Publish(new NotificationRequest(NotificationEventIds.BackupFailed, i.ToString()));
        }

        var kept = new List<string>();
        while (queue.Reader.TryRead(out var request))
        {
            kept.Add(request.Subject);
        }

        Assert.Equal(256, kept.Count);
        Assert.Equal("999", kept[^1]);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task ANotification_IsAlsoOfferedToWebhooksAndPlugins_WithOnlyTheGenericTitle()
    {
        await _service.DispatchAsync(new NotificationRequest(NotificationEventIds.BackupFailed, "manual", "The drive at D: is full."), CancellationToken.None);

        var published = Assert.Single(_events.Drafts);
        Assert.Equal(NotificationEventIds.BackupFailed, published.EventType);
        var payload = published.Payload.GetRawText();
        Assert.Contains("A backup did not finish", payload);
        Assert.DoesNotContain("D:", payload);
    }

    [Fact]
    public async Task WithIncludeDetailsOn_TheEventCarriesTheDetailToo()
    {
        var settings = await _settings.LoadAsync(CancellationToken.None);
        settings.IncludeDetails = true;
        await _settings.SaveAsync(settings, CancellationToken.None);

        await _service.DispatchAsync(new NotificationRequest(NotificationEventIds.BackupFailed, "manual", "The drive at D: is full."), CancellationToken.None);

        Assert.Contains("D:", Assert.Single(_events.Drafts).Payload.GetRawText());
    }

    [Fact]
    public void EveryNotificationEvent_IsInTheOneEventListThatWebhooksAndPluginsUse()
    {
        foreach (var definition in NotificationEventCatalogue.All)
        {
            Assert.True(MediaEngine.Application.Events.ApplicationEventRegistry.IsKnownType(definition.Id), definition.Id);
        }

        // An event that is only a notification today is still there for webhooks: the list is one list.
        Assert.True(MediaEngine.Application.Events.ApplicationEventRegistry.IsKnownType(NotificationEventIds.DiskLow));
    }

    private sealed class SpyEvents : MediaEngine.Domain.Events.IApplicationEventProducer
    {
        public List<MediaEngine.Domain.Events.ApplicationEventDraft> Drafts { get; } = [];

        public Task PublishAsync(MediaEngine.Domain.Events.ApplicationEventDraft value, CancellationToken ct = default)
        {
            Drafts.Add(value);
            return Task.CompletedTask;
        }
    }

    private sealed record SentMessage(OutgoingNotification Message);

    private sealed class SpyChannel(string id, string name) : INotificationChannel
    {
        public List<SentMessage> Sent { get; } = [];

        public int Attempts { get; private set; }

        public bool Fail { get; set; }

        public bool Configured { get; set; } = true;

        public string Id { get; } = id;

        public string Name { get; } = name;

        public bool IsConfigured => Configured;

        public Task<ChannelSendResult> SendAsync(OutgoingNotification message, CancellationToken ct)
        {
            Attempts++;
            if (Fail)
            {
                return Task.FromResult(new ChannelSendResult(false, "The mail server could not be reached."));
            }

            Sent.Add(new SentMessage(message));
            return Task.FromResult(ChannelSendResult.Sent);
        }
    }

    private sealed class NoAutoInstaller : IToolAutoInstaller
    {
        public Task<ToolRequirementsDto> StartMissingRequiredAsync(ToolRequirementsDto tools, CancellationToken ct) => Task.FromResult(tools);
    }

    private sealed class SpyPublisher : INotificationPublisher
    {
        public List<NotificationRequest> Requests { get; } = [];

        public void Publish(NotificationRequest request) => Requests.Add(request);
    }

    private sealed class FixedTools(ToolRequirementsDto result) : IToolRequirementsService
    {
        public Task<ToolRequirementsDto> GetAsync(CancellationToken ct) => Task.FromResult(result);

        public Task<ToolRequirementsDto> CheckAsync(CancellationToken ct) => Task.FromResult(result);
    }
}
