using Dapper;
using MediaEngine.Contracts.Playback;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Storage.Tests;

/// <summary>Conversion jobs are claimed with an owner and a lease, so one abandoned by a restart is put back and one being worked on is not (health-pass WP2).</summary>
public sealed class EncodeJobLeaseRepositoryTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"tuvima_encode_job_lease_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly PlaybackStateRepository _repository;
    private readonly Guid _assetId;

    public EncodeJobLeaseRepositoryTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_path);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _repository = new PlaybackStateRepository(_database);
        _assetId = SeedAsset();
    }

    [Fact]
    public void TheEncodeJobTable_HasAnOwnerAndALeaseTime()
    {
        using var connection = _database.CreateConnection();
        var columns = connection.Query<string>("SELECT name FROM pragma_table_info('encode_jobs');").ToHashSet();

        Assert.Contains("lease_owner", columns);
        Assert.Contains("lease_expires_at", columns);
    }

    [Fact]
    public async Task AClaimedJob_RecordsItsOwnerAndLease_AndIsNotOfferedAgain()
    {
        await _repository.QueueEncodeJobAsync(_assetId, "mobile-small", "hash", null);

        var claimed = await _repository.LeaseNextEncodeJobAsync("engine-a", TimeSpan.FromMinutes(5));

        Assert.NotNull(claimed);
        Assert.Null(await _repository.LeaseNextEncodeJobAsync("engine-b", TimeSpan.FromMinutes(5)));
        var (owner, expires) = ReadLease(claimed.Id);
        Assert.Equal("engine-a", owner);
        Assert.True(DateTimeOffset.Parse(expires!) > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task AJobClaimedByAnEarlierEngine_GoesBackToTheQueueWhenANewEngineStarts_EvenIfItsLeaseHasNotRunOut()
    {
        await _repository.QueueEncodeJobAsync(_assetId, "mobile-small", "hash", null);
        var claimed = Assert.IsType<LeasedEncodeJob>(await _repository.LeaseNextEncodeJobAsync("engine-before-restart", TimeSpan.FromMinutes(5)));

        var recovered = Assert.Single(await _repository.RecoverAbandonedEncodeJobsAsync("engine-after-restart"));

        Assert.Equal(claimed.Id, recovered.Id);
        Assert.False(recovered.Failed);
        var job = Assert.Single(await _repository.ListEncodeJobsAsync());
        Assert.Equal(EncodeJobStatuses.Queued, job.Status);
        Assert.Equal(1, job.RetryCount);
        Assert.Equal((null, null), ReadLease(claimed.Id));
        var offeredAgain = Assert.IsType<LeasedEncodeJob>(await _repository.LeaseNextEncodeJobAsync("engine-after-restart", TimeSpan.FromMinutes(5)));
        Assert.Equal(claimed.Id, offeredAgain.Id);
    }

    [Fact]
    public async Task AJobWhoseLeaseRanOut_IsPutBack_EvenForTheEngineThatClaimedIt()
    {
        await _repository.QueueEncodeJobAsync(_assetId, "mobile-small", "hash", null);
        var claimed = Assert.IsType<LeasedEncodeJob>(await _repository.LeaseNextEncodeJobAsync("engine-a", TimeSpan.FromMinutes(-1)));

        var recovered = Assert.Single(await _repository.RecoverAbandonedEncodeJobsAsync("engine-a"));

        Assert.Equal(claimed.Id, recovered.Id);
        Assert.Equal(EncodeJobStatuses.Queued, Assert.Single(await _repository.ListEncodeJobsAsync()).Status);
    }

    [Fact]
    public async Task AJobBeingWorkedOn_IsNotPutBackOrOfferedTwice()
    {
        await _repository.QueueEncodeJobAsync(_assetId, "mobile-small", "hash", null);
        var claimed = Assert.IsType<LeasedEncodeJob>(await _repository.LeaseNextEncodeJobAsync("engine-a", TimeSpan.FromMinutes(5)));

        Assert.Empty(await _repository.RecoverAbandonedEncodeJobsAsync("engine-a"));
        Assert.Null(await _repository.LeaseNextEncodeJobAsync("engine-a", TimeSpan.FromMinutes(5)));
        Assert.Equal(EncodeJobStatuses.Running, Assert.Single(await _repository.ListEncodeJobsAsync()).Status);
        Assert.Equal("engine-a", ReadLease(claimed.Id).Owner);
    }

    [Fact]
    public async Task RenewingTheLease_KeepsALongJobFromBeingTakenBack_AndOnlyTheHolderCanRenew()
    {
        await _repository.QueueEncodeJobAsync(_assetId, "mobile-small", "hash", null);
        var claimed = Assert.IsType<LeasedEncodeJob>(await _repository.LeaseNextEncodeJobAsync("engine-a", TimeSpan.FromMinutes(-1)));

        Assert.False(await _repository.RenewEncodeJobLeaseAsync(claimed.Id, "engine-b", TimeSpan.FromMinutes(5)));
        Assert.True(await _repository.RenewEncodeJobLeaseAsync(claimed.Id, "engine-a", TimeSpan.FromMinutes(5)));

        Assert.Empty(await _repository.RecoverAbandonedEncodeJobsAsync("engine-a"));
    }

    [Fact]
    public async Task AJobAbandonedOnEveryTry_IsFailedInsteadOfQueuedAgainForever()
    {
        await _repository.QueueEncodeJobAsync(_assetId, "mobile-small", "hash", null);
        var lastRecovery = default(RecoveredEncodeJob);
        for (var attempt = 1; attempt <= EncodeJobLease.MaxAttempts; attempt++)
        {
            Assert.NotNull(await _repository.LeaseNextEncodeJobAsync($"engine-{attempt}", TimeSpan.FromMinutes(5)));
            lastRecovery = Assert.Single(await _repository.RecoverAbandonedEncodeJobsAsync("engine-next"));
        }

        Assert.True(lastRecovery!.Failed);
        var job = Assert.Single(await _repository.ListEncodeJobsAsync());
        Assert.Equal(EncodeJobStatuses.Failed, job.Status);
        Assert.Equal(EncodeJobLease.MaxAttempts, job.RetryCount);
        Assert.Null(await _repository.LeaseNextEncodeJobAsync("engine-next", TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public async Task ACompletedJob_ReleasesItsLease_AndIsNeverPutBack()
    {
        await _repository.QueueEncodeJobAsync(_assetId, "mobile-small", "hash", null);
        var claimed = Assert.IsType<LeasedEncodeJob>(await _repository.LeaseNextEncodeJobAsync("engine-a", TimeSpan.FromMinutes(5)));

        await _repository.CompleteEncodeJobAsync(claimed, _path + ".media", "Phone", "mp4", "h264", "aac", 1280, 720, 2500);

        Assert.Equal((null, null), ReadLease(claimed.Id));
        Assert.Empty(await _repository.RecoverAbandonedEncodeJobsAsync("engine-after-restart"));
        Assert.Equal(EncodeJobStatuses.Complete, Assert.Single(await _repository.ListEncodeJobsAsync()).Status);
    }

    [Fact]
    public async Task AWorkerThatLostItsJob_CannotCompleteIt_AndLeavesNoVariantBehind()
    {
        var (stale, current) = await ClaimThenHandOverAsync();

        var completed = await _repository.CompleteEncodeJobAsync(
            stale, _path + ".media", "Phone", "mp4", "h264", "aac", 1280, 720, 2500, null, default, "engine-old");

        Assert.False(completed);
        Assert.Equal(EncodeJobStatuses.Running, Assert.Single(await _repository.ListEncodeJobsAsync()).Status);
        Assert.Equal("engine-new", ReadLease(current.Id).Owner);
        using var connection = _database.CreateConnection();
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM offline_variants;"));
    }

    [Fact]
    public async Task AWorkerThatLostItsJob_CannotFailIt_ButTheCurrentHolderCan()
    {
        var (stale, current) = await ClaimThenHandOverAsync();

        Assert.False(await _repository.FailEncodeJobAsync(stale.Id, "late failure", default, "engine-old"));
        Assert.Equal(EncodeJobStatuses.Running, Assert.Single(await _repository.ListEncodeJobsAsync()).Status);

        Assert.True(await _repository.FailEncodeJobAsync(current.Id, "real failure", default, "engine-new"));
        Assert.Equal(EncodeJobStatuses.Failed, Assert.Single(await _repository.ListEncodeJobsAsync()).Status);
    }

    [Fact]
    public async Task AWorkerThatLostItsJob_CannotCancelIt_ButTheCurrentHolderCan()
    {
        var (stale, current) = await ClaimThenHandOverAsync();

        Assert.False(await _repository.CancelEncodeJobAsync(stale.Id, null, null, default, "engine-old"));
        Assert.Equal(EncodeJobStatuses.Running, Assert.Single(await _repository.ListEncodeJobsAsync()).Status);

        Assert.True(await _repository.CancelEncodeJobAsync(current.Id, null, null, default, "engine-new"));
        Assert.Equal(EncodeJobStatuses.Cancelled, Assert.Single(await _repository.ListEncodeJobsAsync()).Status);
    }

    /// <summary>One job claimed by "engine-old", put back by a recovery, then claimed again by "engine-new".</summary>
    private async Task<(LeasedEncodeJob Stale, LeasedEncodeJob Current)> ClaimThenHandOverAsync()
    {
        await _repository.QueueEncodeJobAsync(_assetId, "mobile-small", "hash", null);
        var stale = Assert.IsType<LeasedEncodeJob>(await _repository.LeaseNextEncodeJobAsync("engine-old", TimeSpan.FromMinutes(5)));
        Assert.Single(await _repository.RecoverAbandonedEncodeJobsAsync("engine-new"));
        var current = Assert.IsType<LeasedEncodeJob>(await _repository.LeaseNextEncodeJobAsync("engine-new", TimeSpan.FromMinutes(5)));
        return (stale, current);
    }

    private (string? Owner, string? Expires) ReadLease(Guid jobId)
    {
        using var connection = _database.CreateConnection();
        var row = connection.QuerySingle("SELECT lease_owner AS Owner, lease_expires_at AS Expires FROM encode_jobs WHERE id = @jobId;", new { jobId });
        return ((string?)row.Owner, (string?)row.Expires);
    }

    private Guid SeedAsset()
    {
        var work = Guid.NewGuid();
        var edition = Guid.NewGuid();
        var asset = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute(
            """
            INSERT INTO works (id, media_type) VALUES (@work, 'Movies');
            INSERT INTO editions (id, work_id) VALUES (@edition, @work);
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, status) VALUES (@asset, @edition, 'hash', '/library/film.mp4', 'Normal');
            """,
            new { work, edition, asset });
        return asset;
    }

    public void Dispose()
    {
        _database.Dispose();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            try { File.Delete(file); } catch (IOException) { /* the temp file is disposable */ }
        }
    }
}
