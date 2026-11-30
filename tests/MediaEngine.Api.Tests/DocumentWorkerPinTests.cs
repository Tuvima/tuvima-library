using MediaEngine.Api.Services.LocalAssets;
using MediaEngine.Api.Services.LocalAssets.Filing;
using MediaEngine.Api.Services.LocalAssets.Ocr;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins how the document text worker uses the shared task list: its claim, how it keeps the rest of a batch alive, how it finishes each
/// outcome and the retry wait after a failure (health pass WP17: written before the move to the shared base, unchanged by it).
/// </summary>
public sealed class DocumentTextReadWorkerPinTests : IDisposable
{
    private readonly ViewLibraryServiceTests.ViewFixture _fixture = new(contentKind: ViewContentKinds.Documents);
    private readonly RecordingOperationRepository _operations;
    private readonly DocumentTextReadOperationWorker _worker;

    public DocumentTextReadWorkerPinTests()
    {
        _operations = new RecordingOperationRepository(_fixture.Operations);
        _worker = new DocumentTextReadOperationWorker(_operations, _fixture.TextReader, NullLogger<DocumentTextReadOperationWorker>.Instance);
    }

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task AnEmptyList_IsClaimedFourAtATimeForTwoMinutes_AndNothingIsHandled()
    {
        Assert.Equal(0, await _worker.RunBatchAsync(CancellationToken.None));

        var lease = Assert.Single(_operations.LeaseSnapshot());
        Assert.Equal(WorkerPin.Owner("document-text"), lease.Owner);
        Assert.Equal([MediaOperationType.ViewDocumentTextRead], lease.Types);
        Assert.Equal(4, lease.BatchSize);
        Assert.Equal(TimeSpan.FromMinutes(2), lease.Duration);
        Assert.Empty(_operations.Renewals);
    }

    [Fact]
    public async Task ABatch_KeepsEveryTaskNotYetFinishedClaimedForTwoMinutes_AsItWorksThroughThem()
    {
        var queued = new List<MediaOperation>();
        for (var index = 0; index < 3; index++)
        {
            queued.Add(await WorkerPin.QueueAsync(_operations, MediaOperationType.ViewDocumentTextRead, null, MediaOperationKind.ViewDocument));
        }

        Assert.Equal(3, await _worker.RunBatchAsync(CancellationToken.None));

        Assert.Equal([3, 2, 1], _operations.Renewals.Select(renewal => renewal.Ids.Length));
        Assert.All(_operations.Renewals, renewal =>
        {
            Assert.Equal(WorkerPin.Owner("document-text"), renewal.Owner);
            Assert.Equal(TimeSpan.FromMinutes(2), renewal.Duration);
        });
        Assert.Equal(_operations.Renewals[0].Ids[1..], _operations.Renewals[1].Ids);
        Assert.Equal(_operations.Renewals[1].Ids[1..], _operations.Renewals[2].Ids);
        foreach (var operation in queued)
        {
            var after = await WorkerPin.ReloadAsync(_operations, operation.Id);
            Assert.Equal(MediaOperationStatus.FailedTerminal, after.Status);
            Assert.Equal("The queued operation has no document target.", after.LastError);
        }
    }

    [Fact]
    public async Task ADocumentThatIsNoLongerOnDisk_IsFinishedForGood()
    {
        var queued = await WorkerPin.QueueAsync(_operations, MediaOperationType.ViewDocumentTextRead, Guid.NewGuid(), MediaOperationKind.ViewDocument);

        await _worker.RunBatchAsync(CancellationToken.None);

        var after = await WorkerPin.ReloadAsync(_operations, queued.Id);
        Assert.Equal(MediaOperationStatus.FailedTerminal, after.Status);
        Assert.Equal("The document is no longer on disk.", after.LastError);
        Assert.Contains(nameof(IMediaOperationRepository.UpdateStageAsync), _operations.Calls);
    }

    [Fact]
    public async Task ADocumentThatIsRead_IsRecordedAsSucceeded()
    {
        _fixture.WritePersonal("letter.pdf", OcrFixtures.Pdf("A letter about the garden fence"));
        await _fixture.Service.ScanAsync(_fixture.PersonalLibraryId);

        var handled = await _worker.RunBatchAsync(CancellationToken.None);

        Assert.Equal(1, handled);
        var queue = await _fixture.Operations.GetQueueAsync(null, 20);
        Assert.Contains(queue, operation => operation.OperationType == MediaOperationType.ViewDocumentTextRead && operation.Status == MediaOperationStatus.Succeeded);
        Assert.Contains(nameof(IMediaOperationRepository.MarkSucceededAsync), _operations.Calls);
    }

