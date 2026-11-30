using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Ingestion.Services;
using MediaEngine.Ingestion.Tests.Helpers;
using MediaEngine.Storage;
using MediaEngine.Storage.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Ingestion.Tests;

/// <summary>
/// Spec "Safe intake and recovery" D6: the start-up scan, live folder events, the polling sweep and Scan now all ask
/// <see cref="IntakeDecider"/>, so these cases (real files, real data store) hold for each of them.
/// </summary>
public sealed class IntakeDecisionTests : IDisposable
{
    private readonly ImportFolderHarness _h = new();
    private readonly MediaOperationRepository _operations;
    private readonly FileHashCacheRepository _cache;
    private readonly IntakeDecider _decider;

    public IntakeDecisionTests()
    {
        _operations = new MediaOperationRepository(_h.Db.Connection, new WorkSignal());
        _cache = new FileHashCacheRepository(_h.Db.Connection);
        _decider = new IntakeDecider(_operations, _h.Assets, _cache, NullLogger.Instance);
    }

    public void Dispose() => _h.Dispose();

    private string WriteFile(string content = "version one")
    {
        var path = Path.Combine(_h.MoviesDir, "Dune.mkv");
        Directory.CreateDirectory(_h.MoviesDir);
        File.WriteAllText(path, content);
        return path;
    }

    private async Task<MediaOperation> FinishedJobForAsync(string path)
    {
        var operation = await _operations.EnsureAsync(new MediaOperation
        {
            OperationType = MediaOperationType.IngestionFile,
            OperationKind = MediaOperationKind.Ingestion,
            SourcePath = Path.GetFullPath(path),
            Status = MediaOperationStatus.Queued,
            Stage = MediaOperationStage.Queued,
            QueueName = "ingestion",
            IdempotencyKey = IntakeDecider.BuildKey(path),
        });
        await _operations.MarkSucceededAsync(operation.Id, "done");
        return operation;
    }

    [Fact]
    public async Task AFileNeverSeen_IsTaken()
    {
        var path = WriteFile();

        Assert.Equal(IntakeAction.Take, (await _decider.DecideAsync(path)).Action);
    }

    [Fact]
    public async Task AnUntouchedFileWhoseJobFinished_GetsNoRefresh()
    {
        var path = WriteFile();
        await FinishedJobForAsync(path);

        Assert.Equal(IntakeAction.Skip, (await _decider.DecideAsync(path)).Action);
    }

    [Fact]
    public async Task AFileChangedAfterItsJobFinished_IsReadAgainOnce()
    {
        var path = WriteFile();
        await FinishedJobForAsync(path);

        // Edited while Library was stopped, or replaced while it ran: a different size and changed-time.
        File.WriteAllText(path, "a different, longer version of the file");
        Assert.Equal(IntakeAction.Take, (await _decider.DecideAsync(path)).Action);

        // Once that read has finished, the new version is done too.
        await FinishedJobForAsync(path);
        Assert.Equal(IntakeAction.Skip, (await _decider.DecideAsync(path)).Action);
    }

    [Fact]
    public async Task UnfinishedEarlierWork_IsResumedEvenWhenTheFileChanged()
    {
        var path = WriteFile();
        var operation = await _operations.EnsureAsync(new MediaOperation
        {
            OperationType = MediaOperationType.IngestionFile,
            OperationKind = MediaOperationKind.Ingestion,
            SourcePath = Path.GetFullPath(path),
            Status = MediaOperationStatus.Queued,
            Stage = MediaOperationStage.Queued,
            QueueName = "ingestion",
            IdempotencyKey = IntakeDecider.BuildKey(path),
        });
        File.WriteAllText(path, "changed while the job was waiting");

        var decision = await _decider.DecideAsync(path);

        Assert.Equal(IntakeAction.Resume, decision.Action);
        Assert.Equal(operation.Id, decision.Operation!.Id);
    }

    [Fact]
    public async Task LibrarysOwnWriteBack_IsNotAChange()
    {
        var path = WriteFile();
        await FinishedJobForAsync(path);
        var assetId = await _h.RegisterAsync(path, MediaType.Movies, "Dune", "2021");

        // Library writes tags: the file changes, and the write-back records the new fingerprint under the record's new hash.
        File.AppendAllText(path, "|tags:title=Dune");
        var info = new FileInfo(path);
        var after = (await _h.Hasher.ComputeAsync(path)).Hex;
        await _cache.UpsertAsync(Path.GetFullPath(path), info.Length, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero), after);
        using (var connection = _h.Db.Connection.CreateConnection())
        {
            Dapper.SqlMapper.Execute(
                connection, "UPDATE media_assets SET content_hash = @hash WHERE id = @id", new { hash = after, id = assetId });
        }

        Assert.Equal(IntakeAction.Skip, (await _decider.DecideAsync(path)).Action);
    }

    [Fact]
    public void KeysKeepCapitalsWhereTheStorageTellsThemApart_AndOldLowerCaseKeysAreStillKnown()
    {
        var path = WriteFile();

        var exact = IntakeDecider.BuildKey(path);
        var legacy = IntakeDecider.BuildLegacyKey(path);

        Assert.Equal(legacy, legacy.ToLowerInvariant());
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(legacy, exact);
        }
        else
        {
            Assert.Contains("/Movies/Dune.mkv", exact, StringComparison.Ordinal);
        }
    }
}
