using Dapper;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.View;
using MediaEngine.Application.View;
using MediaEngine.Contracts.Paging;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Storage;
using MediaEngine.TestSupport;

namespace MediaEngine.Api.Tests;

/// <summary>"Other people" (B10c): server administrators read other households' photos, read-only, and it is recorded.</summary>
public sealed class ViewOtherPeopleTests
{
    private static readonly Guid HomeHousehold = Guid.NewGuid();
    private static readonly Guid OtherHousehold = Guid.NewGuid();

    [Fact]
    public async Task ServerAdministratorCanResolveAnotherHouseholdsSpace_AndItIsMarkedOther()
    {
        var admin = State(HomeHousehold);
        var stranger = State(OtherHousehold);
        var resolver = new ViewScopeResolver(new ViewScopeResolverTests.ScopeStore(admin, stranger));

        var resolution = Assert.IsType<ViewScopeResolution>(await resolver.ResolveAsync(
            ServerAdministrator(admin), ViewScopeRequest.ForProfile(stranger.Policy.ProfileId)));

        Assert.Equal(ViewScopeKind.Profile, resolution.Scope.Kind);
        Assert.Equal(OtherHousehold, resolution.Scope.OtherHouseholdId);
        Assert.True(resolution.Scope.IsOtherHousehold);
    }

    [Fact]
    public async Task ARememberedSelectionNeverOpensAnotherHousehold()
    {
        var admin = State(HomeHousehold);
        var stranger = State(OtherHousehold);
        var resolver = new ViewScopeResolver(new ViewScopeResolverTests.ScopeStore(admin, stranger));

        var fallback = Assert.IsType<ViewScopeResolution>(await resolver.ResolveAsync(
            ServerAdministrator(admin), ViewScopeRequest.ForProfile(stranger.Policy.ProfileId),
            allowStaleSelectionFallback: true));

        Assert.Equal(ViewScopeKind.Mine, fallback.Scope.Kind);
        Assert.False(fallback.Scope.IsOtherHousehold);
        Assert.True(fallback.Scope.WasFallback);
    }

    [Fact]
    public async Task HouseholdAdministratorsMembersAndAppsCannotResolveAnotherHouseholdsSpace()
    {
        var caller = State(HomeHousehold);
        var stranger = State(OtherHousehold);
        var resolver = new ViewScopeResolver(new ViewScopeResolverTests.ScopeStore(caller, stranger));
        var request = ViewScopeRequest.ForProfile(stranger.Policy.ProfileId);

        var householdAdmin = Human(caller) with { ActiveProfileIsHouseholdAdministrator = true, ActiveProfileHouseholdId = HomeHousehold };
        Assert.Null(await resolver.ResolveAsync(householdAdmin, request));
        Assert.Null(await resolver.ResolveAsync(Human(caller), request));
        Assert.Null(await resolver.ResolveAsync(
            ServerAdministrator(caller) with { PrincipalKind = PrincipalKind.DelegatedUserClient, ApplicationId = Guid.NewGuid() },
            request));
    }

    [Fact]
    public async Task ChildProfileOfAServerAdministratorCannotBrowseOtherHouseholds()
    {
        var caller = State(HomeHousehold);
        var stranger = State(OtherHousehold);
        var resolver = new ViewScopeResolver(new ViewScopeResolverTests.ScopeStore(caller, stranger));

        Assert.Null(await resolver.ResolveAsync(
            ServerAdministrator(caller) with { ActiveProfileIsRestricted = true },
            ViewScopeRequest.ForProfile(stranger.Policy.ProfileId)));
    }

