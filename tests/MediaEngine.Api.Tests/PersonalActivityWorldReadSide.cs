using MediaEngine.Api.Security;
using MediaEngine.Application.Activity;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;

namespace MediaEngine.TestSupport;

/// <summary>The read side of the world: the real scope authorizer and audit writer in front of the activity read service (these live in the shell, so only the Api tests have them).</summary>
internal sealed partial class PersonalActivityWorld
{
    public PersonalScopeAuthorizer Scope { get; private set; } = null!;
    public PersonalActivityReadService Service { get; private set; } = null!;

    partial void AttachReadSide(DatabaseConnection database, AccountRepository accounts)
    {
        Scope = new PersonalScopeAuthorizer(
            new Decisions(_lockedSession),
            new ProfileRepository(database),
            new HouseholdRepository(database),
            accounts,
            new AuthorizationAuditWriter(accounts),
            Clock);
        Service = new PersonalActivityReadService(Repository, Scope, new AuthorizationAuditWriter(accounts), Clock);
    }

    /// <summary>The real rule for who is an administrator; one session can be marked as not yet unlocked.</summary>
    private sealed class Decisions(Guid lockedSession) : IAccountAccessDecisionService
    {
        public ValueTask<AuthorizationDecision> EvaluateHouseholdAdministratorAsync(RequestAuthority authority,
            bool requireSurfaceUnlock, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(!authority.IsEffectiveHouseholdAdministrator
                ? AuthorizationDecision.Deny(AuthorizationDenialReason.AdministratorRequired)
                : requireSurfaceUnlock && authority.SessionId == lockedSession
                    ? AuthorizationDecision.Deny(AuthorizationDenialReason.AdministratorUnlockRequired)
                    : AuthorizationDecision.Allow());

        public ValueTask<AuthorizationDecision> EvaluateFeatureAsync(RequestAuthority authority, AccountFeatureId feature,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(AuthorizationDecision.Allow());

        public ValueTask<AuthorizationDecision> EvaluateLibraryAsync(RequestAuthority authority, Guid libraryId,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(AuthorizationDecision.Allow());

        public ValueTask<AuthorizationDecision> EvaluateAdministratorAsync(RequestAuthority authority, bool requireSurfaceUnlock,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(!authority.IsEffectiveAdministrator
                ? AuthorizationDecision.Deny(AuthorizationDenialReason.AdministratorRequired)
                : requireSurfaceUnlock && authority.SessionId == lockedSession
                    ? AuthorizationDecision.Deny(AuthorizationDenialReason.AdministratorUnlockRequired)
                    : AuthorizationDecision.Allow());
    }
}
