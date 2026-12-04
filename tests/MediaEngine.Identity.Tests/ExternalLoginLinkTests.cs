using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Entities;
using MediaEngine.Identity.Contracts;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.AspNetCore.Identity;

namespace MediaEngine.Identity.Tests;

/// <summary>Linking an outside sign-in never touches the account's sign-in name: an email is not anyone's sign-in.</summary>
public sealed class ExternalLoginLinkTests : IDisposable
{
    private const string Issuer = "https://accounts.example.test";

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_external_link_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly AccountRepository _accounts;
    private readonly FirstPartyIdentityService _identity;
    private readonly AccountExternalLoginService _links;

    public ExternalLoginLinkTests()
    {
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _accounts = new AccountRepository(_database);
        _identity = new FirstPartyIdentityService(
            new IdentityRepository(_database), _accounts, new ProfileRepository(_database),
            new PasswordHasher<AccountCredential>(), new PasswordHasher<ProfileCredential>(),
            TimeProvider.System, new FixedPolicy());
        _links = new AccountExternalLoginService(new AccountExternalLoginRepository(_database), _accounts);
    }

    [Fact]
    public async Task LinkingAnOutsideSignIn_NeverChangesTheSignInName_AndKeepsTheProviderEmailWithTheLinkOnly()
    {
        var issued = await _identity.BootstrapAdministratorAsync("owner", "correct horse battery staple", "Owner", "d", "Browser", "Dashboard");

        var link = await _links.LinkAsync(issued.Account.Id, "Google", Issuer, "subject-1", "Person@Example.com", "Person");

        var account = (await _accounts.GetByIdAsync(issued.Account.Id))!;
        Assert.Equal("owner", account.SignInName);
        Assert.Equal("OWNER", account.NormalizedSignInName);
        Assert.Equal("Person@Example.com", link.Email);
        Assert.Null(await _accounts.GetByNormalizedSignInNameAsync("PERSON@EXAMPLE.COM"));
    }

    [Fact]
    public async Task AnOutsideSignInWithNoEmail_CanBeLinked()
    {
        var issued = await _identity.BootstrapAdministratorAsync("owner", "correct horse battery staple", "Owner", "d", "Browser", "Dashboard");

        await _links.LinkAsync(issued.Account.Id, "Google", Issuer, "subject-3", null, null);

        Assert.Single(await _links.GetByAccountAsync(issued.Account.Id));
    }

    public void Dispose()
    {
        _database.Dispose();
        TestTemp.DeleteDatabase(_databasePath);
    }

    private sealed class FixedPolicy : IAuthenticationPolicyProvider
    {
        public AuthSettings GetCurrent() => new();
    }
}