    [Fact]
    public async Task OtherSharedLibraryResolvesOnlyForServerAdministratorsAndOnlyForOtherHouseholds()
    {
        var admin = State(HomeHousehold);
        var own = State(HomeHousehold);
        var stranger = State(OtherHousehold);
        var resolver = new ViewScopeResolver(new ViewScopeResolverTests.ScopeStore(admin, own, stranger));

        var resolution = Assert.IsType<ViewScopeResolution>(await resolver.ResolveAsync(
            ServerAdministrator(admin), ViewScopeRequest.ForOtherShared(stranger.Policy.ProfileId)));
        Assert.Equal(ViewScopeKind.Shared, resolution.Scope.Kind);
        Assert.Equal(OtherHousehold, resolution.Scope.OtherHouseholdId);
        Assert.Equal(stranger.Policy.ProfileId, resolution.Scope.OtherViaProfileId);

        Assert.Null(await resolver.ResolveAsync(Human(admin), ViewScopeRequest.ForOtherShared(stranger.Policy.ProfileId)));
        Assert.Null(await resolver.ResolveAsync(
            ServerAdministrator(admin), ViewScopeRequest.ForOtherShared(own.Policy.ProfileId)));
    }

    [Fact]
    public async Task OpeningAnotherHouseholdIsRecordedAndNeverAllowsChanges()
    {
        var admin = State(HomeHousehold);
        var stranger = State(OtherHousehold);
        var resolver = new ViewScopeResolver(new ViewScopeResolverTests.ScopeStore(admin, stranger));
        var auditor = new CapturingAuditor();
        var authorization = new ViewResourceAuthorizationService(
            resolver, new NoResources(), new TestAllowAuthorizationEvaluator(), auditor);
        var request = ViewScopeRequest.ForProfile(stranger.Policy.ProfileId);

        var opened = await authorization.AuthorizeAsync(ServerAdministrator(admin),
            new ViewResourceRequest(request, ViewResourceKind.Search, null));
        Assert.True(opened.IsAllowed);
        Assert.Single(auditor.Scopes);

        foreach (var kind in new[] { ViewResourceKind.Gallery, ViewResourceKind.Upload })
        {
            Assert.False((await authorization.AuthorizeAsync(ServerAdministrator(admin),
                new ViewResourceRequest(request, kind, null, ViewResourceAction.Manage))).IsAllowed);
        }

        Assert.False((await authorization.AuthorizeAsync(ServerAdministrator(admin),
            new ViewResourceRequest(request, ViewResourceKind.Gallery, null))).IsAllowed);
        Assert.Single(auditor.Scopes);
    }

    [Fact]
    public async Task LockedAdministratorScreensRefuseOtherPeopleAndNothingIsRecorded()
    {
        var admin = State(HomeHousehold);
        var stranger = State(OtherHousehold);
        var resolver = new ViewScopeResolver(new ViewScopeResolverTests.ScopeStore(admin, stranger));
        var auditor = new CapturingAuditor();
        var authorization = new ViewResourceAuthorizationService(
            resolver, new NoResources(), new LockedEvaluator(), auditor);

        var decision = await authorization.AuthorizeAsync(ServerAdministrator(admin),
            new ViewResourceRequest(ViewScopeRequest.ForProfile(stranger.Policy.ProfileId), ViewResourceKind.Search, null));

        Assert.Equal(ViewAccessOutcome.Forbidden, decision.Outcome);
        Assert.Empty(auditor.Scopes);
    }

    [Fact]
    public async Task WithoutAWayToRecordItNothingIsShown()
    {
        var admin = State(HomeHousehold);
        var stranger = State(OtherHousehold);
        var resolver = new ViewScopeResolver(new ViewScopeResolverTests.ScopeStore(admin, stranger));
        var authorization = new ViewResourceAuthorizationService(resolver, new NoResources(), new TestAllowAuthorizationEvaluator());

        var decision = await authorization.AuthorizeAsync(ServerAdministrator(admin),
            new ViewResourceRequest(ViewScopeRequest.ForProfile(stranger.Policy.ProfileId), ViewResourceKind.Search, null));

        Assert.Equal(ViewAccessOutcome.Forbidden, decision.Outcome);
    }