    [Fact]
    public async Task AFailureOnOneDocument_IsRetriedInFiveMinutes_AndTheRestOfTheBatchStillRuns()
    {
        var broken = await WorkerPin.QueueAsync(_operations, MediaOperationType.ViewDocumentTextRead, Guid.Empty, MediaOperationKind.ViewDocument);
        var targetless = await WorkerPin.QueueAsync(_operations, MediaOperationType.ViewDocumentTextRead, null, MediaOperationKind.ViewDocument);

        Assert.Equal(2, await _worker.RunBatchAsync(CancellationToken.None));

        var after = await WorkerPin.ReloadAsync(_operations, broken.Id);
        Assert.Equal(MediaOperationStatus.RetryWaiting, after.Status);
        Assert.Equal(nameof(ArgumentException), after.LastError);
        WorkerPin.AssertRetryIn(after.NextRetryAt, TimeSpan.FromMinutes(5));
        Assert.Equal(MediaOperationStatus.FailedTerminal, (await WorkerPin.ReloadAsync(_operations, targetless.Id)).Status);
    }

    [Fact]
    public async Task WhenTheListIsEmpty_TheLoopLooksAgainAfterTwoSeconds_AndAfterAnErrorAfterFive()
    {
        _operations.FailNextLeases(1);

        await _worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => _operations.LeaseCount >= 3, TimeSpan.FromSeconds(20)));
        await _worker.StopAsync(CancellationToken.None);

        var leases = _operations.LeaseSnapshot();
        Assert.InRange(leases[1].At - leases[0].At, TimeSpan.FromSeconds(4.8), TimeSpan.FromSeconds(8));
        Assert.InRange(leases[2].At - leases[1].At, TimeSpan.FromSeconds(1.8), TimeSpan.FromSeconds(4));
    }
}

/// <summary>Pins how the auto-filing worker uses the shared task list (health pass WP17: written before the move to the shared base).</summary>
public sealed class DocumentApplyRulesWorkerPinTests : IDisposable
{
    private readonly ViewLibraryServiceTests.ViewFixture _fixture = new(contentKind: ViewContentKinds.Documents, withFiling: true);
    private readonly RecordingOperationRepository _operations;
    private readonly DocumentApplyRulesOperationWorker _worker;

    public DocumentApplyRulesWorkerPinTests()
    {
        _operations = new RecordingOperationRepository(_fixture.Operations);
        _worker = new DocumentApplyRulesOperationWorker(
            _operations, new DocumentFilingService(_fixture.FilingRepository!, NullLogger<DocumentFilingService>.Instance),
            NullLogger<DocumentApplyRulesOperationWorker>.Instance);
    }

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task AnEmptyList_IsClaimedEightAtATimeForTwoMinutes_AndNothingIsHandled()
    {
        Assert.Equal(0, await _worker.RunBatchAsync(CancellationToken.None));

        var lease = Assert.Single(_operations.LeaseSnapshot());
        Assert.Equal(WorkerPin.Owner("document-rules"), lease.Owner);
        Assert.Equal([MediaOperationType.ViewDocumentApplyRules], lease.Types);
        Assert.Equal(8, lease.BatchSize);
        Assert.Equal(TimeSpan.FromMinutes(2), lease.Duration);
    }

    [Fact]
    public async Task ABatch_KeepsEveryTaskNotYetFinishedClaimedForTwoMinutes_AsItWorksThroughThem()
    {
        for (var index = 0; index < 3; index++)
        {
            await WorkerPin.QueueAsync(_operations, MediaOperationType.ViewDocumentApplyRules, null, MediaOperationKind.ViewDocument);
        }

        Assert.Equal(3, await _worker.RunBatchAsync(CancellationToken.None));

        Assert.Equal([3, 2, 1], _operations.Renewals.Select(renewal => renewal.Ids.Length));
        Assert.All(_operations.Renewals, renewal =>
        {
            Assert.Equal(WorkerPin.Owner("document-rules"), renewal.Owner);
            Assert.Equal(TimeSpan.FromMinutes(2), renewal.Duration);
        });
    }

    [Fact]
    public async Task ADocumentThatIsGone_IsRecordedAsMissing()
    {
        var queued = await WorkerPin.QueueAsync(_operations, MediaOperationType.ViewDocumentApplyRules, Guid.NewGuid(), MediaOperationKind.ViewDocument);

        await _worker.RunBatchAsync(CancellationToken.None);

        Assert.Equal(MediaOperationStatus.MissingConfirmed, (await WorkerPin.ReloadAsync(_operations, queued.Id)).Status);
        Assert.Contains(nameof(IMediaOperationRepository.UpdateStageAsync), _operations.Calls);
    }

