using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;

namespace MediaEngine.Storage.Tests;

public sealed class WatchTogetherSettingsRepositoryTests : IDisposable
{
    private readonly string _databasePath;
    private readonly DatabaseConnection _database;
    private readonly WatchTogetherSettingsRepository _repository;

    public WatchTogetherSettingsRepositoryTests()
    {
        DapperConfiguration.Configure();
        _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_watch_together_{Guid.NewGuid():N}.db");
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _repository = new WatchTogetherSettingsRepository(_database);
    }

    [Fact]
    public async Task APersonWhoNeverChangedAnything_GetsInvitesOnAndKidsNotAllowed()
    {
        var settings = await _repository.GetAsync(SeedProfile("Alex"));

        Assert.Equal(WatchTogetherProfileSettings.Default, settings);
        Assert.True(settings.AllowInvites);
        Assert.False(settings.KidsMayJoin);
    }

    [Fact]
    public async Task TheChatCardAnswer_StartsAsNo_IsKeptPerProfile_AndCanBeCleared()
    {
        var alex = SeedProfile("Alex");
        var maya = SeedProfile("Maya");

        Assert.False(await _repository.GetChatCardAgreedAsync(alex));

        await _repository.SetChatCardAgreedAsync(alex, true);
        Assert.True(await _repository.GetChatCardAgreedAsync(alex));
        Assert.False(await _repository.GetChatCardAgreedAsync(maya));

        await _repository.SetChatCardAgreedAsync(alex, false);
        Assert.False(await _repository.GetChatCardAgreedAsync(alex));
    }

    [Fact]
    public async Task TheChatCardAnswer_LeavesInvitesAndKidsChoicesAlone_InEitherOrder()
    {
        var alex = SeedProfile("Alex");
        var maya = SeedProfile("Maya");

        // An answer first gives the defaults for the rest; a settings save afterwards keeps the answer.
        await _repository.SetChatCardAgreedAsync(alex, true);
        Assert.Equal(WatchTogetherProfileSettings.Default, await _repository.GetAsync(alex));
        await _repository.SaveAsync(alex, new WatchTogetherProfileSettings(false, true));
        Assert.True(await _repository.GetChatCardAgreedAsync(alex));
        Assert.Equal(new WatchTogetherProfileSettings(false, true), await _repository.GetAsync(alex));

        await _repository.SaveAsync(maya, new WatchTogetherProfileSettings(false, false));
        await _repository.SetChatCardAgreedAsync(maya, true);
        Assert.Equal(new WatchTogetherProfileSettings(false, false), await _repository.GetAsync(maya));
    }

    [Fact]
    public async Task TheChatCardAnswer_ForAProfileThatDoesNotExist_IsRefused()
    {
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _repository.SetChatCardAgreedAsync(Guid.NewGuid(), true));
    }

    [Fact]
    public async Task SavedSettings_AreReadBackAndReplacedInTheSameRow()
    {
        var profile = SeedProfile("Alex");

        await _repository.SaveAsync(profile, new WatchTogetherProfileSettings(false, true));
        Assert.Equal(new WatchTogetherProfileSettings(false, true), await _repository.GetAsync(profile));

        await _repository.SaveAsync(profile, new WatchTogetherProfileSettings(true, true));
        Assert.Equal(new WatchTogetherProfileSettings(true, true), await _repository.GetAsync(profile));
        Assert.Equal(1, RowCount(profile));
    }

    [Fact]
    public async Task TwoProfiles_KeepTheirOwnSettings()
    {
        var alex = SeedProfile("Alex");
        var bea = SeedProfile("Bea");

        await _repository.SaveAsync(alex, new WatchTogetherProfileSettings(false, false));

        Assert.False((await _repository.GetAsync(alex)).AllowInvites);
        Assert.True((await _repository.GetAsync(bea)).AllowInvites);
    }

    [Fact]
    public async Task DeletingAProfile_RemovesItsSettings()
    {
        var alex = SeedProfile("Alex");
        await _repository.SaveAsync(alex, new WatchTogetherProfileSettings(false, false));

        using (var connection = _database.CreateConnection())
        {
            connection.Execute("DELETE FROM profiles WHERE id = @alex;", new { alex });
        }

        Assert.Equal(0, RowCount(alex));
    }

    [Fact]
    public async Task SavingForAProfileThatDoesNotExist_Fails()
    {
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => _repository.SaveAsync(Guid.NewGuid(), WatchTogetherProfileSettings.Default));
    }

    [Fact]
    public void TheDataStore_HoldsNoTableForSessionsOrRooms()
    {
        using var connection = _database.CreateConnection();
        var tables = connection.Query<string>("SELECT name FROM sqlite_master WHERE type = 'table' AND name LIKE '%watch_together%';").ToList();

        Assert.Equal(["profile_watch_together_settings"], tables);
    }

    private int RowCount(Guid profileId)
    {
        using var connection = _database.CreateConnection();
        return connection.ExecuteScalar<int>(
            "SELECT COUNT(1) FROM profile_watch_together_settings WHERE profile_id = @profileId;", new { profileId });
    }

    private Guid SeedProfile(string name)
    {
        var id = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute(
            "INSERT INTO profiles(id, display_name, role, created_at) VALUES (@id, @name, 'StandardUser', @createdAt);",
            new { id, name, createdAt = DateTimeOffset.UtcNow.ToString("O") });
        return id;
    }

    public void Dispose()
    {
        _database.Dispose();
        try { File.Delete(_databasePath); }
        catch (IOException) { }
    }
}
