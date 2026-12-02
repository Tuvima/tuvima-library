using Dapper;
using MediaEngine.Api.Services.Playback;
using MediaEngine.Application.Pipeline;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Models;
using MediaEngine.Processors;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using MediaEngine.Storage.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins how the scrub-preview worker uses the shared task list: what it claims, how long it waits, how it finishes each outcome and
/// when it gives up (health pass WP17: written before the loop moved into the shared worker base, and unchanged by the move).
/// </summary>
public sealed class ScrubPreviewWorkerPinTests : IDisposable
{
    private readonly ScrubPreviewWorld _world = new();
    private readonly RecordingOperationRepository _operations;

    public ScrubPreviewWorkerPinTests() => _operations = new RecordingOperationRepository(_world.Operations);

    public void Dispose() => _world.Dispose();

    private ScrubPreviewOperationWorker Worker(bool transcoding = false) => new(
        _operations, new WorkSignal(), _world.Generator, new Transcodes { IsBusy = transcoding }, _world.Configuration,
        NullLogger<ScrubPreviewOperationWorker>.Instance);

    [Fact]
    public async Task AnEmptyList_IsClaimedOneAtATimeForTwoHours_AndTheWorkerWaitsForTheNextFile()
    {
        var wait = await Worker().RunOnceAsync(CancellationToken.None);

        Assert.Equal(MediaOperationWorker.UntilWork, wait);
        var lease = Assert.Single(_operations.LeaseSnapshot());
        Assert.Equal(WorkerPin.Owner("scrub-previews"), lease.Owner);
        Assert.Equal([MediaOperationType.PlaybackScrubPreviews], lease.Types);
        Assert.Equal(1, lease.BatchSize);
        Assert.Equal(TimeSpan.FromHours(2), lease.Duration);
    }

