using System.Collections.Concurrent;
using System.Security.Claims;
using MediaEngine.Api.Realtime;
using MediaEngine.Api.Services.WatchTogether;
using MediaEngine.Application.WatchTogether;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Watch Together over the live channel: a connection only ever receives a room it is a member of, and an invitation reaches only the
/// invited person's own sessions. Real temp data store for people and sign-in sessions; the hub's clients are a hand-written recorder.
/// </summary>
public sealed class WatchTogetherLiveChannelTests : IDisposable
{
    private static readonly Guid Film = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 20, 0, 0, TimeSpan.Zero);

    private readonly string _databasePath;
    private readonly DatabaseConnection _database;
    private readonly AccountRepository _accounts;
    private readonly IdentityRepository _identities;
    private readonly RecordingHubClients _clients = new();
    private readonly IntercomAudienceRegistry _registry = new();
    private readonly WatchTogetherLiveChannel _channel;
    private readonly WatchTogetherSessionService _sessions;
    private readonly WatchTogetherClock _clock = new(Now);

    public WatchTogetherLiveChannelTests()
    {
        DapperConfiguration.Configure();
        _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_watch_together_live_{Guid.NewGuid():N}.db");
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _accounts = new AccountRepository(_database);
        _identities = new IdentityRepository(_database);
        _channel = new WatchTogetherLiveChannel(new RecordingHub(_clients), _registry, _identities, _clock, NullLogger<WatchTogetherLiveChannel>.Instance);
        _sessions = new WatchTogetherSessionService(_channel, _clock, MediaEngine.Application.WatchTogether.NullWatchTogetherAnnouncer.Instance);
    }

    [Fact]
    public async Task AMember_SubscribesAndReceivesTheRoomNowAndOnEveryChange()
    {
        var host = await SignInAsync("Host", "conn-host");
        var room = _sessions.Create(host.Person, Film, false).Value!;
        var hub = HubFor(host);

        await hub.WatchTogetherSubscribe(room.SessionId);
        _sessions.Control(room.SessionId, host.Person.ProfileId, new WatchTogetherControlRequestDto { Action = WatchTogetherControlActions.Play });
        await Task.Delay(50);

        var received = _clients.Sent("conn-host", WatchTogetherClientMethods.SessionChanged).Cast<WatchTogetherSessionDto>().ToList();
        Assert.Equal(room.SessionId, received.First().SessionId);
        Assert.Equal(WatchTogetherPlayStates.Playing, received.Last().State);
    }

    [Fact]
    public async Task APersonWhoIsNotInTheRoom_CannotSubscribeAndReceivesNothing()
    {
        var host = await SignInAsync("Host", "conn-host");
        var outsider = await SignInAsync("Outsider", "conn-outsider");
        var room = _sessions.Create(host.Person, Film, false).Value!;
        await HubFor(host).WatchTogetherSubscribe(room.SessionId);

        await Assert.ThrowsAsync<HubException>(() => HubFor(outsider).WatchTogetherSubscribe(room.SessionId));
        _sessions.Control(room.SessionId, host.Person.ProfileId, new WatchTogetherControlRequestDto { Action = WatchTogetherControlActions.Play });
        await Task.Delay(50);

        Assert.Empty(_clients.Sent("conn-outsider", WatchTogetherClientMethods.SessionChanged));
        Assert.NotEmpty(_clients.Sent("conn-host", WatchTogetherClientMethods.SessionChanged));
    }

    [Fact]
    public async Task AnInvitedButNotJoinedPerson_CannotSubscribeUntilTheyJoin()
    {
        var host = await SignInAsync("Host", "conn-host");
        var friend = await SignInAsync("Friend", "conn-friend");
        var room = _sessions.Create(host.Person, Film, false).Value!;
        _sessions.Invite(room.SessionId, host.Person.ProfileId, friend.Person.ProfileId);

        await Assert.ThrowsAsync<HubException>(() => HubFor(friend).WatchTogetherSubscribe(room.SessionId));
        _sessions.Join(room.SessionId, friend.Person);
        await HubFor(friend).WatchTogetherSubscribe(room.SessionId);

        Assert.NotEmpty(_clients.Sent("conn-friend", WatchTogetherClientMethods.SessionChanged));
    }

    [Fact]
    public async Task AConnectionWithNoSignedInSession_CannotSubscribe()
    {
        var host = await SignInAsync("Host", "conn-host");
        var room = _sessions.Create(host.Person, Film, false).Value!;
        var hub = HubFor(host);
        await hub.WatchTogetherSubscribe(room.SessionId);

        var noSession = new Intercom(_channel, _sessions, _identities, _clock)
        {
            Context = new FakeHubContext("conn-nothing", new Dictionary<object, object?>()),
            Clients = _clients.CallerClients("conn-nothing"),
        };
        await Assert.ThrowsAsync<HubException>(() => noSession.WatchTogetherSubscribe(room.SessionId));
    }

    [Fact]
    public async Task AfterLeaving_TheConnectionStopsReceivingTheRoom()
    {
        var host = await SignInAsync("Host", "conn-host");
        var friend = await SignInAsync("Friend", "conn-friend");
        var room = _sessions.Create(host.Person, Film, false).Value!;
        _sessions.Invite(room.SessionId, host.Person.ProfileId, friend.Person.ProfileId);
        _sessions.Join(room.SessionId, friend.Person);
        await HubFor(host).WatchTogetherSubscribe(room.SessionId);
        await HubFor(friend).WatchTogetherSubscribe(room.SessionId);
        var before = _clients.Sent("conn-friend", WatchTogetherClientMethods.SessionChanged).Count;

        _sessions.Leave(room.SessionId, friend.Person.ProfileId);
        _sessions.Control(room.SessionId, host.Person.ProfileId, new WatchTogetherControlRequestDto { Action = WatchTogetherControlActions.Play });
        await Task.Delay(50);

        Assert.Equal(before, _clients.Sent("conn-friend", WatchTogetherClientMethods.SessionChanged).Count);
    }

    [Fact]
    public async Task WhenTheRoomEnds_EverySubscriberIsToldAndDropped()
    {
        var host = await SignInAsync("Host", "conn-host");
        var friend = await SignInAsync("Friend", "conn-friend");
        var room = _sessions.Create(host.Person, Film, true).Value!;
        _sessions.Invite(room.SessionId, host.Person.ProfileId, friend.Person.ProfileId);
        _sessions.Join(room.SessionId, friend.Person);
        await HubFor(friend).WatchTogetherSubscribe(room.SessionId);

        _sessions.Leave(room.SessionId, host.Person.ProfileId);
        await Task.Delay(50);

        var ended = Assert.Single(_clients.Sent("conn-friend", WatchTogetherClientMethods.SessionEnded));
        Assert.Equal(room.SessionId, ((WatchTogetherEndedDto)ended).SessionId);
        Assert.Null(_sessions.Get(room.SessionId, friend.Person.ProfileId).Value);
    }

    [Fact]
    public async Task AnInvitation_ReachesOnlyTheInvitedPersonsOwnSessions()
    {
        var host = await SignInAsync("Host", "conn-host");
        var friend = await SignInAsync("Friend", "conn-friend");
        var friendsTv = await SignInAsync("Friend", "conn-friend-tv", existing: friend);
        var other = await SignInAsync("Other", "conn-other");
        var room = _sessions.Create(host.Person, Film, false).Value!;

        _sessions.Invite(room.SessionId, host.Person.ProfileId, friend.Person.ProfileId);
        await Task.Delay(100);

        Assert.Single(_clients.Sent("conn-friend", WatchTogetherClientMethods.Invited));
        Assert.Single(_clients.Sent("conn-friend-tv", WatchTogetherClientMethods.Invited));
        Assert.Empty(_clients.Sent("conn-other", WatchTogetherClientMethods.Invited));
        Assert.Empty(_clients.Sent("conn-host", WatchTogetherClientMethods.Invited));
        Assert.NotNull(friendsTv);
        Assert.NotNull(other);
    }

    [Fact]
    public async Task ThePresenceList_NamesTheProfilesThatHaveAConnectionOpen()
    {
        var host = await SignInAsync("Host", "conn-host");
        await SignInAsync("Friend", "conn-friend");

        var online = await _channel.OnlineProfileIdsAsync();

        Assert.Contains(host.Person.ProfileId, online);
        Assert.Equal(2, online.Count);
    }

    // ---- helpers -----------------------------------------------------------------------------------------------------

    private sealed record SignedIn(WatchTogetherPerson Person, Guid SessionId, string ConnectionId);

    private Intercom HubFor(SignedIn person) => new(_channel, _sessions, _identities, _clock)
    {
        Context = new FakeHubContext(person.ConnectionId, new Dictionary<object, object?> { ["IntercomSessionId"] = person.SessionId }),
        Clients = _clients.CallerClients(person.ConnectionId),
    };

    private async Task<SignedIn> SignInAsync(string name, string connectionId, SignedIn? existing = null)
    {
        WatchTogetherPerson person;
        if (existing is null)
        {
            var id = Guid.NewGuid();
            var profile = new Profile { Id = Guid.NewGuid(), DisplayName = name, Role = ProfileRole.StandardUser, CreatedAt = Now };
            var account = new Account
            {
                Id = id,
                SignInName = $"{id:N}@example.com",
                NormalizedSignInName = $"{id:N}@EXAMPLE.COM",
                IsEnabled = true,
                AuthorizationVersion = 1,
                CreatedAt = Now,
                UpdatedAt = Now,
            };
            await _accounts.CreateAccountAsync(account, new TestGrant(id, profile.Id), newProfile: profile, newHouseholdName: $"{name} household");
            person = new WatchTogetherPerson(profile.Id, id, name, profile.AvatarColor);
        }
        else
        {
            person = existing.Person;
        }

        var sessionId = Guid.NewGuid();
        await _identities.InsertSessionAsync(new AuthSession
        {
            Id = sessionId,
            AccountId = person.AccountId,
            ActiveProfileId = person.ProfileId,
            TokenHash = $"hash-{sessionId:N}",
            DeviceId = connectionId,
            DeviceName = connectionId,
            Client = "Test",
            AuthenticationMethod = "Password",
            SecurityStamp = "stamp",
            CreatedAt = Now,
            LastSeenAt = Now,
            ExpiresAt = Now.AddHours(1),
        });
        _registry.Add(new IntercomAudienceConnection(connectionId, sessionId, person.AccountId));
        return new SignedIn(person, sessionId, connectionId);
    }

    public void Dispose()
    {
        _database.Dispose();
        TestTemp.ReleaseSqlitePool(_databasePath);
        try { File.Delete(_databasePath); }
        catch (IOException) { }
    }

    private sealed class RecordingHub(RecordingHubClients clients) : IHubContext<Intercom>
    {
        public IHubClients Clients => clients;
        public IGroupManager Groups => throw new NotSupportedException();
    }

    private sealed class RecordingHubClients : IHubClients
    {
        private readonly ConcurrentQueue<(string Connection, string Method, object? Payload)> _sent = new();

        public List<object> Sent(string connection, string method) =>
            _sent.Where(entry => entry.Connection == connection && entry.Method == method).Select(entry => entry.Payload!).ToList();

        public IHubCallerClients CallerClients(string connection) => new CallerClients(this, connection);

        public IClientProxy Client(string connectionId) => new Proxy(this, [connectionId]);

        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => new Proxy(this, connectionIds);

        public IClientProxy All => throw new NotSupportedException();
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IClientProxy Group(string groupName) => throw new NotSupportedException();
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();
        public IClientProxy User(string userId) => throw new NotSupportedException();
        public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotSupportedException();

        private sealed class Proxy(RecordingHubClients owner, IReadOnlyList<string> connections) : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
            {
                foreach (var connection in connections)
                {
                    owner._sent.Enqueue((connection, method, args.FirstOrDefault()));
                }

                return Task.CompletedTask;
            }
        }
    }

    private sealed class CallerClients(RecordingHubClients owner, string connection) : IHubCallerClients
    {
        public IClientProxy Caller => owner.Client(connection);
        public IClientProxy Others => throw new NotSupportedException();
        public IClientProxy OthersInGroup(string groupName) => throw new NotSupportedException();
        public IClientProxy All => throw new NotSupportedException();
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IClientProxy Client(string connectionId) => owner.Client(connectionId);
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => owner.Clients(connectionIds);
        public IClientProxy Group(string groupName) => throw new NotSupportedException();
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();
        public IClientProxy User(string userId) => throw new NotSupportedException();
        public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotSupportedException();
    }

    private sealed class FakeHubContext(string connectionId, IDictionary<object, object?> items) : HubCallerContext
    {
        public override string ConnectionId => connectionId;
        public override string? UserIdentifier => null;
        public override ClaimsPrincipal? User => null;
        public override IDictionary<object, object?> Items => items;
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;

        public override void Abort()
        {
        }
    }
}