    [Fact]
    public async Task HiddenPhotosStayHiddenFromAServerAdministratorBrowsingAnotherHousehold()
    {
        var admin = State(HomeHousehold);
        var stranger = State(OtherHousehold);
        var resolver = new ViewScopeResolver(new ViewScopeResolverTests.ScopeStore(admin, stranger));
        var libraryId = stranger.PersonalSpace!.LibraryId;
        var hidden = new ViewResourceDescriptor(ViewResourceKind.Asset, Guid.NewGuid(), stranger.Policy.ProfileId, libraryId, Hidden: true);
        var visible = new ViewResourceDescriptor(ViewResourceKind.Asset, Guid.NewGuid(), stranger.Policy.ProfileId, libraryId);
        var authorization = new ViewResourceAuthorizationService(
            resolver, new NoResources(hidden, visible), new TestAllowAuthorizationEvaluator(), new CapturingAuditor());
        var scope = ViewScopeRequest.ForProfile(stranger.Policy.ProfileId);

        Assert.Equal(ViewAccessOutcome.NotFound, (await authorization.AuthorizeAsync(ServerAdministrator(admin),
            new ViewResourceRequest(scope, ViewResourceKind.Asset, hidden.ResourceId))).Outcome);
        Assert.True((await authorization.AuthorizeAsync(ServerAdministrator(admin),
            new ViewResourceRequest(scope, ViewResourceKind.Asset, visible.ResourceId))).IsAllowed);
    }

    [Fact]
    public async Task AnotherHouseholdsSpaceIsRecordedOncePerHourPerViewer_AndOnlyItsOwnersSeeIt()
    {
        using var fixture = new Fixture();
        var scope = fixture.OtherPersonalScope;

        await fixture.Service.RecordOpenAsync(fixture.ServerAdmin, scope);
        await fixture.Service.RecordOpenAsync(fixture.ServerAdmin, scope);
        Assert.Equal(1, fixture.OpenedRows());

        fixture.Clock.Advance(TimeSpan.FromMinutes(61));
        await fixture.Service.RecordOpenAsync(fixture.ServerAdmin, scope);
        Assert.Equal(2, fixture.OpenedRows());

        // The person whose photos they were sees both, newest first, described as their own.
        var owner = await fixture.Service.ListViewsAsync(fixture.OtherMember, PagedRequest.From(0, 10));
        Assert.False(owner.HouseholdWide);
        Assert.Equal(2, owner.Page.Items.Count);
        Assert.All(owner.Page.Items, view =>
        {
            Assert.Equal("Server admin", view.ViewerName);
            Assert.Equal("Your photos", view.Opened);
            Assert.Equal("personal", view.Space);
        });
        Assert.True(owner.Page.Items[0].ViewedAt > owner.Page.Items[1].ViewedAt);

        // Nobody else sees them: not the household administrator, not a housemate, not the viewer's own household.
        Assert.Empty((await fixture.Service.ListViewsAsync(fixture.OtherHouseholdAdmin, PagedRequest.From(0, 10))).Page.Items);
        Assert.Empty((await fixture.Service.ListViewsAsync(fixture.OtherHousemate, PagedRequest.From(0, 10))).Page.Items);
        Assert.Empty((await fixture.Service.ListViewsAsync(fixture.HomeMember, PagedRequest.From(0, 10))).Page.Items);
        Assert.Empty((await fixture.Service.ListViewsAsync(fixture.ServerAdmin, PagedRequest.From(0, 10))).Page.Items);
    }

    [Fact]
    public async Task EachPersonSeesOnlyViewsOfTheirOwnPhotos_NeverAnotherPersonsInTheSameHousehold()
    {
        using var fixture = new Fixture();

        await fixture.Service.RecordOpenAsync(fixture.ServerAdmin, fixture.OtherPersonalScope);
        await fixture.Service.RecordOpenAsync(fixture.ServerAdmin, fixture.OtherHousematePersonalScope);

        var casey = await fixture.Service.ListViewsAsync(fixture.OtherMember, PagedRequest.From(0, 10));
        var housemate = await fixture.Service.ListViewsAsync(fixture.OtherHousemate, PagedRequest.From(0, 10));
        Assert.NotEqual(casey.Page.Items.Single().Id, housemate.Page.Items.Single().Id);
        Assert.Equal(fixture.OpenedRowIds(fixture.CaseyId), new[] { casey.Page.Items.Single().Id });
        Assert.Equal(fixture.OpenedRowIds(fixture.HousemateId), new[] { housemate.Page.Items.Single().Id });
        // A household administrator is not the owner of anyone's personal photos.
        Assert.Empty((await fixture.Service.ListViewsAsync(fixture.OtherHouseholdAdmin, PagedRequest.From(0, 10))).Page.Items);
    }