    [Fact]
    public async Task WithTheSwitchOff_NothingIsClaimed_AndTheWorkerWaitsThirtySeconds()
    {
        _world.Save(settings => settings.ScrubPreviews.Enabled = false);

        var wait = await Worker().RunOnceAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.FromSeconds(30), wait);
        Assert.Equal(0, _operations.LeaseCount);
    }

    [Fact]
    public async Task WhileATranscodeIsServed_NothingIsClaimed_AndTheWorkerWaitsThirtySeconds()
    {
        var wait = await Worker(transcoding: true).RunOnceAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.FromSeconds(30), wait);
        Assert.Equal(0, _operations.LeaseCount);
    }

    [Fact]
    public async Task ATaskWithoutAFile_IsFinishedForGood_AtOnce_WithoutRenewingAnyClaim()
    {
        var queued = await WorkerPin.QueueAsync(_operations, MediaOperationType.PlaybackScrubPreviews, null);

        var wait = await Worker().RunOnceAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.Zero, wait);
        var after = await WorkerPin.ReloadAsync(_operations, queued.Id);
        Assert.Equal(MediaOperationStatus.FailedTerminal, after.Status);
        Assert.Equal("The queued operation has no media asset target.", after.LastError);
        Assert.Empty(_operations.Renewals);
    }

    [Fact]
    public async Task AFileThatIsGone_IsRecordedAsNoResult_AndTheWorkerLooksAgainAtOnce()
    {
        var assetId = await _world.AddVideoAsync("gone.mp4", seconds: 12, makeFile: false);
        await _world.Queue.EnqueueAsync(assetId, "gone", "h", CancellationToken.None);

        var wait = await Worker().RunOnceAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.Zero, wait);
        var after = Assert.Single(await _world.Operations.GetByEntityAsync(assetId));
        Assert.Equal(MediaOperationStatus.NoResult, after.Status);
        Assert.Equal("source_missing", after.MissingReason);
        Assert.Contains(nameof(IMediaOperationRepository.UpdateStageAsync), _operations.Calls);
        Assert.Contains(nameof(IMediaOperationRepository.MarkNoResultAsync), _operations.Calls);
    }

    [Fact]
    public async Task WithoutFfmpeg_TheTaskWaitsAnHour_AndTheWorkerBacksOffFiveMinutes()
    {
        using var world = new ScrubPreviewWorld(new ScrubPreviewWorld.MissingFfmpeg());
        var operations = new RecordingOperationRepository(world.Operations);
        var assetId = await world.AddVideoAsync("film.mp4", seconds: 12);
        await world.Queue.EnqueueAsync(assetId, "film", "h", CancellationToken.None);
        var worker = new ScrubPreviewOperationWorker(
            operations, new WorkSignal(), world.Generator, new Transcodes(), world.Configuration, NullLogger<ScrubPreviewOperationWorker>.Instance);

        var wait = await worker.RunOnceAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.FromMinutes(5), wait);
        var after = Assert.Single(await world.Operations.GetByEntityAsync(assetId));
        Assert.Equal(MediaOperationStatus.RetryWaiting, after.Status);
        WorkerPin.AssertRetryIn(after.NextRetryAt, TimeSpan.FromHours(1));
        Assert.Contains(nameof(IMediaOperationRepository.MarkFailedRetryableForOutcomeAsync), operations.Calls);
    }

    [Fact]
    public async Task AFailedFile_IsTriedAgainInHalfAnHour_ThenGivenUpOnAfterTheThirdFailure()
    {
        using var world = new ScrubPreviewWorld(new BrokenFfmpeg());
        var operations = new RecordingOperationRepository(world.Operations);
        var assetId = await world.AddVideoAsync("film.mp4", seconds: 12);
        await world.Queue.EnqueueAsync(assetId, "film", "h", CancellationToken.None);
        var worker = new ScrubPreviewOperationWorker(
            operations, new WorkSignal(), world.Generator, new Transcodes(), world.Configuration, NullLogger<ScrubPreviewOperationWorker>.Instance);

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            Assert.Equal(TimeSpan.Zero, await worker.RunOnceAsync(CancellationToken.None));
            var waiting = Assert.Single(await world.Operations.GetByEntityAsync(assetId));
            Assert.Equal(MediaOperationStatus.RetryWaiting, waiting.Status);
            WorkerPin.AssertRetryIn(waiting.NextRetryAt, TimeSpan.FromMinutes(30));
            WorkerPin.SkipRetryWait(world.Database, waiting.Id);
        }

        Assert.Equal(TimeSpan.Zero, await worker.RunOnceAsync(CancellationToken.None));

        var last = Assert.Single(await world.Operations.GetByEntityAsync(assetId));
        Assert.Equal(MediaOperationStatus.FailedTerminal, last.Status);
        Assert.Empty(operations.Renewals);
    }

    [Fact]
    public async Task TheLoop_StopsWhenTheEngineStops()
    {
        var worker = Worker();

        await worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => _operations.LeaseCount >= 1, TimeSpan.FromSeconds(10)));
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(1, _operations.LeaseCount);
    }

    internal sealed class Transcodes : ITranscodeActivitySignal
    {
        public bool IsBusy { get; init; }
    }

    /// <summary>FFmpeg is there, but every call to it fails.</summary>
    internal sealed class BrokenFfmpeg : IFFmpegService
    {
        public string? FfmpegPath => "ffmpeg";
        public string? FfprobePath => "ffprobe";
        public bool IsAvailable => true;
        public HardwareCapabilities HardwareCapabilities { get; } = new();
        public Task<MediaProbeResult?> ProbeAsync(string filePath, CancellationToken ct = default) =>
            throw new InvalidOperationException("FFmpeg crashed.");
        public Task<(int ExitCode, string Output, string Error)> RunAsync(string arguments, CancellationToken ct = default) =>
            Task.FromResult((1, string.Empty, "boom"));
    }
}

/// <summary>The scrub-preview worker's wait after an unexpected error. Its own class so the long wait runs beside the other tests.</summary>
public sealed class ScrubPreviewWorkerErrorWaitPinTests : IDisposable
{
    private readonly ScrubPreviewWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task AfterAnUnexpectedError_TheWorkerLooksAgainAfterThirtySeconds()
    {
        var operations = new RecordingOperationRepository(_world.Operations);
        operations.FailNextLeases(1);
        var worker = new ScrubPreviewOperationWorker(
            operations, new WorkSignal(), _world.Generator, new ScrubPreviewWorkerPinTests.Transcodes(), _world.Configuration, NullLogger<ScrubPreviewOperationWorker>.Instance);

        await worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => operations.LeaseCount >= 2, TimeSpan.FromSeconds(50)));
        await worker.StopAsync(CancellationToken.None);

        var leases = operations.LeaseSnapshot();
        Assert.InRange(leases[1].At - leases[0].At, TimeSpan.FromSeconds(29.5), TimeSpan.FromSeconds(40));
    }
}

