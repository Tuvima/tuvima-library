using System.Text.Json;
using MediaEngine.Application.WatchTogether;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Events;
using MediaEngine.Storage.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests.WatchTogether;

/// <summary>
/// What a Watch Together announcement says and where it goes (watch-together spec v2 D14, D15, D18, D20), with hand-written stand-ins for the
/// notification service, the webhook event list and the data store.
/// </summary>
public sealed class WatchTogetherAnnouncementServiceTests
{
    private static readonly Guid Film = Guid.NewGuid();
    private static readonly Guid SessionId = Guid.NewGuid();
    private static readonly WatchTogetherAnnouncedPerson Alex = new(Guid.NewGuid(), "Alex");
    private static readonly WatchTogetherAnnouncedPerson Bea = new(Guid.NewGuid(), "Bea");

    private readonly InMemorySettings _settings = new();
    private readonly Profiles _profiles = new();
    private readonly TitleReader _titles = new();
    private readonly NotificationSpy _notifications = new();
    private readonly EventSpy _events = new();
    private readonly WatchTogetherAnnouncementService _service;

    public WatchTogetherAnnouncementServiceTests() =>
        _service = new WatchTogetherAnnouncementService(
            _settings, _profiles, _titles, _notifications, _events, TimeProvider.System, NullLogger<WatchTogetherAnnouncementService>.Instance);

    private static WatchTogetherAnnouncement Started(params WatchTogetherAnnouncedPerson[] members) =>
        new(WatchTogetherAnnouncementEvents.Started, SessionId, Alex, members.Length == 0 ? [Alex] : members, Film);

    // ---- one plain line, names only ------------------------------------------------------------------------------------

    [Fact]
    public async Task AStartedSession_SendsOnePlainLineWithTheHostsNameAndNoTitle()
    {
        await _service.AnnounceAsync(Started(), default);

        var request = Assert.Single(_notifications.Requests);
        Assert.Equal(WatchTogetherAnnouncementEvents.Started, request.EventId);
        Assert.Equal("Alex started a Watch Together session.", request.Detail);
        Assert.True(request.DetailMayLeave);
        Assert.Equal(0, _titles.Reads);
    }

