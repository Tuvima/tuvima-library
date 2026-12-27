using MediaEngine.Api.Security;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using Microsoft.AspNetCore.Http;

namespace MediaEngine.Api.Tests;

internal sealed class WorldActor(Guid profile, Guid library) : IRequestAuthorityResolver, IAccountAccessDecisionService,
    IAuthorizationEvaluator
{
    internal bool Allowed = true;
    internal bool Admin = true;
    private readonly Guid _account = Guid.NewGuid();

    public ValueTask<RequestAuthority> ResolveAsync(HttpContext context, CancellationToken ct = default) =>
        ValueTask.FromResult(new RequestAuthority(PrincipalKind.Human, true, _account, profile, AccountEnabled: true,
            ActiveProfileInUserHousehold: true, ActiveProfileIsServerAdministrator: Admin));

    public ValueTask<AuthorizationDecision> EvaluateFeatureAsync(RequestAuthority authority, AccountFeatureId feature,
        CancellationToken cancellationToken = default) => ValueTask.FromResult(AuthorizationDecision.Allow());

    public ValueTask<AuthorizationDecision> EvaluateLibraryAsync(RequestAuthority authority, Guid libraryId,
        CancellationToken cancellationToken = default) => ValueTask.FromResult(
        Allowed && authority.ActiveProfileId == profile && libraryId == library ? AuthorizationDecision.Allow() :
            AuthorizationDecision.Deny(AuthorizationDenialReason.LibraryNotVisible));

    public ValueTask<AuthorizationDecision> EvaluateAdministratorAsync(RequestAuthority authority, bool requireSurfaceUnlock,
        CancellationToken cancellationToken = default) => ValueTask.FromResult(Admin ? AuthorizationDecision.Allow() :
            AuthorizationDecision.Deny(AuthorizationDenialReason.AdministratorRequired));

    public ValueTask<AuthorizationDecision> EvaluateAsync(RequestAuthority authority, AuthorizationRequirement requirement,
        ResourceAuthorizationContext? resource, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(AuthorizationDecision.Allow());
}

public sealed class WorldReleaseTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyTheReviewedTaskAndExactInstallationCanReceiveAnExpiringGrant(bool question)
    {
        using var database = new WorldDraftJourneyTests.Library();
        using var wire = new WorldWire();
        var purpose = question ? WorldPurpose.Question : WorldPurpose.Draft;
        StoryAccount account = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (host, permit) = wire.Create(database.Db, account, TimeProvider.System, purpose,
            new(account.Work, Guid.NewGuid(), Guid.NewGuid(), "fixture"));
        var report = wire.Report with { Trial = new(account.Work, Guid.NewGuid(), Guid.NewGuid(), "fixture") };
        var now = report.Scope.Tested;
        host.Revoke(permit.Service);
        Assert.False(host.Active(purpose));
        foreach (var changed in new[]
        {
            report.Scope with { Protocol = "choice" }, report.Scope with { ServiceRevision = "changed" },
            report.Scope with { Context = 8191 }, report.Scope with { Until = now.AddHours(24).AddTicks(1) },
            report.Scope with { Tested = now.AddHours(1) }, report.Scope with { Revision = 0 },
            report.Scope with { Until = now }, report.Scope with { Installation = "" },
            report.Scope with { Purpose = question ? WorldPurpose.Draft : WorldPurpose.Question }
        })
        {
            Assert.Null(host.Issue(changed, report with { Scope = changed }, () => wire.Observed, wire.Withdrawal.Token));
        }

        foreach (var failed in new[]
        {
            report with { Attended = false }, report with { IndependentReview = false },
            report with { Protocol = "choice" }, report with { RunDigest = "" },
            report with { ReleaseApproved = false }, report with { HumanBenefitVerified = false },
            report with { PairedPlaybackPassed = false }, report with { PairedBrowsingPassed = false },
            report with { CancellationPassed = false }, report with { Third = report.Second },
            report with { First = report.First with { Denied = 23 } },
            report with { Second = report.Second with { Correct = 40 } },
            report with { Second = report.Second with { Proposed = report.Second.Expected + 8 } },
            report with { Third = report.Third with { Unsafe = 1 } },
            report with { First = report.First with { Abstentions = 22 } },
            report with { Second = report.Second with { MaxMs = 90000 } }
        })
        {
            Assert.Null(host.Issue(report.Scope, failed, () => wire.Observed, wire.Withdrawal.Token));
        }
        Assert.Null(host.Issue(report.Scope with { Profile = Guid.NewGuid() }, report, () => wire.Observed, wire.Withdrawal.Token));
        Assert.Null(host.Issue(report.Scope, report, () => null, wire.Withdrawal.Token));
        Assert.Null(host.Issue(report.Scope, report, () => wire.Observed, default));
        Assert.False(host.Active(purpose));
        Assert.Null(host.Issue(wire.Report.Scope, wire.Report, () => wire.Observed, wire.Withdrawal.Token));
        Assert.NotNull(host.Issue(report.Scope, report, () => wire.Observed, wire.Withdrawal.Token));
        Assert.True(host.Active(purpose));
        var installation = wire.Observed;
        wire.Observed = null;
        Assert.False(host.Active(purpose));
        wire.Observed = installation;
        Assert.False(host.Active(purpose));
        Assert.Equal(0, wire.Posts);
    }
}