    [Fact]
    public async Task AppDeviceTokenForThePersonWhoseViewsWereRecorded_IsRefused()
    {
        using var fixture = new Fixture();
        await fixture.Service.RecordOpenAsync(fixture.ServerAdmin, fixture.OtherPersonalScope);

        // The same person and profile, but acting through a paired app's device token.
        var app = fixture.OtherMember with { PrincipalKind = PrincipalKind.DelegatedUserClient };

        Assert.True(app.HasHumanContext);
        Assert.Throws<UnauthorizedAccessException>(() => { _ = fixture.Service.ListViewsAsync(app, PagedRequest.From(0, 10)); });
        Assert.Single((await fixture.Service.ListViewsAsync(fixture.OtherMember, PagedRequest.From(0, 10))).Page.Items);
    }

    [Fact]
    public async Task ServerAdministratorWhoIsNotTheirHouseholdsAdministrator_DoesNotSeeTheSharedLibraryViews()
    {
        using var fixture = new Fixture();
        await fixture.Service.RecordOpenAsync(fixture.ServerAdmin, fixture.OtherSharedScope);

        var otherHouseholdServerAdmin = fixture.OtherHousemate with { ActiveProfileIsServerAdministrator = true };
        var page = await fixture.Service.ListViewsAsync(otherHouseholdServerAdmin, PagedRequest.From(0, 10));

        Assert.False(page.HouseholdWide);
        Assert.Empty(page.Page.Items);
    }

    [Fact]
    public async Task PagingReturnsNewestFirstAndOnlyTheCallersOwnRows()
    {
        using var fixture = new Fixture();
        for (var i = 0; i < 3; i++)
        {
            await fixture.Service.RecordOpenAsync(fixture.ServerAdmin, fixture.OtherPersonalScope);
            fixture.Clock.Advance(TimeSpan.FromMinutes(61));
        }

        await fixture.Service.RecordOpenAsync(fixture.ServerAdmin, fixture.OtherHousematePersonalScope);

        var first = await fixture.Service.ListViewsAsync(fixture.OtherMember, PagedRequest.From(0, 2));
        var second = await fixture.Service.ListViewsAsync(fixture.OtherMember, PagedRequest.From(2, 2));
        Assert.Equal(2, first.Page.Items.Count);
        Assert.True(first.Page.HasMore);
        Assert.Single(second.Page.Items);
        Assert.False(second.Page.HasMore);
        Assert.True(first.Page.Items[0].ViewedAt > first.Page.Items[1].ViewedAt);
        Assert.True(first.Page.Items[1].ViewedAt > second.Page.Items[0].ViewedAt);
    }

    [Fact]
    public async Task OtherHouseholdSharedLibraryViewIsRecordedForTheHouseholdAdministrator()
    {
        using var fixture = new Fixture();

        await fixture.Service.RecordOpenAsync(fixture.ServerAdmin, fixture.OtherSharedScope);
        await fixture.Service.RecordOpenAsync(fixture.ServerAdmin, fixture.OtherPersonalScope);

        var owner = await fixture.Service.ListViewsAsync(fixture.OtherHouseholdAdmin, PagedRequest.From(0, 10));
        Assert.True(owner.HouseholdWide);
        Assert.Equal("Shared Library", Assert.Single(owner.Page.Items).Opened);
        Assert.Empty((await fixture.Service.ListViewsAsync(fixture.ServerAdmin, PagedRequest.From(0, 10))).Page.Items);
        // A member sees only the views of their own photos, not the household's Shared Library views.
        var member = await fixture.Service.ListViewsAsync(fixture.OtherMember, PagedRequest.From(0, 10));
        Assert.False(member.HouseholdWide);
        Assert.Equal("Your photos", Assert.Single(member.Page.Items).Opened);
    }

