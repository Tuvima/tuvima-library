using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using MediaEngine.TestSupport;

namespace MediaEngine.Storage.Tests;

/// <summary>Spec tuvima-id-sign-in ID-WP5: the sync row and the per-person state beside the link, over a real temporary data store.</summary>
public sealed class TuvimaIdSyncRepositoryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private const string Issuer = "https://id.test/";

    private readonly string _databasePath;
    private readonly DatabaseConnection _database;
    private readonly TuvimaIdLinkRepository _links;
    private readonly TuvimaIdSyncRepository _sync;
    private readonly TuvimaIdPeopleRepository _people;

    public TuvimaIdSyncRepositoryTests()
    {
        DapperConfiguration.Configure();
        _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_id_sync_{Guid.NewGuid():N}.db");
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _links = new TuvimaIdLinkRepository(_database);
        _sync = new TuvimaIdSyncRepository(_database);
        _people = new TuvimaIdPeopleRepository(_database);
    }

    public void Dispose()
    {
        _database.Dispose();
        TestTemp.DeleteDatabase(_databasePath);
    }

    private async Task LinkAsync() =>
        await _links.SaveLinkAsync(new TuvimaIdLinkDetails("server-1", "srv_abc", "My Library", null, "proof", "thumb", Now, "installation"));

    [Fact]
    public async Task WithNothingLearnedYet_TheSyncRecordIsEmpty()
    {
        Assert.Equal(TuvimaIdSyncRecord.Empty, await _sync.GetAsync());
    }

    [Fact]
    public async Task WhileNotLinked_NothingIsWritten_ADroppedLinkAlsoWritesNothing()
    {
        await _sync.SaveChangesCursorAsync("cursor", Now);
        await _sync.SetSuspendedAsync("reason", Now);
        await _sync.RequestPlanRefreshAsync();
        await _links.EnsureInstallationAsync("installation", Now);
        await _sync.SaveChangesCursorAsync("cursor", Now);

        Assert.Equal(0, SyncRows());

        await LinkAsync();
        await _links.MarkDroppedByTuvimaIdAsync(Now);
        await _sync.SaveChangesCursorAsync("cursor", Now);

        Assert.Equal(0, SyncRows());
    }

    [Fact]
    public async Task WhenLinked_EveryFactIsKept_AndReadBack()
    {
        await LinkAsync();

        await _sync.SaveChangesCursorAsync("cursor-1", Now.AddMinutes(1));
        await _sync.SetSuspendedAsync("Contact Tuvima.", Now.AddMinutes(2));
        await _sync.SavePlanProofKeysAsync("""{"keys":[]}""", Now.AddMinutes(3));
        await _sync.RequestPlanRefreshAsync();
        await _sync.MarkPlanProofRejectedAsync(Now.AddMinutes(4));

        var record = await _sync.GetAsync();
        Assert.Equal("cursor-1", record.ChangesCursor);
        Assert.Equal(Now.AddMinutes(1), record.ChangesCheckedAt);
        Assert.Equal("Contact Tuvima.", record.SuspendedReason);
        Assert.Equal(Now.AddMinutes(2), record.SuspendedAt);
        Assert.Equal("""{"keys":[]}""", record.PlanProofKeys);
        Assert.Equal(Now.AddMinutes(3), record.PlanProofKeysFetchedAt);
        Assert.True(record.PlanRefreshRequested);
        Assert.Equal(Now.AddMinutes(4), record.PlanProofRejectedAt);
    }

    [Fact]
    public async Task APlanProofThatPassed_ClearsTheRequestAndTheRejection_AndALiftedSuspensionIsCleared()
    {
        await LinkAsync();
        await _sync.RequestPlanRefreshAsync();
        await _sync.MarkPlanProofRejectedAsync(Now);
        await _sync.SetSuspendedAsync("reason", Now);

        await _sync.SavePlanCheckedAsync(Now.AddHours(1));
        await _sync.SetSuspendedAsync(null, Now.AddHours(1));

        var record = await _sync.GetAsync();
        Assert.Equal(Now.AddHours(1), record.PlanCheckedAt);
        Assert.False(record.PlanRefreshRequested);
        Assert.Null(record.PlanProofRejectedAt);
        Assert.Null(record.SuspendedReason);
        Assert.Null(record.SuspendedAt);
    }

    [Fact]
    public async Task ARenamedServer_UpdatesTheLinkRecord_OnlyWhileLinked()
    {
        await _sync.SaveServerNameAsync("Nobody");
        await LinkAsync();

        await _sync.SaveServerNameAsync("Family Library");

        Assert.Equal("Family Library", (await _links.GetAsync())!.ServerName);
    }

    [Fact]
    public async Task UnlinkingTheServer_TakesTheSyncRowWithIt_SoALaterLinkStartsClean()
    {
        await LinkAsync();
        await _sync.SaveChangesCursorAsync("cursor", Now);

        await _links.ClearAsync();

        Assert.Equal(0, SyncRows());
        Assert.Equal(TuvimaIdSyncRecord.Empty, await _sync.GetAsync());
    }

    [Fact]
    public async Task EndingAPerson_RemovesOnlyTheirTuvimaIdLogin_AndTheSessionsThatCameFromIt()
    {
        var mine = SeedPerson("sub-mine", "tuvima_id", "Oidc", "external:tuvima_id");
        var other = SeedPerson("sub-other", "tuvima_id", "Oidc", "external:tuvima_id");
        var generic = SeedPerson("sub-generic", "oidc", "Oidc", "external:oidc");
        SeedSession(mine.Account, mine.Profile, "Password", "pw");

        var result = await _people.EndPersonAsync("sub-mine", Issuer, Now);

        Assert.Equal(new TuvimaIdPersonEndResult(true, 1), result);
        Assert.Equal(0, LoginCount(mine.Account));
        Assert.Equal(1, LoginCount(other.Account));
        Assert.Equal(1, LoginCount(generic.Account));
        Assert.Equal(1, ActiveSessions(mine.Account));
        Assert.Equal(1, ActiveSessions(other.Account));
        Assert.Equal(1, ActiveSessions(generic.Account));
        Assert.Equal(1, AccountCount(mine.Account));
        Assert.Equal(new TuvimaIdPersonEndResult(false, 0), await _people.EndPersonAsync("sub-generic", Issuer, Now));
        Assert.Equal(1, LoginCount(generic.Account));
    }

    [Fact]
    public async Task APersonIsOnlyEverFoundUnderTheIssuerTheirLoginWasMadeWith()
    {
        var person = SeedPerson("sub-same", "tuvima_id", "Oidc", "external:tuvima_id");

        Assert.Equal(new TuvimaIdPersonEndResult(false, 0), await _people.EndPersonAsync("sub-same", "https://other-id.test/", Now));
        Assert.False(await _people.MarkEmailCheckNeededAsync("sub-same", "https://other-id.test/", Now));
        Assert.Equal(1, LoginCount(person.Account));
        Assert.Equal(1, ActiveSessions(person.Account));
    }

    [Fact]
    public async Task EndingOneOfTwoLoginsOnOneAccount_LeavesTheOtherLoginAndTheSessions_AndEndingTheLastEndsThem()
    {
        var person = SeedPerson("sub-one", "tuvima_id", "Oidc", "external:tuvima_id");
        using (var connection = _database.CreateConnection())
        {
            connection.Execute(
                "INSERT INTO account_external_logins (id, account_id, provider, issuer, subject, linked_at) VALUES (@login, @account, 'tuvima_id', 'https://id.test/', 'sub-two', @now);",
                new { login = Guid.NewGuid(), account = person.Account, now = Now.ToString("O") });
        }

        var first = await _people.EndPersonAsync("sub-one", Issuer, Now);

        Assert.Equal(new TuvimaIdPersonEndResult(true, 0), first);
        Assert.Equal(1, LoginCount(person.Account));
        Assert.Equal(1, ActiveSessions(person.Account));

        var last = await _people.EndPersonAsync("sub-two", Issuer, Now);

        Assert.Equal(new TuvimaIdPersonEndResult(true, 1), last);
        Assert.Equal(0, LoginCount(person.Account));
        Assert.Equal(0, ActiveSessions(person.Account));
    }

    [Fact]
    public async Task ClearingTheLapseNotices_LetsTheNextLapseBeToldOnceMore()
    {
        var person = SeedPerson("sub-a", "tuvima_id", "Oidc", "external:tuvima_id");
        await _people.MarkLapseNoticeShownAsync(person.Account, Now);

        await _people.ClearLapseNoticesAsync();
        Assert.Null(Assert.Single(await _people.GetForAccountAsync(person.Account)).LapseNoticeShownAt);

        await _people.MarkLapseNoticeShownAsync(person.Account, Now.AddDays(30));
        Assert.Equal(Now.AddDays(30), Assert.Single(await _people.GetForAccountAsync(person.Account)).LapseNoticeShownAt);
    }

    [Fact]
    public async Task TheLatestTimeSeen_OnlyEverMovesForward_WhateverWriteCarriesTheTime()
    {
        await LinkAsync();

        await _sync.NoteTimeSeenAsync(Now.AddDays(2));
        await _sync.NoteTimeSeenAsync(Now);
        await _sync.SaveChangesCursorAsync("cursor", Now.AddDays(1));
        await _sync.SavePlanCheckedAsync(Now.AddDays(-5));
        Assert.Equal(Now.AddDays(2), (await _sync.GetAsync()).LatestTimeSeenAt);

        await _sync.SavePlanCheckedAsync(Now.AddDays(3));
        Assert.Equal(Now.AddDays(3), (await _sync.GetAsync()).LatestTimeSeenAt);
    }

    [Fact]
    public async Task TheLatestTimeSeen_IsNotKeptWhileUnlinked_AndGoesWithTheLink()
    {
        await _sync.NoteTimeSeenAsync(Now);
        Assert.Equal(0, SyncRows());

        await LinkAsync();
        await _sync.NoteTimeSeenAsync(Now);
        Assert.Equal(Now, (await _sync.GetAsync()).LatestTimeSeenAt);

        await _links.ClearAsync();
        Assert.Null((await _sync.GetAsync()).LatestTimeSeenAt);
    }

    [Fact]
    public async Task APersonsStateGoesWithTheirLogin_AndTheLapseNoticeIsKeptOnce()
    {
        var person = SeedPerson("sub-a", "tuvima_id", "Oidc", "external:tuvima_id");
        Assert.True(await _people.MarkEmailCheckNeededAsync("sub-a", Issuer, Now));
        Assert.False(await _people.MarkEmailCheckNeededAsync("sub-unknown", Issuer, Now));
        await _people.MarkLapseNoticeShownAsync(person.Account, Now);
        await _people.MarkLapseNoticeShownAsync(person.Account, Now.AddDays(1));

        var held = Assert.Single(await _people.GetForAccountAsync(person.Account));
        Assert.Equal(Now, held.EmailCheckNeededAt);
        Assert.Equal(Now, held.LapseNoticeShownAt);
        Assert.True(held.NeedsLocalPassword);

        await _people.EndPersonAsync("sub-a", Issuer, Now);

        using var connection = _database.CreateConnection();
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM tuvima_id_person_state;"));
    }

    [Fact]
    public async Task APasswordOrAPasskey_MeansNoLocalPasswordIsNeeded()
    {
        var withPassword = SeedPerson("sub-1", "tuvima_id", "Oidc", "external:tuvima_id");
        var withPasskey = SeedPerson("sub-2", "tuvima_id", "Oidc", "external:tuvima_id");
        var neither = SeedPerson("sub-3", "tuvima_id", "Oidc", "external:tuvima_id");
        using (var connection = _database.CreateConnection())
        {
            connection.Execute(
                "INSERT INTO account_credentials (id, account_id, credential_kind, secret_hash, hash_scheme, hash_version, security_stamp, created_at, updated_at) VALUES (@id, @account, 'Password', 'h', 't', 1, 's', @now, @now);",
                new { id = Guid.NewGuid(), account = withPassword.Account, now = Now.ToString("O") });
            connection.Execute(
                "INSERT INTO account_passkeys (credential_id, account_id, name, data_json, created_at) VALUES (@credential, @account, 'Phone', '{}', @now);",
                new { credential = Guid.NewGuid().ToByteArray(), account = withPasskey.Account, now = Now.ToString("O") });
        }

        var people = (await _people.GetLinkedPeopleAsync()).ToDictionary(person => person.AccountId);

        Assert.False(people[withPassword.Account].NeedsLocalPassword);
        Assert.False(people[withPasskey.Account].NeedsLocalPassword);
        Assert.True(people[neither.Account].NeedsLocalPassword);
    }

    private (Guid Account, Guid Profile) SeedPerson(string subject, string provider, string method, string stamp)
    {
        var account = Guid.NewGuid();
        var profile = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute(
            "INSERT INTO profiles (id, display_name, avatar_color, role, created_at) VALUES (@profile, 'Person', '#000000', 'StandardUser', @now);" +
            "INSERT INTO accounts (id, sign_in_name, normalized_sign_in_name, created_at, updated_at, profile_id) VALUES (@account, hex(@account), hex(@account), @now, @now, @profile);" +
            "INSERT INTO account_external_logins (id, account_id, provider, issuer, subject, linked_at) VALUES (@login, @account, @provider, 'https://id.test/', @subject, @now);",
            new { profile, account, login = Guid.NewGuid(), provider, subject, now = Now.ToString("O") });
        SeedSession(account, profile, method, stamp);
        return (account, profile);
    }

    private void SeedSession(Guid account, Guid profile, string method, string stamp)
    {
        using var connection = _database.CreateConnection();
        connection.Execute(
            "INSERT INTO auth_sessions (id, account_id, active_profile_id, token_hash, device_id, device_name, client, authentication_method, security_stamp, created_at, last_seen_at, expires_at) " +
            "VALUES (@id, @account, @profile, @hash, 'd', 'D', 'Dashboard', @method, @stamp, @now, @now, @expires);",
            new { id = Guid.NewGuid(), account, profile, hash = Guid.NewGuid().ToString("N"), method, stamp, now = Now.ToString("O"), expires = Now.AddDays(30).ToString("O") });
    }

    private long SyncRows()
    {
        using var connection = _database.CreateConnection();
        return connection.ExecuteScalar<long>("SELECT COUNT(*) FROM tuvima_id_sync;");
    }

    private int LoginCount(Guid account)
    {
        using var connection = _database.CreateConnection();
        return connection.ExecuteScalar<int>("SELECT COUNT(*) FROM account_external_logins WHERE account_id = @account;", new { account });
    }

    private int ActiveSessions(Guid account)
    {
        using var connection = _database.CreateConnection();
        return connection.ExecuteScalar<int>("SELECT COUNT(*) FROM auth_sessions WHERE account_id = @account AND revoked_at IS NULL;", new { account });
    }

    private int AccountCount(Guid account)
    {
        using var connection = _database.CreateConnection();
        return connection.ExecuteScalar<int>("SELECT COUNT(*) FROM accounts WHERE id = @account;", new { account });
    }
}
