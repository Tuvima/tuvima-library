using Dapper;
using MediaEngine.Api.Security;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.AspNetCore.Identity;

namespace MediaEngine.Api.Tests;

/// <summary>What the sign-in passkey store keeps for an account, read back through the store on a real temp data store.</summary>
public sealed class AccountPasskeyStoreTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_passkey_store_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly AccountRepository _accounts;

    public AccountPasskeyStoreTests()
    {
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _accounts = new AccountRepository(_database);
    }

    [Fact]
    public async Task APasskeyIsSavedUnderItsAccount_FoundByItsCredential_RenamedOnTheNextSave_AndRemoved()
    {
        var store = new AccountPasskeyStore(_accounts, _database);
        var account = await NewAccountAsync();
        // Another account that holds no passkeys (the store reads only its id).
        var other = new Account { Id = Guid.NewGuid() };
        var credential = new byte[] { 1, 2, 3, 4 };
        Assert.Empty(await store.GetPasskeysAsync(account, CancellationToken.None));
        Assert.Null(await store.FindByPasskeyIdAsync(credential, CancellationToken.None));

        await store.AddOrUpdatePasskeyAsync(account, Passkey(credential, "Work laptop"), CancellationToken.None);

        var listed = Assert.Single(await store.GetPasskeysAsync(account, CancellationToken.None));
        Assert.Equal(credential, listed.CredentialId);
        Assert.Equal("Work laptop", listed.Name);
        Assert.Equal(account.Id, (await store.FindByPasskeyIdAsync(credential, CancellationToken.None))!.Id);
        Assert.NotNull(await store.FindPasskeyAsync(account, credential, CancellationToken.None));
        Assert.Null(await store.FindPasskeyAsync(account, [9, 9], CancellationToken.None));
        Assert.Null(await store.FindPasskeyAsync(other, credential, CancellationToken.None));
        Assert.Empty(await store.GetPasskeysAsync(other, CancellationToken.None));

        await store.AddOrUpdatePasskeyAsync(account, Passkey(credential, "Phone"), CancellationToken.None);

        Assert.Equal("Phone", Assert.Single(await store.GetPasskeysAsync(account, CancellationToken.None)).Name);

        await store.RemovePasskeyAsync(other, credential, CancellationToken.None);
        Assert.Single(await store.GetPasskeysAsync(account, CancellationToken.None));

        await store.RemovePasskeyAsync(account, credential, CancellationToken.None);
        Assert.Empty(await store.GetPasskeysAsync(account, CancellationToken.None));
        Assert.Null(await store.FindByPasskeyIdAsync(credential, CancellationToken.None));
    }

    [Fact]
    public async Task APasskeyWithNoName_IsStoredUnderTheNamePasskey_AndTheListIsOldestFirst()
    {
        var store = new AccountPasskeyStore(_accounts, _database);
        var account = await NewAccountAsync();
        await store.AddOrUpdatePasskeyAsync(account, Passkey([5], null, new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero)), CancellationToken.None);
        await store.AddOrUpdatePasskeyAsync(account, Passkey([6], "Older", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)), CancellationToken.None);

        using var connection = _database.CreateConnection();
        Assert.Equal("Passkey", connection.QuerySingle<string>("SELECT name FROM account_passkeys WHERE account_id=@id AND credential_id=@c;", new { id = account.Id, c = new byte[] { 5 } }));
        Assert.Equal([new byte[] { 6 }, new byte[] { 5 }], (await store.GetPasskeysAsync(account, CancellationToken.None)).Select(value => value.CredentialId));
    }

    [Fact]
    public async Task EveryPasskeyCall_WithATokenThatIsAlreadyCancelled_ThrowsBeforeItReadsOrWrites()
    {
        var store = new AccountPasskeyStore(_accounts, _database);
        var account = await NewAccountAsync();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.AddOrUpdatePasskeyAsync(account, Passkey([1], "x"), cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.GetPasskeysAsync(account, cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.FindByPasskeyIdAsync([1], cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.FindPasskeyAsync(account, [1], cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.RemovePasskeyAsync(account, [1], cancelled.Token));
    }

    private static UserPasskeyInfo Passkey(byte[] credentialId, string? name, DateTimeOffset? createdAt = null) =>
        new(credentialId, [7, 7], createdAt ?? DateTimeOffset.UtcNow, 0, ["internal"], true, false, false, [8], [9]) { Name = name };

    private async Task<Account> NewAccountAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();
        var account = new Account { Id = id, SignInName = $"passkey-{id:N}", NormalizedSignInName = $"PASSKEY-{id:N}".ToUpperInvariant(), IsEnabled = true, AuthorizationVersion = 1, CreatedAt = now, UpdatedAt = now };
        account.MarkThisComputerOnly();
        await _accounts.CreateAccountAsync(account,
            new TestGrant(id, MediaEngine.Domain.Aggregates.Profile.SeedProfileId, IsDefault: true, AdminEnabled: false));
        return (await _accounts.GetByIdAsync(id))!;
    }

    public void Dispose()
    {
        _database.Dispose();
        TestTemp.DeleteDatabase(_databasePath);
    }
}