    [Fact]
    public async Task AFailureOnOneDocument_IsRetriedInFiveMinutes_AndTheRestOfTheBatchStillRuns()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tuvima_pin_broken_{Guid.NewGuid():N}.db");
        // A data store whose structure was never built, so every read of it fails.
        using var brokenData = new DatabaseConnection(path);
        var worker = new DocumentApplyRulesOperationWorker(
            _operations, new DocumentFilingService(new DocumentFilingRepository(brokenData), NullLogger<DocumentFilingService>.Instance),
            NullLogger<DocumentApplyRulesOperationWorker>.Instance);
        var broken = await WorkerPin.QueueAsync(_operations, MediaOperationType.ViewDocumentApplyRules, Guid.NewGuid(), MediaOperationKind.ViewDocument);
        var targetless = await WorkerPin.QueueAsync(_operations, MediaOperationType.ViewDocumentApplyRules, null, MediaOperationKind.ViewDocument);

        Assert.Equal(2, await worker.RunBatchAsync(CancellationToken.None));

        var after = await WorkerPin.ReloadAsync(_operations, broken.Id);
        Assert.Equal(MediaOperationStatus.RetryWaiting, after.Status);
        WorkerPin.AssertRetryIn(after.NextRetryAt, TimeSpan.FromMinutes(5));
        Assert.Equal(MediaOperationStatus.FailedTerminal, (await WorkerPin.ReloadAsync(_operations, targetless.Id)).Status);
    }

    [Fact]
    public async Task ADocumentTheRulesWereApplied_IsRecordedAsSucceeded()
    {
        _fixture.WritePersonal("letter.pdf", OcrFixtures.Pdf("A letter about the garden fence"));
        await _fixture.Service.ScanAsync(_fixture.PersonalLibraryId);
        await _fixture.DrainTextQueueAsync();

        var handled = await _worker.RunBatchAsync(CancellationToken.None);

        Assert.True(handled >= 1);
        Assert.Contains(nameof(IMediaOperationRepository.MarkSucceededAsync), _operations.Calls);
    }

    [Fact]
    public async Task WhenTheListIsEmpty_TheLoopLooksAgainAfterTwoSeconds_AndAfterAnErrorAfterFive()
    {
        _operations.FailNextLeases(1);

        await _worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => _operations.LeaseCount >= 3, TimeSpan.FromSeconds(20)));
        await _worker.StopAsync(CancellationToken.None);

        var leases = _operations.LeaseSnapshot();
        Assert.InRange(leases[1].At - leases[0].At, TimeSpan.FromSeconds(4.8), TimeSpan.FromSeconds(8));
        Assert.InRange(leases[2].At - leases[1].At, TimeSpan.FromSeconds(1.8), TimeSpan.FromSeconds(4));
    }
}