    [Fact]
    public async Task TheApplicationEvent_CarriesOnlyDisplayNames_AndNoTitleFieldByDefault()
    {
        await _service.AnnounceAsync(Started(Alex, Bea), default);

        var draft = Assert.Single(_events.Drafts);
        Assert.Equal(WatchTogetherAnnouncementEvents.Started, draft.EventType);
        Assert.Equal(WatchTogetherAnnouncementEvents.SubjectType, draft.Subject.Type);
        Assert.Equal(SessionId.ToString("D"), draft.Subject.Id);
        Assert.Null(draft.Subject.LibraryId);
        Assert.Null(draft.Subject.ProfileId);
        var payload = draft.Payload;
        Assert.Equal("Alex", payload.GetProperty("actor").GetString());
        Assert.Equal(["Alex", "Bea"], payload.GetProperty("members").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(2, payload.GetProperty("member_count").GetInt32());
        Assert.False(payload.TryGetProperty("title", out _));
    }

    [Fact]
    public async Task Titles_AreOffByDefault_EvenWhenTheFileIsKnown()
    {
        _titles.Title = "Dune: Part Two";

        foreach (var eventType in WatchTogetherAnnouncementEvents.All)
        {
            await _service.AnnounceAsync(new WatchTogetherAnnouncement(eventType, SessionId, Alex, [Alex, Bea], Film, Action: "pause", Reason: "idle"), default);
        }

        Assert.Equal(0, _titles.Reads);
        Assert.All(_notifications.Requests, request => Assert.DoesNotContain("Dune", request.Detail, StringComparison.Ordinal));
        Assert.All(_events.Drafts, draft => Assert.DoesNotContain("Dune", draft.Payload.GetRawText(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task WhenTheAdministratorAllowedTitles_TheLineAndTheEventNameTheFilm()
    {
        _settings.Current.AllowTitles = true;
        _titles.Title = "Dune: Part Two";

        await _service.AnnounceAsync(Started(), default);

        Assert.Equal("Alex started watching Dune: Part Two together.", Assert.Single(_notifications.Requests).Detail);
        Assert.Equal("Dune: Part Two", Assert.Single(_events.Drafts).Payload.GetProperty("title").GetString());
    }

    [Fact]
    public async Task WhenTheTitleCannotBeRead_TheAnnouncementStillGoesOutWithoutOne()
    {
        _settings.Current.AllowTitles = true;
        _titles.Throws = true;

        await _service.AnnounceAsync(Started(), default);

        Assert.Equal("Alex started a Watch Together session.", Assert.Single(_notifications.Requests).Detail);
        Assert.False(Assert.Single(_events.Drafts).Payload.TryGetProperty("title", out _));
    }

    // ---- turn all off ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TurnAllOff_StopsEveryAnnouncementBeforeAnythingIsLookedUp()
    {
        _settings.Current.AllOff = true;
        _settings.Current.AllowTitles = true;
        _titles.Title = "Dune: Part Two";

        foreach (var eventType in WatchTogetherAnnouncementEvents.All)
        {
            await _service.AnnounceAsync(new WatchTogetherAnnouncement(eventType, SessionId, Alex, [Alex], Film), default);
        }

        Assert.Empty(_notifications.Requests);
        Assert.Empty(_events.Drafts);
        Assert.Equal(0, _titles.Reads);
        Assert.Equal(0, _profiles.Reads);
    }

    [Fact]
    public async Task TurningAllOffBackOn_LetsAnnouncementsFlowAgain()
    {
        _settings.Current.AllOff = true;
        await _service.AnnounceAsync(Started(), default);
        _settings.Current.AllOff = false;

        await _service.AnnounceAsync(Started(), default);

        Assert.Single(_notifications.Requests);
        Assert.Single(_events.Drafts);
    }

    // ---- Kids profiles --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASessionWithAKidsProfileWhoseParentSwitchedAnnouncementsOff_IsNotAnnouncedAtAll()
    {
        _profiles.Add(Bea, kids: true);
        _settings.Current.SilencedKidProfileIds.Add(Bea.ProfileId);

        await _service.AnnounceAsync(Started(Alex, Bea), default);
        await _service.AnnounceAsync(new WatchTogetherAnnouncement(WatchTogetherAnnouncementEvents.Left, SessionId, Bea, [Alex], Film), default);

        Assert.Empty(_notifications.Requests);
        Assert.Empty(_events.Drafts);
    }

    [Fact]
    public async Task AKidsProfileTheParentLeftOn_IsAnnouncedLikeAnyoneElse()
    {
        _profiles.Add(Bea, kids: true);

        await _service.AnnounceAsync(Started(Alex, Bea), default);

        Assert.Single(_notifications.Requests);
        Assert.Single(_events.Drafts);
    }

    [Fact]
    public async Task AProfileListedAsSilencedThatIsNoLongerAKidsProfile_IsAnnounced()
    {
        _profiles.Add(Bea, kids: false);
        _settings.Current.SilencedKidProfileIds.Add(Bea.ProfileId);

        await _service.AnnounceAsync(Started(Alex, Bea), default);

        Assert.Single(_notifications.Requests);
    }

    // ---- names and lines --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ADisplayNameThatWouldPingAChatServer_IsMadeHarmlessInTheLineButKeptInTheEvent()
    {
        var sneaky = new WatchTogetherAnnouncedPerson(Guid.NewGuid(), "@everyone <@123>");

        await _service.AnnounceAsync(new WatchTogetherAnnouncement(WatchTogetherAnnouncementEvents.Started, SessionId, sneaky, [sneaky], Film), default);

        var line = Assert.Single(_notifications.Requests).Detail;
        Assert.DoesNotContain('@', line);
        Assert.DoesNotContain('<', line);
        Assert.DoesNotContain('>', line);
        Assert.Equal("@everyone <@123>", Assert.Single(_events.Drafts).Payload.GetProperty("actor").GetString());
    }

    [Fact]
    public async Task ALongNameWithLineBreaks_IsCutToOneShortLine()
    {
        var long_ = new WatchTogetherAnnouncedPerson(Guid.NewGuid(), "Alex\r\nSmith   " + new string('x', 200));

        await _service.AnnounceAsync(new WatchTogetherAnnouncement(WatchTogetherAnnouncementEvents.Started, SessionId, long_, [long_], Film), default);

        var line = Assert.Single(_notifications.Requests).Detail;
        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain('\r', line);
        Assert.True(line.Length < WatchTogetherAnnouncementService.MaxNameLength + 60);
        Assert.StartsWith("Alex Smith xxx", line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(WatchTogetherAnnouncementEvents.Joined, null, null, "Alex joined a Watch Together session.")]
    [InlineData(WatchTogetherAnnouncementEvents.Left, null, null, "Alex left a Watch Together session.")]
    [InlineData(WatchTogetherAnnouncementEvents.PlaybackChanged, WatchTogetherAnnouncedActions.Pause, null, "Alex paused a Watch Together session.")]
    [InlineData(WatchTogetherAnnouncementEvents.PlaybackChanged, WatchTogetherAnnouncedActions.Play, null, "Alex pressed play in a Watch Together session.")]
    [InlineData(WatchTogetherAnnouncementEvents.PlaybackChanged, WatchTogetherAnnouncedActions.Seek, null, "Alex skipped to a new place in a Watch Together session.")]
    [InlineData(WatchTogetherAnnouncementEvents.PlaybackChanged, WatchTogetherAnnouncedActions.ChangeTitle, null, "Alex chose something new to watch together.")]
    [InlineData(WatchTogetherAnnouncementEvents.Ended, null, "host-left", "A Watch Together session ended because the host left.")]
    [InlineData(WatchTogetherAnnouncementEvents.Ended, null, "everyone-left", "A Watch Together session ended because everyone left.")]
    public async Task EachEvent_ReadsAsOnePlainSentence(string eventType, string? action, string? reason, string expected)
    {
        await _service.AnnounceAsync(new WatchTogetherAnnouncement(eventType, SessionId, Alex, [Alex], Film, action, reason), default);

        Assert.Equal(expected, Assert.Single(_notifications.Requests).Detail);
        Assert.Equal(action, Assert.Single(_events.Drafts).Payload.TryGetProperty("action", out var found) && found.ValueKind == JsonValueKind.String ? found.GetString() : null);
    }

    // ---- nothing else leaves ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnUnknownEvent_IsDropped()
    {
        await _service.AnnounceAsync(new WatchTogetherAnnouncement("watch_together.chat_message", SessionId, Alex, [Alex], Film), default);

        Assert.Empty(_notifications.Requests);
        Assert.Empty(_events.Drafts);
    }

    [Fact]
    public async Task AWebhookProblem_NeverStopsTheNotificationLine()
    {
        _events.Throws = true;

        await _service.AnnounceAsync(Started(), default);

        Assert.Single(_notifications.Requests);
    }

    [Fact]
    public void ThereIsNoChatOrReactionEvent_AndNoFieldThatCouldCarryOne()
    {
        Assert.Equal(5, WatchTogetherAnnouncementEvents.All.Count);
        Assert.All(WatchTogetherAnnouncementEvents.All, id =>
        {
            Assert.StartsWith(WatchTogetherAnnouncementEvents.Prefix, id, StringComparison.Ordinal);
            Assert.DoesNotContain("chat", id, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("reaction", id, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("message", id, StringComparison.OrdinalIgnoreCase);
        });

        var fields = typeof(WatchTogetherAnnouncementPayload).GetProperties().Select(property => property.Name).Concat(
            typeof(WatchTogetherAnnouncement).GetProperties().Select(property => property.Name)).ToList();
        Assert.DoesNotContain(fields, field =>
            field.Contains("Chat", StringComparison.OrdinalIgnoreCase)
            || field.Contains("Message", StringComparison.OrdinalIgnoreCase)
            || field.Contains("Reaction", StringComparison.OrdinalIgnoreCase)
            || field.Contains("Text", StringComparison.OrdinalIgnoreCase));
    }

    // ---- hand-written stand-ins -----------------------------------------------------------------------------------------------

    private sealed class InMemorySettings : IWatchTogetherAnnouncementSettingsSource
    {
        public WatchTogetherAnnouncementSettings Current { get; } = new();
        public Task<WatchTogetherAnnouncementSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(Current);
        public Task SaveAsync(WatchTogetherAnnouncementSettings settings, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Profiles : IProfileRepository
    {
        private readonly Dictionary<Guid, Profile> _byId = [];
        public int Reads { get; private set; }

        public void Add(WatchTogetherAnnouncedPerson person, bool kids) => _byId[person.ProfileId] = new Profile
        {
            Id = person.ProfileId,
            DisplayName = person.DisplayName,
            Role = kids ? ProfileRole.RestrictedProfile : ProfileRole.StandardUser,
        };

        public Task<IReadOnlyList<Profile>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Profile>>([.. _byId.Values]);

        public Task<Profile?> GetByIdAsync(Guid id, CancellationToken ct = default)
        {
            Reads++;
            return Task.FromResult(_byId.GetValueOrDefault(id));
        }

        public Task<bool> UpdateAsync(Profile profile, CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class TitleReader : IWatchTogetherTitleReadRepository
    {
        public string? Title { get; set; }
        public bool Throws { get; set; }
        public int Reads { get; private set; }

        public Task<string?> GetTitleAsync(Guid assetId, CancellationToken ct = default)
        {
            Reads++;
            return Throws ? throw new InvalidOperationException("The data store is busy.") : Task.FromResult(Title);
        }
    }

    private sealed class NotificationSpy : INotificationPublisher
    {
        public List<NotificationRequest> Requests { get; } = [];
        public void Publish(NotificationRequest request) => Requests.Add(request);
    }

    private sealed class EventSpy : IApplicationEventProducer
    {
        public List<ApplicationEventDraft> Drafts { get; } = [];
        public bool Throws { get; set; }

        public Task PublishAsync(ApplicationEventDraft value, CancellationToken ct = default)
        {
            if (Throws)
            {
                throw new InvalidOperationException("The event list is unavailable.");
            }

            Drafts.Add(value);
            return Task.CompletedTask;
        }
    }
}