/// <summary>The scrub-preview worker's wait when the list is empty. Its own class so the long wait runs beside the other tests.</summary>
public sealed class ScrubPreviewWorkerIdleWaitPinTests : IDisposable
{
    private readonly WorkSignal _signals = new();
    private readonly ScrubPreviewWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task WhenTheListIsEmpty_TheLoopWaitsForWork_InsteadOfLookingAgainAfterFifteenSeconds()
    {
        var operations = new RecordingOperationRepository(_world.Operations);
        var worker = new ScrubPreviewOperationWorker(
            operations, _signals, _world.Generator, new ScrubPreviewWorkerPinTests.Transcodes(), _world.Configuration, NullLogger<ScrubPreviewOperationWorker>.Instance);

        await worker.StartAsync(CancellationToken.None);
        await WorkerPin.AssertWaitsForWorkAsync(operations, _signals, MediaOperationType.PlaybackScrubPreviews, looks: 1);
        await worker.StopAsync(CancellationToken.None);
    }
}

/// <summary>Pins how the bookmark-frame worker uses the shared task list (health pass WP17: written before the move to the shared base).</summary>
public sealed class BookmarkFrameWorkerPinTests : IDisposable
{
    private readonly ScrubPreviewWorld _world = new();

    public void Dispose() => _world.Dispose();

    private static BookmarkFrameOperationWorker Worker(ScrubPreviewWorld world, IMediaOperationRepository operations) => new(
        operations, new WorkSignal(), new AudiobookBookmarkRepository(world.Database), world.Assets, new VideoFrameExtractor(world.Ffmpeg),
        new BookmarkFrameCache(world.AssetPaths), NullLogger<BookmarkFrameOperationWorker>.Instance);

    private static Guid WorkOf(ScrubPreviewWorld world, Guid assetId)
    {
        using var connection = world.Database.CreateConnection();
        return connection.ExecuteScalar<Guid>(
            "SELECT e.work_id FROM editions e JOIN media_assets ma ON ma.edition_id = e.id WHERE ma.id = @assetId;", new { assetId });
    }

    private static async Task<Guid> QueueBookmarkAsync(ScrubPreviewWorld world, Guid assetId, double seconds)
    {
        var bookmarks = new AudiobookBookmarkRepository(world.Database);
        var saved = await bookmarks.CreateAsync(
            Profile.SeedProfileId, WorkOf(world, assetId), new CreateAudiobookBookmarkRequestDto { AssetId = assetId, PositionSeconds = seconds, DurationSeconds = 600 });
        var frames = new BookmarkFrameService(
            world.Operations, world.Assets, new MediaTypeExtensionCatalog(), bookmarks, new VaultLibraryRepository(world.Database),
            new BookmarkFrameCache(world.AssetPaths), NullLogger<BookmarkFrameService>.Instance);
        await frames.TryEnqueueAsync(saved, CancellationToken.None);
        return saved.Id;
    }

    [Fact]
    public async Task AnEmptyList_IsClaimedOneAtATimeForTenMinutes_AndTheWorkerWaitsForTheNextBookmark()
    {
        var operations = new RecordingOperationRepository(_world.Operations);

        var wait = await Worker(_world, operations).RunOnceAsync(CancellationToken.None);

        Assert.Equal(MediaOperationWorker.UntilWork, wait);
        var lease = Assert.Single(operations.LeaseSnapshot());
        Assert.Equal(WorkerPin.Owner("bookmark-frames"), lease.Owner);
        Assert.Equal([MediaOperationType.PlaybackBookmarkFrame], lease.Types);
        Assert.Equal(1, lease.BatchSize);
        Assert.Equal(TimeSpan.FromMinutes(10), lease.Duration);
    }