/// <summary>Pins how the text recognition worker uses the shared task list (health pass WP17: written before the move to the shared base).</summary>
public sealed class DocumentOcrWorkerPinTests : IDisposable
{
    private static readonly DocumentOcrWorkerTiming Fast = new(
        TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10), TimeSpan.Zero);

    private readonly FakeOcrService _ocr = new();
    private readonly ViewLibraryServiceTests.ViewFixture _fixture;
    private readonly RecordingOperationRepository _operations;

    public DocumentOcrWorkerPinTests()
    {
        _fixture = new ViewLibraryServiceTests.ViewFixture(_ocr, contentKind: ViewContentKinds.Documents);
        _operations = new RecordingOperationRepository(_fixture.Operations);
    }

    public void Dispose() => _fixture.Dispose();

    private DocumentOcrOperationWorker Worker(DocumentOcrWorkerTiming? timing = null) => new(
        _operations,
        new DocumentOcrService(_fixture.Repository, _fixture.Configuration, _ocr, OcrEngineRoom.For(_ocr, _fixture.Configuration), NullLogger<DocumentOcrService>.Instance),
        _fixture.OcrQueue!,
        new ManualPlaybackProbe(),
        _fixture.Configuration,
        NullLogger<DocumentOcrOperationWorker>.Instance,
        timing ?? Fast);

    [Fact]
    public void TheWaitsOfTheLoop_AreFifteenSecondsForPlayback_FiveWhenIdle_ThirtyWhenUnavailable_AndThreeBetweenFilesOnLowEffort()
    {
        var timing = DocumentOcrWorkerTiming.Default;

        Assert.Equal(TimeSpan.FromSeconds(15), timing.PlaybackPollInterval);
        Assert.Equal(TimeSpan.FromSeconds(5), timing.IdleDelay);
        Assert.Equal(TimeSpan.FromSeconds(30), timing.UnavailableDelay);
        Assert.Equal(TimeSpan.FromSeconds(3), timing.LowEffortPause);
    }

    [Fact]
    public async Task AnEmptyList_IsClaimedOneAtATime_WithAClaimLongerThanTheFileTimeLimit_AndTheStepIsIdle()
    {
        var step = await Worker().RunOnceAsync(CancellationToken.None);

        Assert.Equal(DocumentOcrOperationWorker.WorkerStep.Idle, step);
        var lease = Assert.Single(_operations.LeaseSnapshot());
        Assert.Equal(WorkerPin.Owner("document-ocr"), lease.Owner);
        Assert.Equal([MediaOperationType.ViewDocumentOcr], lease.Types);
        Assert.Equal(1, lease.BatchSize);
        Assert.Equal(TimeSpan.FromSeconds(Math.Max(60, _fixture.Configuration.LoadOcr().PerFileTimeoutSeconds) + 120), lease.Duration);
    }

    [Fact]
    public async Task WhenRecognitionIsNotAvailable_NothingIsClaimed_AndTheStepIsUnavailable()
    {
        _ocr.Capability = OcrCapability.Unavailable("Text recognition is not installed.");

        var step = await Worker().RunOnceAsync(CancellationToken.None);

        Assert.Equal(DocumentOcrOperationWorker.WorkerStep.Unavailable, step);
        Assert.Equal(0, _operations.LeaseCount);
    }

    [Fact]
    public async Task ATaskWithoutADocument_IsFinishedForGood_WithoutRenewingAnyClaim()
    {
        var queued = await WorkerPin.QueueAsync(_operations, MediaOperationType.ViewDocumentOcr, null, MediaOperationKind.ViewDocument);

        var step = await Worker().RunOnceAsync(CancellationToken.None);

        Assert.Equal(DocumentOcrOperationWorker.WorkerStep.Worked, step);
        var after = await WorkerPin.ReloadAsync(_operations, queued.Id);
        Assert.Equal(MediaOperationStatus.FailedTerminal, after.Status);
        Assert.Equal("The queued operation has no document target.", after.LastError);
        Assert.Empty(_operations.Renewals);
    }

    [Fact]
    public async Task AFailureOnOneDocument_IsRetriedInTenMinutes()
    {
        var broken = await WorkerPin.QueueAsync(_operations, MediaOperationType.ViewDocumentOcr, Guid.Empty, MediaOperationKind.ViewDocument);

        var step = await Worker().RunOnceAsync(CancellationToken.None);

        Assert.Equal(DocumentOcrOperationWorker.WorkerStep.Worked, step);
        var after = await WorkerPin.ReloadAsync(_operations, broken.Id);
        Assert.Equal(MediaOperationStatus.RetryWaiting, after.Status);
        Assert.Equal(nameof(ArgumentException), after.LastError);
        WorkerPin.AssertRetryIn(after.NextRetryAt, TimeSpan.FromMinutes(10));
        Assert.Empty(_operations.Renewals);
    }

    [Fact]
    public async Task ADocumentThatIsGone_IsRecordedAsMissing()
    {
        var queued = await WorkerPin.QueueAsync(_operations, MediaOperationType.ViewDocumentOcr, Guid.NewGuid(), MediaOperationKind.ViewDocument);

        await Worker().RunOnceAsync(CancellationToken.None);

        var after = await WorkerPin.ReloadAsync(_operations, queued.Id);
        Assert.Contains(after.Status, new[] { MediaOperationStatus.MissingConfirmed, MediaOperationStatus.FailedTerminal });
        Assert.Contains(nameof(IMediaOperationRepository.UpdateStageAsync), _operations.Calls);
    }

    [Fact]
    public async Task AfterAnUnexpectedError_TheLoopLooksAgainAfterFiveSeconds()
    {
        _operations.FailNextLeases(1);
        var worker = Worker(DocumentOcrWorkerTiming.Default with { IdleDelay = TimeSpan.FromSeconds(30) });

        await worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => _operations.LeaseCount >= 2, TimeSpan.FromSeconds(20)));
        await worker.StopAsync(CancellationToken.None);

        var leases = _operations.LeaseSnapshot();
        Assert.InRange(leases[1].At - leases[0].At, TimeSpan.FromSeconds(4.8), TimeSpan.FromSeconds(8));
    }
}
