using System.Text.Json;
using Dapper;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Events;
using MediaEngine.TestSupport;

namespace MediaEngine.Storage.Tests;

/// <summary>
/// Health pass WP21: workers wake when work arrives instead of on a short timer, with a slow safety timer behind it. These tests cover the
/// signal itself and the places that announce work (the shared task list, the application event list and the file write list), on a real
/// temporary data store.
/// </summary>
public sealed class WorkSignalTests : IDisposable
{
    private static readonly TimeSpan Slow = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Prompt = TimeSpan.FromSeconds(5);

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"tuvima_signal_{Guid.NewGuid():N}.db");
    private readonly WorkSignal _signal = new();
    private readonly DatabaseConnection _db;

    public WorkSignalTests()
    {
        DapperConfiguration.Configure();
        _db = new DatabaseConnection(_dbPath) { Signals = _signal };
        _db.InitializeSchema();
        _db.RunStartupChecks();
    }

    public void Dispose()
    {
        try { _db.Dispose(); } catch (Exception) { /* best-effort test cleanup */ }
        foreach (var path in new[] { _dbPath, $"{_dbPath}-wal", $"{_dbPath}-shm" })
        {
            try { File.Delete(path); } catch (IOException) { /* best-effort test cleanup */ }
        }
    }

    // ----- the signal ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AWaitingWorker_WakesPromptly_WhenWorkOfItsKindIsRaised()
    {
        var watch = _signal.Watch(["a"]);
        var waiting = watch.WaitAsync(Slow, CancellationToken.None);
        await Task.Delay(100);
        Assert.False(waiting.IsCompleted);

        _signal.Raise("a");

        await waiting.WaitAsync(Prompt);
    }

    [Fact]
    public async Task AWaitingWorker_DoesNotWake_ForWorkOfAnotherKind()
    {
        var watch = _signal.Watch(["a"]);
        var waiting = watch.WaitAsync(Slow, CancellationToken.None);

        _signal.Raise("b");
        await Task.Delay(300);

        Assert.False(waiting.IsCompleted);
        _signal.Raise("a");
        await waiting.WaitAsync(Prompt);
    }

    [Fact]
    public async Task WorkRaisedBetweenTheLookAndTheWait_IsNeverMissed()
    {
        var watch = _signal.Watch(["a"]);
        _signal.Raise("a");

        await watch.WaitAsync(Slow, CancellationToken.None).WaitAsync(Prompt);
    }

    [Fact]
    public async Task WithNoSignal_TheWaiterStillWakesOnTheSafetyTimer()
    {
        var watch = _signal.Watch(["a"]);
        var started = DateTimeOffset.UtcNow;

        await watch.WaitAsync(TimeSpan.FromMilliseconds(200), CancellationToken.None).WaitAsync(Prompt);

        Assert.InRange(DateTimeOffset.UtcNow - started, TimeSpan.FromMilliseconds(150), Prompt);
    }

    [Fact]
    public async Task RaisingEverything_WakesAWaiterOfAnyKind()
    {
        var watch = _signal.Watch(["a"]);
        var waiting = watch.WaitAsync(Slow, CancellationToken.None);

        _signal.RaiseAll();

        await waiting.WaitAsync(Prompt);
    }

    [Fact]
    public async Task ARetryScheduledForALaterTime_WakesTheWaiterWhenItComesDue_NotAtTheEndOfTheSafetyTimer()
    {
        var watch = _signal.Watch(["a"]);
        var started = DateTimeOffset.UtcNow;
        var waiting = watch.WaitAsync(Slow, CancellationToken.None);

        _signal.WakeAt("a", started.AddSeconds(1));

        await waiting.WaitAsync(Prompt);
        Assert.InRange(DateTimeOffset.UtcNow - started, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(4));
    }

    [Fact]
    public async Task ARetryScheduledForAnotherKind_DoesNotWakeTheWaiter_WhenItComesDue()
    {
        var watch = _signal.Watch(["a"]);
        var waiting = watch.WaitAsync(Slow, CancellationToken.None);

        _signal.WakeAt("b", DateTimeOffset.UtcNow.AddMilliseconds(300));
        await Task.Delay(1500);

        Assert.False(waiting.IsCompleted, "A retry of another kind must not wake this waiter.");
        _signal.Raise("a");
        await waiting.WaitAsync(Prompt);
    }

    [Fact]
    public async Task ARetryThatCameDueWhileTheWorkerWasLooking_EndsTheNextWaitAtOnce()
    {
        var watch = _signal.Watch(["a"]);
        _signal.WakeAt("a", DateTimeOffset.UtcNow);
        await Task.Delay(1100);

        await watch.WaitAsync(Slow, CancellationToken.None).WaitAsync(Prompt);
    }

    [Fact]
    public async Task ARetryThatWasDueBeforeTheLookBegan_DoesNotEndTheWait()
    {
        _signal.WakeAt("a", DateTimeOffset.UtcNow);
        await Task.Delay(1100);
        var watch = _signal.Watch(["a"]);

        var waiting = watch.WaitAsync(Slow, CancellationToken.None);
        await Task.Delay(300);

        Assert.False(waiting.IsCompleted);
        _signal.Raise("a");
        await waiting.WaitAsync(Prompt);
    }

    [Fact]
    public async Task ACancelledWait_EndsWithACancellation()
    {
        using var cancel = new CancellationTokenSource();
        var waiting = _signal.Watch(["a"]).WaitAsync(Slow, cancel.Token);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Prompt));
    }

    // ----- the shared task list ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AddingATask_WakesTheWorkersOfItsKind_AndNoOtherKind()
    {
        var repository = new MediaOperationRepository(_db, _signal);
        var forLyrics = _signal.Watch([MediaOperationType.TextTrackLyrics]);
        var forFrames = _signal.Watch([MediaOperationType.PlaybackBookmarkFrame]);

        await repository.EnsureAsync(Operation(MediaOperationType.TextTrackLyrics));

        await forLyrics.WaitAsync(Slow, CancellationToken.None).WaitAsync(Prompt);
        var other = forFrames.WaitAsync(TimeSpan.FromMilliseconds(300), CancellationToken.None);
        var started = DateTimeOffset.UtcNow;
        await other.WaitAsync(Prompt);
        Assert.True(DateTimeOffset.UtcNow - started >= TimeSpan.FromMilliseconds(250), "A task of another kind must not wake this worker.");
    }

    [Fact]
    public async Task AddingATaskThatAlreadyExists_AnnouncesNothing()
    {
        var repository = new MediaOperationRepository(_db, _signal);
        var operation = Operation(MediaOperationType.TextTrackLyrics);
        await repository.EnsureAsync(operation);
        var watch = _signal.Watch([MediaOperationType.TextTrackLyrics]);

        await repository.EnsureAsync(operation);

        var waiting = watch.WaitAsync(TimeSpan.FromMilliseconds(300), CancellationToken.None);
        var started = DateTimeOffset.UtcNow;
        await waiting.WaitAsync(Prompt);
        Assert.True(DateTimeOffset.UtcNow - started >= TimeSpan.FromMilliseconds(250));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(250, 2)]
    public async Task ATaskSetAsideForARetry_WakesTheWorkersWhenItIsDue_AndNotBefore(int startMilliseconds, int wakeSecond)
    {
        var clock = new SteppingClock(DateTimeOffset.UnixEpoch.AddMilliseconds(startMilliseconds));
        var signal = new WorkSignal(clock);
        var repository = new MediaOperationRepository(_db, signal);
        var task = await repository.EnsureAsync(Operation(MediaOperationType.TextTrackLyrics));
        using var stop = new CancellationTokenSource();
        var waiting = signal.Watch([MediaOperationType.TextTrackLyrics]).WaitAsync(Slow, stop.Token);
        var otherWaiting = signal.Watch([MediaOperationType.PlaybackBookmarkFrame]).WaitAsync(Slow, stop.Token);
        var due = clock.GetUtcNow().AddSeconds(1);

        await repository.MarkFailedRetryableAsync(task.Id, "try again", due);

        // Both watches replace their initial safety timers after the announcement.
        var timers = await clock.PendingTimersAsync(Task.WhenAny(waiting, otherWaiting), minimumCreated: 4);
        Assert.Equal(2, timers.Length);
        Assert.Single(timers, timer => timer.DueTime == Slow);
        var retry = Assert.Single(timers, timer => timer.DueTime != Slow);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(wakeSecond), retry.FiresAt);
        Assert.False(waiting.IsCompleted);
        clock.Fire(retry);
        await waiting.WaitAsync(Prompt);
        Assert.False(otherWaiting.IsCompleted, "A retry of one kind of task must not wake the workers of another kind.");
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => otherWaiting.WaitAsync(Prompt));
    }

    [Fact]
    public async Task AResumedTask_AndAReclaimedTask_WakeTheWorkers()
    {
        var repository = new MediaOperationRepository(_db, _signal);
        var task = await repository.EnsureAsync(Operation(MediaOperationType.TextTrackLyrics));
        await repository.PauseAsync(task.Id);
        var afterResume = _signal.Watch([MediaOperationType.TextTrackLyrics]);

        Assert.True(await repository.ResumePausedAsync(task.Id));

        await afterResume.WaitAsync(Slow, CancellationToken.None).WaitAsync(Prompt);

        var leased = await repository.LeaseNextAsync("worker", [MediaOperationType.TextTrackLyrics], 1, TimeSpan.FromMinutes(1));
        Assert.Single(leased);
        var afterReclaim = _signal.Watch([MediaOperationType.TextTrackLyrics]);
        Assert.Equal(1, await repository.ReclaimStuckAsync(TimeSpan.Zero));
        await afterReclaim.WaitAsync(Slow, CancellationToken.None).WaitAsync(Prompt);
    }

    // ----- the application event list ------------------------------------------------------------------------------------------

    [Fact]
    public async Task ARecordedEvent_WakesTheEventForwarder_OnlyOnceTheWriteHasCommitted()
    {
        var events = new ApplicationEventRepository(_db);
        var watch = _signal.Watch([WorkSignalKeys.ApplicationEvents]);
        var seenWhenWoken = -1L;

        await events.AppendAsync(Stored());
        await watch.WaitAsync(Slow, CancellationToken.None).WaitAsync(Prompt);
        seenWhenWoken = (await events.GetBoundsAsync()).LatestSequence ?? 0;

        Assert.Equal(1, seenWhenWoken);
    }

    [Fact]
    public async Task AnEventInALargerWrite_IsAnnouncedAfterThatWriteCommits_AndNeverWhenItIsRolledBack()
    {
        var outbox = new ApplicationEventOutboxWriter();
        var watch = _signal.Watch([WorkSignalKeys.ApplicationEvents]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            outbox.Append(connection, transaction, Draft(), token);
            throw new InvalidOperationException("The larger write failed.");
        }));
        var afterFailure = watch.WaitAsync(TimeSpan.FromMilliseconds(300), CancellationToken.None);
        var started = DateTimeOffset.UtcNow;
        await afterFailure.WaitAsync(Prompt);
        Assert.True(DateTimeOffset.UtcNow - started >= TimeSpan.FromMilliseconds(250), "A write that failed announces nothing.");
        Assert.Null((await new ApplicationEventRepository(_db).GetBoundsAsync()).LatestSequence);

        await _db.ExecuteWriteAsync((connection, transaction, token) => outbox.Append(connection, transaction, Draft(), token));
        await watch.WaitAsync(Slow, CancellationToken.None).WaitAsync(Prompt);
    }

    [Fact]
    public async Task TheForwardersPlace_IsKeptInTheDataStore_AndSurvivesANewConnection()
    {
        var events = new ApplicationEventRepository(_db);
        Assert.Null(await events.GetForwardedSequenceAsync());

        await events.SaveForwardedSequenceAsync(41);
        await events.SaveForwardedSequenceAsync(42);

        using var second = new DatabaseConnection(_dbPath);
        Assert.Equal(42, await new ApplicationEventRepository(second).GetForwardedSequenceAsync());
    }

    // ----- the file write list ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task QueueingAFileWrite_OrAFiling_DoesNotWakeTheScheduler_BecauseItWaitsForTheScheduledRun()
    {
        var intents = new MediaFileWriteIntentRepository(_db);
        var asset = AddAsset();
        var watch = _signal.Watch([WorkSignalKeys.FileWrites]);

        await intents.EnqueueAssetsAsync([asset], "auto_match");
        await intents.RequestFilingAsync(asset, held: false);

        var waiting = watch.WaitAsync(TimeSpan.FromMilliseconds(400), CancellationToken.None);
        var started = DateTimeOffset.UtcNow;
        await waiting.WaitAsync(Prompt);
        Assert.True(DateTimeOffset.UtcNow - started >= TimeSpan.FromMilliseconds(350), "Waiting writes must not wake the scheduler.");
    }

    [Fact]
    public async Task AMoveAskedForInsideAnotherWrite_WakesTheSchedulerAfterThatWriteCommits()
    {
        var asset = AddAsset();
        var watch = _signal.Watch([WorkSignalKeys.FileWrites]);

        await _db.ExecuteWriteAsync((connection, transaction, token) =>
            MediaFileWriteIntentRepository.UpsertAsset(
                connection, transaction, asset, "library_move", "move:" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, requestMove: true));

        await watch.WaitAsync(Slow, CancellationToken.None).WaitAsync(Prompt);
    }

    // ----- helpers ---------------------------------------------------------------------------------------------------------------

    private static MediaOperation Operation(string type) => new()
    {
        OperationType = type,
        OperationKind = MediaOperationKind.TextTrack,
        Status = MediaOperationStatus.Queued,
        QueueName = "text_track",
        IdempotencyKey = $"signal:{Guid.NewGuid():N}",
    };

    private static ApplicationEventDraft Draft() => new(
        "ingestion.started", 1, DateTimeOffset.UtcNow, new ApplicationEventSubject("server", "local"), JsonDocument.Parse("{}").RootElement);

    private static StoredApplicationEvent Stored() => new(
        0, Guid.NewGuid(), "ingestion.started", 1, DateTimeOffset.UtcNow, Guid.NewGuid().ToString("D"),
        new ApplicationEventSubject("server", "local"), "{}");

    private Guid AddAsset()
    {
        var work = Guid.NewGuid();
        var edition = Guid.NewGuid();
        var asset = Guid.NewGuid();
        using var connection = _db.CreateConnection();
        connection.Execute("INSERT INTO works(id,media_type,work_kind) VALUES(@work,'Music','child');", new { work });
        connection.Execute("INSERT INTO editions(id,work_id) VALUES(@edition,@work);", new { edition, work });
        connection.Execute(
            "INSERT INTO media_assets(id,edition_id,content_hash,file_path_root) VALUES(@asset,@edition,@hash,@path);",
            new { asset, edition, hash = Guid.NewGuid().ToString("N"), path = Path.Combine(Path.GetTempPath(), $"{asset:N}.flac") });
        return asset;
    }
}
