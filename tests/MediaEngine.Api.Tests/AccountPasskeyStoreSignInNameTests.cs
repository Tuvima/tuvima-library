using MediaEngine.Api.Security;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage;
using MediaEngine.TestSupport;

namespace MediaEngine.Api.Tests;

/// <summary>Passkey registration updates the account through Identity; Identity's own name normalising must never replace the sign-in name Tuvima keeps.</summary>
public sealed class AccountPasskeyStoreSignInNameTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_passkey_sign_in_name_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly AccountRepository _accounts;

    public AccountPasskeyStoreSignInNameTests()
    {
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _accounts = new AccountRepository(_database);
    }

    [Fact]
    public async Task UpdatingAnAccount_KeepsItsSignInNameAndNormalizedName()
    {
        var now = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();
        var account = new Account { Id = id, SignInName = "Owner Name", NormalizedSignInName = "OWNER NAME", IsEnabled = true, AuthorizationVersion = 1, CreatedAt = now, UpdatedAt = now };
        account.MarkThisComputerOnly();
        await _accounts.CreateAccountAsync(account,
            new TestGrant(id, MediaEngine.Domain.Aggregates.Profile.SeedProfileId, IsDefault: true, AdminEnabled: false));
        var store = new AccountPasskeyStore(_accounts, _database);
        var loaded = (await store.FindByIdAsync(id.ToString("D"), CancellationToken.None))!;

        // What UserManager does on every passkey write: normalise the user name, then update.
        await store.SetNormalizedUserNameAsync(loaded, id.ToString("D").ToUpperInvariant(), CancellationToken.None);
        await store.UpdateAsync(loaded, CancellationToken.None);

        var stored = (await _accounts.GetByIdAsync(id))!;
        Assert.Equal("Owner Name", stored.SignInName);
        Assert.Equal("OWNER NAME", stored.NormalizedSignInName);
        Assert.True(stored.IsThisComputerOnly);
    }

    public void Dispose()
    {
        _database.Dispose();
        TestTemp.DeleteDatabase(_databasePath);
    }
}