    [Fact]
    public async Task OtherPeopleListsOnlyOtherHouseholds()
    {
        using var fixture = new Fixture();

        var list = await fixture.Service.ListAsync(fixture.ServerAdmin);

        var household = Assert.Single(list.Households);
        Assert.Equal(fixture.OtherHouseholdId, household.HouseholdId);
        Assert.DoesNotContain(list.Households, value => value.HouseholdId == fixture.HomeHouseholdId);
        Assert.Contains(household.People, person => person.DisplayName == "Casey");
    }

    private static ViewScopeStoreEntry State(Guid household)
    {
        var profileId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        return new ViewScopeStoreEntry(
            new ViewProfilePolicy(profileId, true, true, true, true, now),
            new ViewPersonalSpace(Guid.NewGuid(), profileId, Guid.NewGuid(), now, now),
            HouseholdId: household);
    }

    private static RequestAuthority Human(ViewScopeStoreEntry state) =>
        new(PrincipalKind.Human, true, Guid.NewGuid(), state.Policy.ProfileId,
            AccountEnabled: true, ActiveProfileInUserHousehold: true, ActiveProfileHouseholdId: state.HouseholdId);

    private static RequestAuthority ServerAdministrator(ViewScopeStoreEntry state) =>
        Human(state) with { ActiveProfileIsServerAdministrator = true };

    private sealed class CapturingAuditor : IViewOtherPeopleAuditor
    {
        public List<ResolvedViewScope> Scopes { get; } = [];

        public Task RecordOpenAsync(RequestAuthority actor, ResolvedViewScope scope, CancellationToken ct = default)
        {
            Scopes.Add(scope);
            return Task.CompletedTask;
        }
    }

    private sealed class LockedEvaluator : IAuthorizationEvaluator
    {
        public ValueTask<AuthorizationDecision> EvaluateAsync(RequestAuthority authority,
            AuthorizationRequirement requirement, ResourceAuthorizationContext? resource,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(
                requirement.RequiresAdministratorSurfaceUnlock
                    ? AuthorizationDecision.Deny(AuthorizationDenialReason.AdministratorRequired)
                    : AuthorizationDecision.Allow());
    }

    private sealed class NoResources(params ViewResourceDescriptor[] resources) : IViewResourceStore
    {
        public Task<ViewResourceDescriptor?> FindAsync(ViewResourceKind kind, Guid resourceId,
            Guid requestingProfileId, CancellationToken ct = default) =>
            Task.FromResult(resources.FirstOrDefault(value => value.Kind == kind && value.ResourceId == resourceId));
    }

    private sealed class MovableClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 10, 10, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan value) => _now += value;
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima-other-people-{Guid.NewGuid():N}");
        private readonly DatabaseConnection _database;

        public Fixture()
        {
            Directory.CreateDirectory(_root);
            _database = new DatabaseConnection(Path.Combine(_root, "other-people.db"));
            _database.InitializeSchema();
            Clock = new MovableClock();
            Service = new ViewOtherPeopleService(_database, new AuthorizationAuditWriter(new AccountRepository(_database)), Clock);

            var serverAdminProfile = AddProfile("Server admin", HomeHouseholdId);
            var homeMember = AddProfile("Home member", HomeHouseholdId);
            var otherAdminProfile = AddProfile("Other admin", OtherHouseholdId);
            var casey = AddProfile("Casey", OtherHouseholdId);
            var housemate = AddProfile("Housemate", OtherHouseholdId);
            ServerAdminAccount = AddAccount("admin@example.test", HomeHouseholdId);
            var otherAdminAccount = AddAccount("other@example.test", OtherHouseholdId);

            ServerAdmin = new RequestAuthority(PrincipalKind.Human, true, ServerAdminAccount, serverAdminProfile,
                AccountEnabled: true, ActiveProfileInUserHousehold: true, ActiveProfileIsServerAdministrator: true,
                ActiveProfileHouseholdId: HomeHouseholdId);
            HomeMember = Member(homeMember, HomeHouseholdId);
            OtherHouseholdAdmin = new RequestAuthority(PrincipalKind.Human, true, otherAdminAccount, otherAdminProfile,
                AccountEnabled: true, ActiveProfileInUserHousehold: true, ActiveProfileHouseholdId: OtherHouseholdId, ActiveProfileIsHouseholdAdministrator: true);
            OtherMember = Member(casey, OtherHouseholdId);
            OtherHousemate = Member(housemate, OtherHouseholdId);
            CaseyId = casey;
            HousemateId = housemate;
        }

