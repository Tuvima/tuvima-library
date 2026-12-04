using System.Net;
using System.Text.Json;
using MediaEngine.Api.Services.Events;
using MediaEngine.Api.Services.WatchTogether;
using MediaEngine.Api.Services.Webhooks;
using MediaEngine.Application.Approvals;
using MediaEngine.Application.Events;
using MediaEngine.Application.WatchTogether;
using MediaEngine.Application.Webhooks;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Watch Together announcements out (spec v2 WP7), from a real room through the announcer and the real webhook sender to a stand-in receiver
/// that checks the signature, and to a stand-in notification service. A real temporary data store; no chat anywhere.
/// </summary>
public sealed class WatchTogetherAnnouncementDeliveryTests : IDisposable
{
    private const string ReceiverUrl = "https://receiver.example.invalid/watch-together";
    private static readonly Guid Film = Guid.NewGuid();

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"watch-together-announce-{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly WatchTogetherClock _clock = new(new DateTimeOffset(2026, 12, 2, 20, 0, 0, TimeSpan.Zero));
    private readonly ApplicationWebhookRepository _webhooks;
    private readonly ApplicationEventRepository _events;
    private readonly ApplicationRepository _applications;
    private readonly ApprovalService _approvals;
    private readonly ApplicationWebhookService _management;
    private readonly ApplicationWebhookDispatcher _dispatcher;
    private readonly SignedReceiver _receiver = new();
    private readonly NotificationSpy _notifications = new();
    private readonly WatchTogetherAnnouncementSettingsSource _settings;
    private readonly WatchTogetherAnnouncer _announcer = new();
    private readonly WatchTogetherAnnouncementService _announcements;
    private readonly WatchTogetherSessionService _sessions;
    private readonly WatchTogetherPerson _host = WatchTogetherPeople.Person("Host");
    private readonly WatchTogetherPerson _guest = WatchTogetherPeople.Person("Guest");
    private readonly Guid _applicationId = Guid.NewGuid();
    private string _signingSecret = string.Empty;

    public WatchTogetherAnnouncementDeliveryTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_path);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _webhooks = new ApplicationWebhookRepository(_database);
        _events = new ApplicationEventRepository(_database);
        _applications = new ApplicationRepository(_database);
        var registry = new ApplicationEventRegistry(new PermissionRegistry());
        var authorizer = new ApplicationEventDeliveryAuthorizer(_applications, new PermissionRegistry(), registry);
        _approvals = new ApprovalService(new ApprovalRecordRepository(_database), new ProfileRepository(_database), _applications, new PermissionRegistry(), _clock);
        _management = new ApplicationWebhookService(
            _webhooks, _applications, _events, authorizer, registry, new WebhookDestinationPolicy(new PublicDns()),
            new EphemeralDataProtectionProvider(), _clock, _approvals);
        _dispatcher = new ApplicationWebhookDispatcher(_webhooks, _events, authorizer, _management, _receiver, _clock);
        _settings = new WatchTogetherAnnouncementSettingsSource(new NotificationRepository(_database), _clock, NullLogger<WatchTogetherAnnouncementSettingsSource>.Instance);
        var producer = new ApplicationEventProducer(_database, new ApplicationEventOutboxWriter(), registry, new VaultLibraryRepository(_database));
        _announcements = new WatchTogetherAnnouncementService(
            _settings, new ProfileRepository(_database), new WatchTogetherTitleReadRepository(_database), _notifications, producer, _clock,
            NullLogger<WatchTogetherAnnouncementService>.Instance);
        _sessions = new WatchTogetherSessionService(NullWatchTogetherPublisher.Instance, _clock, _announcer);
    }

    private async Task ConnectReceiverAsync(params string[] eventTypes)
    {
        await _applications.InsertApplicationAsync(new()
        {
            Id = _applicationId,
            Name = "Watch together receiver",
            ApplicationType = ApplicationType.ServerIntegration,
            CreatedAt = _clock.GetUtcNow(),
            UpdatedAt = _clock.GetUtcNow(),
        }, new HashSet<ApplicationPermissionId> { ApplicationPermissionIds.EventsSubscribe, ApplicationPermissionIds.PlaybackSessionsRead });
        var hash = _approvals.PreviewWebhook(new Uri(ReceiverUrl), eventTypes, false, "").StatementHash;
        var created = await _management.SaveAsync(
            _applicationId, null, new(ReceiverUrl, eventTypes, false, true, null, hash), new RequestAuthority(PrincipalKind.Human, true, Guid.NewGuid(), Guid.NewGuid()), default);
        _signingSecret = created.SigningSecret!;
    }

    /// <summary>Hands everything the room announced to the announcement service (the worker's job) and then runs one webhook delivery cycle.</summary>
    private async Task DeliverAsync()
    {
        while (_announcer.Reader.TryRead(out var announcement))
        {
            await _announcements.AnnounceAsync(announcement, default);
        }

        await _dispatcher.TickAsync(default);
    }

    private Guid StartTogether()
    {
        var id = _sessions.Create(_host, Film, hostOnlyControl: false).Value!.SessionId;
        Assert.True(_sessions.Invite(id, _host.ProfileId, _guest.ProfileId).IsOk);
        Assert.True(_sessions.Join(id, _guest).IsOk);
        return id;
    }

    private Received Single(string eventType) => Assert.Single(_receiver.Received, call => call.EventType == eventType);

    private static WatchTogetherControlRequestDto Do(string action, double? position = null) => new() { Action = action, PositionSeconds = position };

    // ---- signed webhooks ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AWebhookReceiver_GetsSignedEventsForStartJoinPauseAndLeave()
    {
        await ConnectReceiverAsync(WatchTogetherAnnouncementEvents.All.ToArray());
        var id = StartTogether();
        _sessions.Control(id, _guest.ProfileId, Do(WatchTogetherControlActions.Pause));
        _sessions.Leave(id, _guest.ProfileId);

        await DeliverAsync();

        // A delivery cycle sends the events it finds in no promised order (receivers order them by their time), so they are compared as a set.
        Assert.Equal(
            [WatchTogetherAnnouncementEvents.Joined, WatchTogetherAnnouncementEvents.Left, WatchTogetherAnnouncementEvents.PlaybackChanged, WatchTogetherAnnouncementEvents.Started],
            _receiver.Received.Select(call => call.EventType).Order(StringComparer.Ordinal));
        Assert.All(_receiver.Received, call =>
        {
            Assert.True(call.SignatureIsValid(_signingSecret), "Every announcement is signed with the webhook's secret.");
            Assert.Equal(id.ToString("D"), call.SubjectId);
            Assert.Equal(WatchTogetherAnnouncementEvents.SubjectType, call.SubjectType);
        });
        var joined = Single(WatchTogetherAnnouncementEvents.Joined).Payload;
        Assert.Equal("Guest", joined.GetProperty("actor").GetString());
        Assert.Equal(["Host", "Guest"], joined.GetProperty("members").EnumerateArray().Select(name => name.GetString()));
        var paused = Single(WatchTogetherAnnouncementEvents.PlaybackChanged).Payload;
        Assert.Equal("pause", paused.GetProperty("action").GetString());
        Assert.Equal("Guest", paused.GetProperty("actor").GetString());
        Assert.Equal("Guest", Single(WatchTogetherAnnouncementEvents.Left).Payload.GetProperty("actor").GetString());
    }

    [Fact]
    public async Task TheEndOfASession_IsAnnouncedWithItsReason()
    {
        await ConnectReceiverAsync(WatchTogetherAnnouncementEvents.Ended);
        var id = _sessions.Create(_host, Film, hostOnlyControl: false).Value!.SessionId;

        _sessions.Leave(id, _host.ProfileId);
        await DeliverAsync();

        var ended = Assert.Single(_receiver.Received);
        Assert.Equal(WatchTogetherAnnouncementEvents.Ended, ended.EventType);
        Assert.Equal("everyone-left", ended.Payload.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Titles_AreLeftOutOfEveryEvent_UntilTheAdministratorAllowsThem()
    {
        SeedFilm("Dune: Part Two");
        await ConnectReceiverAsync(WatchTogetherAnnouncementEvents.Started);

        _sessions.Create(_host, Film, hostOnlyControl: false);
        await DeliverAsync();

        var call = Assert.Single(_receiver.Received);
        Assert.False(call.Payload.TryGetProperty("title", out _));
        Assert.DoesNotContain("Dune", call.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Dune", Assert.Single(_notifications.Requests).Detail, StringComparison.Ordinal);

        var allowed = await _settings.LoadAsync();
        allowed.AllowTitles = true;
        await _settings.SaveAsync(allowed);
        _sessions.Create(WatchTogetherPeople.Person("Other"), Film, hostOnlyControl: false);
        await DeliverAsync();

        Assert.Equal("Dune: Part Two", _receiver.Received[^1].Payload.GetProperty("title").GetString());
        Assert.Contains("Dune: Part Two", _notifications.Requests[^1].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TurnAllOff_BlocksTheNotificationLineAndTheWebhookForEveryEvent()
    {
        await ConnectReceiverAsync(WatchTogetherAnnouncementEvents.All.ToArray());
        var off = await _settings.LoadAsync();
        off.AllOff = true;
        await _settings.SaveAsync(off);

        var id = StartTogether();
        _sessions.Control(id, _guest.ProfileId, Do(WatchTogetherControlActions.Pause));
        _sessions.Leave(id, _guest.ProfileId);
        _sessions.Leave(id, _host.ProfileId);
        await DeliverAsync();

        Assert.Empty(_receiver.Received);
        Assert.Empty(_notifications.Requests);
        Assert.Empty(await _events.ReadAfterAsync(0, 100));
    }

    [Fact]
    public async Task APlayAndPause_AreAlwaysAnnounced_ButABurstOfSkipsIsAnnouncedOnce()
    {
        await ConnectReceiverAsync(WatchTogetherAnnouncementEvents.PlaybackChanged);
        var id = StartTogether();

        _sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Play));
        _sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Seek, 60));
        _sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Seek, 120));
        _sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Pause));
        _clock.Advance(TimeSpan.FromSeconds(11));
        _sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Seek, 200));
        await DeliverAsync();

        Assert.Equal(
            ["pause", "play", "seek", "seek"],
            _receiver.Received.Select(call => call.Payload.GetProperty("action").GetString()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ChoosingSomethingNew_IsAnnouncedAsAPlaybackChange()
    {
        await ConnectReceiverAsync(WatchTogetherAnnouncementEvents.PlaybackChanged);
        var id = StartTogether();

        _sessions.ChangeTitle(id, _guest.ProfileId, Guid.NewGuid(), []);
        await DeliverAsync();

        var call = Assert.Single(_receiver.Received);
        Assert.Equal("change_title", call.Payload.GetProperty("action").GetString());
        Assert.Equal("Guest", call.Payload.GetProperty("actor").GetString());
    }

    [Fact]
    public async Task AKidsSessionAParentSilenced_IsNeverAnnounced()
    {
        await ConnectReceiverAsync(WatchTogetherAnnouncementEvents.All.ToArray());
        var kidProfile = new MediaEngine.Domain.Aggregates.Profile
        {
            Id = _guest.ProfileId,
            DisplayName = "Guest",
            Role = MediaEngine.Domain.Enums.ProfileRole.RestrictedProfile,
            CreatedAt = _clock.GetUtcNow(),
        };
        await SeedProfileAsync(kidProfile);
        var silenced = await _settings.LoadAsync();
        silenced.SilencedKidProfileIds.Add(_guest.ProfileId);
        await _settings.SaveAsync(silenced);

        var id = StartTogether();
        _sessions.Control(id, _host.ProfileId, Do(WatchTogetherControlActions.Pause));
        _sessions.Leave(id, _guest.ProfileId);
        await DeliverAsync();

        // The room started before the Kid's profile joined, so its start was announced; nothing from the moment they were in it was.
        Assert.Equal([WatchTogetherAnnouncementEvents.Started], _receiver.Received.Select(call => call.EventType));
        Assert.Single(_notifications.Requests);
    }

    // ---- the one event list -------------------------------------------------------------------------------------------------

    [Fact]
    public void TheFiveEvents_AreInTheOneEventList_AndRouteNowhereUntilTheAdministratorChoosesAPlace()
    {
        var registry = new ApplicationEventRegistry(new PermissionRegistry());

        foreach (var eventType in WatchTogetherAnnouncementEvents.All)
        {
            Assert.True(ApplicationEventRegistry.IsKnownType(eventType));
            Assert.True(registry.TryGet(eventType, out var definition));
            Assert.False(definition.IsLibraryScoped);
            Assert.False(definition.IsProfileScoped);
            var entry = LibraryEvents.Find(eventType)!;
            Assert.False(entry.PublishedByNotifications, "The announcer raises these with their own payload; the notification service must not also publish a bare one.");
            Assert.Empty(entry.Notification!.DefaultChannels);
            Assert.True(entry.Notification.AdminOnly);
            Assert.True(ApplicationEventRegistry.IsWatchActivity(eventType));
        }

        Assert.DoesNotContain(LibraryEvents.All, entry => entry.EventType.Contains("chat", StringComparison.OrdinalIgnoreCase) || entry.EventType.Contains("reaction", StringComparison.OrdinalIgnoreCase));
    }

    // ---- stand-ins -------------------------------------------------------------------------------------------------------------

    private void SeedFilm(string title)
    {
        using var connection = _database.CreateConnection();
        var work = Guid.NewGuid();
        var edition = Guid.NewGuid();
        Dapper.SqlMapper.Execute(connection, "INSERT INTO works(id,media_type) VALUES(@work,'Movies')", new { work });
        Dapper.SqlMapper.Execute(connection, "INSERT INTO editions(id,work_id,format_label) VALUES(@edition,@work,'4K')", new { edition, work });
        Dapper.SqlMapper.Execute(connection, "INSERT INTO media_assets(id,edition_id,content_hash,file_path_root) VALUES(@asset,@edition,@hash,@path)",
            new { asset = Film, edition, hash = Guid.NewGuid().ToString("N"), path = "/media/dune.mkv" });
        Dapper.SqlMapper.Execute(connection,
            "INSERT INTO canonical_values(entity_id,key,value,last_scored_at) VALUES(@work,'title',@title,@at)",
            new { work, title, at = _clock.GetUtcNow().ToString("O") });
    }

    private async Task SeedProfileAsync(MediaEngine.Domain.Aggregates.Profile profile)
    {
        var accountId = Guid.NewGuid();
        var account = new MediaEngine.Domain.Entities.Account
        {
            Id = accountId,
            SignInName = $"{accountId:N}@example.com",
            NormalizedSignInName = $"{accountId:N}@EXAMPLE.COM",
            IsEnabled = true,
            AuthorizationVersion = 1,
            CreatedAt = _clock.GetUtcNow(),
            UpdatedAt = _clock.GetUtcNow(),
        };
        await new AccountRepository(_database).CreateAccountAsync(
            account, new TestGrant(accountId, profile.Id), newProfile: profile, householdId: null, newHouseholdName: "Kids household");
    }

    private sealed class NotificationSpy : INotificationPublisher
    {
        public List<NotificationRequest> Requests { get; } = [];
        public void Publish(NotificationRequest request) => Requests.Add(request);
    }

    private sealed class PublicDns : IWebhookDnsResolver
    {
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Task.FromResult(new[] { IPAddress.Parse("8.8.8.8") });
    }

    /// <summary>One request the stand-in receiver got, with what it needs to check the signature.</summary>
    private sealed record Received(string EventType, string SubjectType, string SubjectId, string Body, long Timestamp, string Signature, JsonElement Payload)
    {
        public bool SignatureIsValid(string secret) =>
            string.Equals(Signature, WebhookSignature.Sign(secret, Timestamp, System.Text.Encoding.UTF8.GetBytes(Body)), StringComparison.Ordinal);
    }

    /// <summary>
    /// A webhook receiver that is the real sending step (headers and signature) pointed at a handler instead of the network, so what the
    /// receiver sees is exactly what a real one would.
    /// </summary>
    private sealed class SignedReceiver : IWebhookTransport
    {
        public List<Received> Received { get; } = [];

        public async Task<WebhookSendResult> SendAsync(string url, bool allowLocalNetwork, string secret, Guid deliveryId, Guid eventId, ReadOnlyMemory<byte> body, CancellationToken ct)
        {
            using var client = new HttpClient(new CapturingHandler(this));
            return await WebhookTransport.SendRequestAsync(client, new Uri(url), secret, deliveryId, eventId, body, 1_000_000, ct);
        }

        private sealed class CapturingHandler(SignedReceiver owner) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                var text = await request.Content!.ReadAsStringAsync(ct);
                using var document = JsonDocument.Parse(text);
                var root = document.RootElement;
                owner.Received.Add(new Received(
                    root.GetProperty("event_type").GetString()!,
                    root.GetProperty("subject").GetProperty("type").GetString()!,
                    root.GetProperty("subject").GetProperty("id").GetString()!,
                    text,
                    long.Parse(request.Headers.GetValues("Tuvima-Timestamp").Single(), System.Globalization.CultureInfo.InvariantCulture),
                    request.Headers.GetValues("Tuvima-Signature").Single(),
                    root.GetProperty("payload").Clone()));
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
        }
    }

    public void Dispose()
    {
        using (var connection = _database.CreateConnection())
        {
            SqliteConnection.ClearPool(connection);
        }

        _database.Dispose();
        File.Delete(_path);
    }
}
