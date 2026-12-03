using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using MediaEngine.TestSupport;

namespace MediaEngine.Storage.Tests;

public sealed class TuvimaIdLinkRepositoryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private readonly string _databasePath;
    private readonly DatabaseConnection _database;
    private readonly TuvimaIdLinkRepository _repository;

    public TuvimaIdLinkRepositoryTests()
    {
        DapperConfiguration.Configure();
        _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_id_link_{Guid.NewGuid():N}.db");
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _repository = new TuvimaIdLinkRepository(_database);
    }

    [Fact]
    public async Task ANewDataStore_HoldsNoLinkRecord()
    {
        Assert.Null(await _repository.GetAsync());
    }

    [Fact]
    public async Task EnsuringTheInstallation_KeepsTheFirstIdForEverAfter()
    {
        var first = await _repository.EnsureInstallationAsync("first-id", Now);
        var second = await _repository.EnsureInstallationAsync("second-id", Now.AddDays(1));

        Assert.Equal("first-id", first.InstallationId);
        Assert.Equal("first-id", second.InstallationId);
        Assert.False(first.IsLinked);
        Assert.Equal(Now, first.CreatedAt);
        Assert.Equal(1, RowCount());
    }

    [Fact]
    public async Task ASavedLink_IsReadBackWithEveryField()
    {
        await _repository.EnsureInstallationAsync("installation", Now);

        await _repository.SaveLinkAsync(new TuvimaIdLinkDetails("server-1", "srv_abc", "My Library", "k7x2m9q4tz.library.tuvima.app", "proof", "thumb-1", Now.AddMinutes(1)));

        var record = (await _repository.GetAsync())!;
        Assert.True(record.IsLinked);
        Assert.Equal("installation", record.InstallationId);
        Assert.Equal("server-1", record.ServerId);
        Assert.Equal("srv_abc", record.ClientId);
        Assert.Equal("My Library", record.ServerName);
        Assert.Equal("k7x2m9q4tz.library.tuvima.app", record.Hostname);
        Assert.Equal("proof", record.PlanProof);
        Assert.Equal("thumb-1", record.KeyThumbprint);
        Assert.Equal(Now.AddMinutes(1), record.LinkedAt);
        Assert.Equal(Now.AddMinutes(1), record.PlanProofFetchedAt);
    }

    [Fact]
    public async Task SavingALink_CanMakeTheMissingInstallationInTheSameWrite()
    {
        await _repository.SaveLinkAsync(new TuvimaIdLinkDetails("server-1", "srv_abc", "Name", null, null, "thumb", Now, InstallationIdIfMissing: "made-here"));

        var record = (await _repository.GetAsync())!;
        Assert.True(record.IsLinked);
        Assert.Equal("made-here", record.InstallationId);
        Assert.Equal(1, RowCount());
    }

    [Fact]
    public async Task SavingALink_KeepsAnInstallationIdThatAlreadyExists()
    {
        await _repository.EnsureInstallationAsync("installation", Now);

        await _repository.SaveLinkAsync(new TuvimaIdLinkDetails("server-1", "srv_abc", "Name", null, null, "thumb", Now, InstallationIdIfMissing: "other"));

        Assert.Equal("installation", (await _repository.GetAsync())!.InstallationId);
    }

    [Fact]
    public async Task ARecordTuvimaIdLetGoOf_KeepsItsFieldsButNoLongerCountsAsLinked()
    {
        await _repository.EnsureInstallationAsync("installation", Now);
        await _repository.SaveLinkAsync(new TuvimaIdLinkDetails("server-1", "srv_abc", "Name", null, null, "thumb", Now));

        await _repository.MarkDroppedByTuvimaIdAsync(Now.AddHours(1));

        var record = (await _repository.GetAsync())!;
        Assert.False(record.IsLinked);
        Assert.Equal(Now.AddHours(1), record.DroppedByTuvimaIdAt);
        Assert.Equal("srv_abc", record.ClientId);
        Assert.Equal("thumb", record.KeyThumbprint);
    }

    [Fact]
    public async Task MarkingAsDropped_DoesNothingForAnInstallationThatWasNeverLinked()
    {
        await _repository.EnsureInstallationAsync("installation", Now);

        await _repository.MarkDroppedByTuvimaIdAsync(Now);

        Assert.Null((await _repository.GetAsync())!.DroppedByTuvimaIdAt);
    }

    [Fact]
    public async Task LinkingAgain_ClearsTheDroppedMark()
    {
        await _repository.EnsureInstallationAsync("installation", Now);
        await _repository.SaveLinkAsync(new TuvimaIdLinkDetails("server-1", "srv_abc", "Name", null, null, "thumb", Now));
        await _repository.MarkDroppedByTuvimaIdAsync(Now.AddHours(1));

        await _repository.SaveLinkAsync(new TuvimaIdLinkDetails("server-2", "srv_def", "Name", null, null, "thumb-2", Now.AddHours(2)));

        var record = (await _repository.GetAsync())!;
        Assert.True(record.IsLinked);
        Assert.Null(record.DroppedByTuvimaIdAt);
    }

    [Fact]
    public async Task SavingALinkBeforeAnInstallationExists_Fails()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _repository.SaveLinkAsync(new TuvimaIdLinkDetails("server-1", "srv_abc", "Name", null, null, "thumb", Now)));
    }

    [Fact]
    public async Task ThePlanProofAndKeyThumbprint_CanBeUpdatedOnALinkedRecord()
    {
        await _repository.EnsureInstallationAsync("installation", Now);
        await _repository.SaveLinkAsync(new TuvimaIdLinkDetails("server-1", "srv_abc", "Name", null, "old", "thumb-1", Now));

        await _repository.SavePlanProofAsync("new", Now.AddDays(1));
        await _repository.SaveKeyThumbprintAsync("thumb-2");

        var record = (await _repository.GetAsync())!;
        Assert.Equal("new", record.PlanProof);
        Assert.Equal(Now.AddDays(1), record.PlanProofFetchedAt);
        Assert.Equal("thumb-2", record.KeyThumbprint);
    }

    [Fact]
    public async Task APlanProof_IsNotStoredForAnInstallationThatIsNotLinked()
    {
        await _repository.EnsureInstallationAsync("installation", Now);

        await _repository.SavePlanProofAsync("proof", Now);

        Assert.Null((await _repository.GetAsync())!.PlanProof);
    }

    [Fact]
    public async Task ClearingTheRecord_RemovesTheLinkAndTheInstallationId()
    {
        await _repository.EnsureInstallationAsync("installation", Now);
        await _repository.SaveLinkAsync(new TuvimaIdLinkDetails("server-1", "srv_abc", "Name", null, null, "thumb", Now));

        await _repository.ClearAsync();
        await _repository.ClearAsync();

        Assert.Null(await _repository.GetAsync());
        Assert.Equal("fresh", (await _repository.EnsureInstallationAsync("fresh", Now)).InstallationId);
    }

    [Fact]
    public void TheTable_HoldsNoColumnForAPrivateKey()
    {
        using var connection = _database.CreateConnection();
        var columns = connection.Query<string>("SELECT name FROM pragma_table_info('tuvima_id_link');").ToList();

        Assert.DoesNotContain(columns, name => name.Contains("private", StringComparison.OrdinalIgnoreCase) || name.Contains("secret", StringComparison.OrdinalIgnoreCase));
    }

    private long RowCount()
    {
        using var connection = _database.CreateConnection();
        return connection.ExecuteScalar<long>("SELECT COUNT(1) FROM tuvima_id_link;");
    }

    public void Dispose()
    {
        _database.Dispose();
        TestTemp.DeleteDatabase(_databasePath);
    }
}