    [Fact]
    public async Task ATaskWithoutABookmark_IsFinishedForGood_AtOnce_WithoutRenewingAnyClaim()
    {
        var operations = new RecordingOperationRepository(_world.Operations);
        var queued = await WorkerPin.QueueAsync(operations, MediaOperationType.PlaybackBookmarkFrame, null);

        var wait = await Worker(_world, operations).RunOnceAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.Zero, wait);
        var after = await WorkerPin.ReloadAsync(operations, queued.Id);
        Assert.Equal(MediaOperationStatus.FailedTerminal, after.Status);
        Assert.Equal("The queued operation has no bookmark target.", after.LastError);
        Assert.Empty(operations.Renewals);
    }

    [Fact]
    public async Task ABookmarkThatWasRemoved_IsRecordedAsNoResult_AndTheWorkerLooksAgainAtOnce()
    {
        var operations = new RecordingOperationRepository(_world.Operations);
        var queued = await WorkerPin.QueueAsync(operations, MediaOperationType.PlaybackBookmarkFrame, Guid.NewGuid());

        var wait = await Worker(_world, operations).RunOnceAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.Zero, wait);
        var after = await WorkerPin.ReloadAsync(operations, queued.Id);
        Assert.Equal(MediaOperationStatus.NoResult, after.Status);
        Assert.Equal("bookmark_missing", after.MissingReason);
    }

    [Fact]
    public async Task AVideoThatIsNotThere_IsLookedForAgainInSixHours_AndTheWorkerLooksAgainAtOnce()
    {
        var operations = new RecordingOperationRepository(_world.Operations);
        var assetId = await _world.AddVideoAsync("offline.mp4", seconds: 5, makeFile: false);
        var bookmarkId = await QueueBookmarkAsync(_world, assetId, 7);

        var wait = await Worker(_world, operations).RunOnceAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.Zero, wait);
        var after = Assert.Single(await _world.Operations.GetByEntityAsync(bookmarkId));
        Assert.Equal(MediaOperationStatus.RetryWaiting, after.Status);
        WorkerPin.AssertRetryIn(after.NextRetryAt, TimeSpan.FromHours(6));
    }

    [Fact]
    public async Task WithoutFfmpeg_TheTaskWaitsAnHour_AndTheWorkerBacksOffFiveMinutes()
    {
        using var world = new ScrubPreviewWorld(new ScrubPreviewWorld.MissingFfmpeg());
        var operations = new RecordingOperationRepository(world.Operations);
        var assetId = await world.AddVideoAsync("film.mp4", seconds: 12);
        var bookmarkId = await QueueBookmarkAsync(world, assetId, 2);

        var wait = await Worker(world, operations).RunOnceAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.FromMinutes(5), wait);
        var after = Assert.Single(await world.Operations.GetByEntityAsync(bookmarkId));
        Assert.Equal(MediaOperationStatus.RetryWaiting, after.Status);
        WorkerPin.AssertRetryIn(after.NextRetryAt, TimeSpan.FromHours(1));
    }

    [Fact]
    public async Task AFrameThatCouldNotBeTaken_IsTriedAgainInTenMinutes_ThenGivenUpOnAfterTheThirdFailure()
    {
        using var world = new ScrubPreviewWorld(new ScrubPreviewWorkerPinTests.BrokenFfmpeg());
        var operations = new RecordingOperationRepository(world.Operations);
        var assetId = await world.AddVideoAsync("film.mp4", seconds: 12);
        var bookmarkId = await QueueBookmarkAsync(world, assetId, 2);
        var worker = Worker(world, operations);

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            Assert.Equal(TimeSpan.Zero, await worker.RunOnceAsync(CancellationToken.None));
            var waiting = Assert.Single(await world.Operations.GetByEntityAsync(bookmarkId));
            Assert.Equal(MediaOperationStatus.RetryWaiting, waiting.Status);
            WorkerPin.AssertRetryIn(waiting.NextRetryAt, TimeSpan.FromMinutes(10));
            WorkerPin.SkipRetryWait(world.Database, waiting.Id);
        }

        Assert.Equal(TimeSpan.Zero, await worker.RunOnceAsync(CancellationToken.None));

        Assert.Equal(MediaOperationStatus.FailedTerminal, Assert.Single(await world.Operations.GetByEntityAsync(bookmarkId)).Status);
        Assert.Empty(operations.Renewals);
    }
}

/// <summary>The bookmark-frame worker's wait after an unexpected error. Its own class so the long wait runs beside the other tests.</summary>
public sealed class BookmarkFrameWorkerErrorWaitPinTests : IDisposable
{
    private readonly ScrubPreviewWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task AfterAnUnexpectedError_TheWorkerLooksAgainAfterThirtySeconds()
    {
        var operations = new RecordingOperationRepository(_world.Operations);
        operations.FailNextLeases(1);
        var worker = new BookmarkFrameOperationWorker(
            operations, new WorkSignal(), new AudiobookBookmarkRepository(_world.Database), _world.Assets, new VideoFrameExtractor(_world.Ffmpeg),
            new BookmarkFrameCache(_world.AssetPaths), NullLogger<BookmarkFrameOperationWorker>.Instance);

        await worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => operations.LeaseCount >= 2, TimeSpan.FromSeconds(50)));
        await worker.StopAsync(CancellationToken.None);

        var leases = operations.LeaseSnapshot();
        Assert.InRange(leases[1].At - leases[0].At, TimeSpan.FromSeconds(29.5), TimeSpan.FromSeconds(40));
    }
}
