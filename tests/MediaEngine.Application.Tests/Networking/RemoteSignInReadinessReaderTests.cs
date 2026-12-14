using MediaEngine.Application.Networking;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Identity;
using MediaEngine.Storage;
using Microsoft.AspNetCore.Identity;

namespace MediaEngine.Application.Tests;

/// <summary>Reads real users from a temp data store: who could sign in from outside, and who stays home only.</summary>
public sealed class RemoteSignInReadinessReaderTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima-remote-readiness-{Guid.NewGuid():N}.db");
    private readonly string _configPath = Path.Combine(Path.GetTempPath(), $"tuvima-remote-readiness-{Guid.NewGuid():N}");
    private readonly DatabaseConnection _database;
    private readonly ConfigurationDirectoryLoader _configuration;
    private readonly AccountRepository _accounts;
    private readonly FirstPartyIdentityService _identity;

    public RemoteSignInReadinessReaderTests()
    {
        _database = new DatabaseConnection(_databasePath);
        _configuration = new ConfigurationDirectoryLoader(_configPath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _accounts = new AccountRepository(_database);
        _identity = new FirstPartyIdentityService(
            new IdentityRepository(_database),
            _accounts,
            new ProfileRepository(_database),
            new PasswordHasher<AccountCredential>(),
            new PasswordHasher<ProfileCredential>(),
            TimeProvider.System,
            new ConfigurationAuthenticationPolicyProvider(_configuration));
    }

    public void Dispose()
    {
        _configuration.Dispose();
        _database.Dispose();
        foreach (var path in new[] { _databasePath, _databasePath + "-wal", _databasePath + "-shm" })
        {
            File.Delete(path);
        }

        if (Directory.Exists(_configPath))
        {
            Directory.Delete(_configPath, recursive: true);
        }
    }

    private const string Issuer = "https://id.example.test/";

    private sealed class SignIn(bool available, string? notice) : ITuvimaIdAddress, ITuvimaIdAvailability
    {
        public (string Address, string ClientId)? Current => (Issuer, "test");
        public Task<TuvimaIdSignInAvailability> GetSignInAsync(CancellationToken ct = default) =>
            Task.FromResult(new TuvimaIdSignInAvailability { Available = available, Notice = notice });
    }

    private RemoteSignInReadinessReader Reader(bool available = true, string? notice = null)
    {
        var signIn = new SignIn(available, notice);
        return new(_accounts, new ProfileRepository(_database), new AccountExternalLoginRepository(_database), signIn, signIn);
    }

    private async Task<Account> MemberAsync(string name, Guid? householdId = null, bool thisComputerOnly = false)
    {
        var profile = new Profile { Id = Guid.NewGuid(), DisplayName = name, Role = ProfileRole.StandardUser };
        var account = new Account
        {
            Id = Guid.NewGuid(),
            ProfileId = profile.Id,
            SignInName = name,
            NormalizedSignInName = name.ToUpperInvariant(),
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        if (thisComputerOnly)
        {
            account.MarkThisComputerOnly();
        }

        await _accounts.CreateUserAsync(account, new NewUserPlacement(profile, householdId));
        return account;
    }

    private Task LinkAsync(Account account, string issuer = Issuer) =>
        new AccountExternalLoginRepository(_database).InsertAsync(new AccountExternalLogin
        {
            Id = Guid.NewGuid(),
            AccountId = account.Id,
            LinkedProfileId = account.ProfileId,
            Provider = TuvimaIdSignInRoutes.Provider,
            Issuer = issuer,
            Subject = Guid.NewGuid().ToString("N"),
            LinkedAt = DateTimeOffset.UtcNow,
        });

    [Fact]
    public async Task AWorkingHouseholdLink_CoversMembersOnlyInItsHousehold_AndNeverCountsAsALocalPassword()
    {
        var founder = await MemberAsync("Founder");
        var household = (await new ProfileRepository(_database).GetByIdAsync(founder.ProfileId))!.HouseholdId;
        var holder = await MemberAsync("Holder", household);
        await MemberAsync("Member", household);
        await MemberAsync("Local", household, thisComputerOnly: true);
        await MemberAsync("Other");
        await LinkAsync(holder);

        var ready = await Reader().ReadAsync(CancellationToken.None);
        // The founder is the household administrator. Its admin sign-in still needs its own local credential.
        Assert.Equal(["Founder", "Local", "Other"], ready.HomeOnlyProfileNames.Order().ToArray());
        Assert.False(await _accounts.IsUserSecuredAsync(holder.Id));
        Assert.Equal(5, (await Reader(available: false).ReadAsync(CancellationToken.None)).HomeOnlyProfileNames.Count);
        Assert.Equal(5, (await Reader(notice: TuvimaIdAvailabilityNotices.Unreachable).ReadAsync(CancellationToken.None)).HomeOnlyProfileNames.Count);
    }

    [Fact]
    public async Task AnOldIssuerOrAComputerOnlyLinkCannotMakeAHouseholdReady()
    {
        var profiles = new ProfileRepository(_database);
        var first = await MemberAsync("First");
        var second = await MemberAsync("Second");
        var household = (await profiles.GetByIdAsync(first.ProfileId))!.HouseholdId;
        var other = (await profiles.GetByIdAsync(second.ProfileId))!.HouseholdId;
        await LinkAsync(await MemberAsync("Previous", household), "https://old.example.test/");
        await LinkAsync(await MemberAsync("Local", other, thisComputerOnly: true));
        await MemberAsync("Member", other);

        Assert.Equal(5, (await Reader().ReadAsync(CancellationToken.None)).HomeOnlyProfileNames.Count);
    }

    [Fact]
    public async Task AHouseholdAdministratorWithOnlyAnIdLink_DoesNotQualifyAnyoneForOutsideSignIn()
    {
        var founder = await MemberAsync("Founder");
        await LinkAsync(founder);
        await MemberAsync("Member", (await new ProfileRepository(_database).GetByIdAsync(founder.ProfileId))!.HouseholdId);
        Assert.Equal(2, (await Reader().ReadAsync(CancellationToken.None)).HomeOnlyProfileNames.Count);
    }

    [Fact]
    public async Task AnAdministratorThatWorksOnlyOnThisComputer_HasNoPassword()
    {
        var owner = await _identity.BootstrapThisComputerAdministratorAsync("Owner", "Owner", "device-1", "Desktop", "Dashboard");
        await LinkAsync(owner.Account);

        var readiness = await Reader().ReadAsync(CancellationToken.None);

        Assert.True(readiness.NoAdministratorHasPassword);
        Assert.Empty(readiness.HomeOnlyProfileNames);
    }

    [Fact]
    public async Task AnAdministratorWithAPassword_NeedsNothingMore()
    {
        await _identity.BootstrapAdministratorAsync(
            "owner@example.com", "a-long-unusual-passphrase-1", "Owner", "device-1", "Desktop", "Dashboard");

        var readiness = await Reader().ReadAsync(CancellationToken.None);

        Assert.False(readiness.NoAdministratorHasPassword);
        Assert.Empty(readiness.HomeOnlyProfileNames);
    }

    [Fact]
    public async Task WithNoUsersAtAll_NothingIsReportedMissing()
    {
        var readiness = await Reader().ReadAsync(CancellationToken.None);

        Assert.False(readiness.NoAdministratorHasPassword);
        Assert.Empty(readiness.HomeOnlyProfileNames);
    }
}