        public Guid HomeHouseholdId { get; } = Guid.NewGuid();
        public Guid OtherHouseholdId { get; } = Guid.NewGuid();
        public Guid ServerAdminAccount { get; }
        public Guid CaseyId { get; }
        public Guid HousemateId { get; }
        public MovableClock Clock { get; }
        public ViewOtherPeopleService Service { get; }
        public RequestAuthority ServerAdmin { get; }
        public RequestAuthority HomeMember { get; }
        public RequestAuthority OtherHouseholdAdmin { get; }
        public RequestAuthority OtherMember { get; }
        public RequestAuthority OtherHousemate { get; }

        public ResolvedViewScope OtherPersonalScope => new(ViewScopeKind.Profile, CaseyId,
            new HashSet<Guid> { Guid.NewGuid() }, OtherHouseholdId: OtherHouseholdId, OtherViaProfileId: CaseyId);

        public ResolvedViewScope OtherHousematePersonalScope => new(ViewScopeKind.Profile, HousemateId,
            new HashSet<Guid> { Guid.NewGuid() }, OtherHouseholdId: OtherHouseholdId, OtherViaProfileId: HousemateId);

        public ResolvedViewScope OtherSharedScope => new(ViewScopeKind.Shared, null,
            new HashSet<Guid> { Guid.NewGuid() }, OtherHouseholdId: OtherHouseholdId, OtherViaProfileId: CaseyId);

        public int OpenedRows()
        {
            using var connection = _database.CreateConnection();
            return connection.ExecuteScalar<int>(
                "SELECT COUNT(*) FROM authorization_audit_events WHERE event_type = 'view.other_household_opened';");
        }

        public long[] OpenedRowIds(Guid subjectProfile)
        {
            using var connection = _database.CreateConnection();
            return connection.Query<long>(
                "SELECT id FROM authorization_audit_events WHERE event_type = 'view.other_household_opened' AND subject_id = @subject;",
                new { subject = subjectProfile.ToString("D") }).ToArray();
        }

        private RequestAuthority Member(Guid profile, Guid household) =>
            new(PrincipalKind.Human, true, Guid.NewGuid(), profile, AccountEnabled: true, ActiveProfileInUserHousehold: true,
                ActiveProfileHouseholdId: household);

        private Guid AddProfile(string name, Guid household)
        {
            var id = Guid.NewGuid();
            ProfileTestData.InsertAsync(_database, new Profile
            {
                Id = id,
                DisplayName = name,
                Role = ProfileRole.StandardUser,
            }, household).GetAwaiter().GetResult();
            return id;
        }

        private Guid AddAccount(string email, Guid household)
        {
            var id = Guid.NewGuid();
            var profile = AddProfile($"Person of {email}", household);
            using var connection = _database.CreateConnection();
            connection.Execute("""
                INSERT INTO accounts(id,sign_in_name,normalized_sign_in_name,is_enabled,authorization_version,created_at,updated_at,profile_id)
                VALUES(@id,@email,@normalized,1,1,@now,@now,@profile);
                """, new { id, email, normalized = email.ToUpperInvariant(), now = DateTimeOffset.UtcNow.ToString("O"), profile });
            return id;
        }

        public void Dispose()
        {
            _database.Dispose();
            TestTemp.ReleaseSqlitePoolsIn(_root);
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
    }
}
