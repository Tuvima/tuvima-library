using System.Reflection;
using System.Runtime.ExceptionServices;
using MediaEngine.Api.Security;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Identity;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.AspNetCore.Identity;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Two administrators giving the same sign-in name at the same moment: the check before the write can pass for both, so the data
/// store's unique index decides and the loser is told "already used" (a conflict), not given an unexpected error.
/// </summary>
public sealed class AccountCreationRaceTests
{
    [Fact]
    public async Task CreatingAUser_WhoseNameWasTakenAfterTheCheck_IsAPlainConflictAndLeavesNothingBehind()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"tuvima-create-race-{Guid.NewGuid():N}.db");
        var configPath = Path.Combine(Path.GetTempPath(), $"tuvima-create-race-{Guid.NewGuid():N}");
        try
        {
            using (var database = new DatabaseConnection(databasePath))
            using (var configuration = new ConfigurationDirectoryLoader(configPath))
            {
                database.InitializeSchema();
                var accounts = new AccountRepository(database);
                var access = new ProfileAccessRepository(database);
                var firstParty = new FirstPartyIdentityService(
                    new IdentityRepository(database), accounts, new ProfileRepository(database),
                    new PasswordHasher<AccountCredential>(), new PasswordHasher<ProfileCredential>(),
                    TimeProvider.System, new ConfigurationAuthenticationPolicyProvider(configuration));
                // The "check before the write" never sees the other administrator's account, as if it was made a moment later.
                var blindCheck = DispatchProxy.Create<IAccountRepository, NameCheckThatSeesNobody>();
                ((NameCheckThatSeesNobody)(object)blindCheck).Inner = accounts;
                var mutations = AccountSetupKit.Attach(new AccountAccessMutationService(
                    blindCheck, access, new IdentityRepository(database), new ProfileRepository(database), configuration,
                    new AccountEmailRequiredTests.AllowAdministratorDecisions(), new AccountEmailRequiredTests.AllowEvaluator(),
                    new AccountEmailRequiredTests.NoOpAudit(), firstParty, new NoProfilePhotos(), TimeProvider.System,
                    new AlwaysUsableAdministrators(), new AuthenticationPolicyMutationGate()), accounts, access, firstParty);
                var actor = new RequestAuthority(
                    PrincipalKind.Human, true, AccountId: Guid.NewGuid(), ActiveProfileId: Guid.NewGuid(), SessionId: Guid.NewGuid(),
                    AccountEnabled: true, ActiveProfileInUserHousehold: true, ActiveProfileIsServerAdministrator: true);
                await mutations.CreateUserAsync(actor, new CreateUserCommand(
                    "Sam Smith", null, new NewUserProfileCommand("Sam", null, null, "Sam household"), NewUserSignInMethod.Invitation));
                var accountsBefore = (await accounts.GetAllAsync()).Count;

                var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => mutations.CreateUserAsync(actor, new CreateUserCommand(
                    "  sam   SMITH ", null, new NewUserProfileCommand("Another Sam", null, null, "Another household"), NewUserSignInMethod.Invitation)));

                Assert.Equal(SignInNameRules.TakenMessage, refused.Message);
                Assert.Equal(accountsBefore, (await accounts.GetAllAsync()).Count);
            }
        }
        finally
        {
            TestTemp.ReleaseSqlitePool(databasePath);
            foreach (var path in new[] { databasePath, $"{databasePath}-wal", $"{databasePath}-shm" })
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }

            if (Directory.Exists(configPath))
            {
                Directory.Delete(configPath, recursive: true);
            }
        }
    }

    /// <summary>Passes everything to the real account store except the look-up by sign-in name, which finds nobody.</summary>
    public class NameCheckThatSeesNobody : DispatchProxy
    {
        public IAccountRepository Inner { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IAccountRepository.GetByNormalizedSignInNameAsync))
            {
                return Task.FromResult<Account?>(null);
            }

            try
            {
                return targetMethod.Invoke(Inner, args);
            }
            catch (TargetInvocationException failure) when (failure.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(failure.InnerException).Throw();
                throw;
            }
        }
    }
}
