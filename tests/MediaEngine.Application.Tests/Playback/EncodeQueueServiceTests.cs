using Dapper;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests;

/// <summary>An encode that fails or is interrupted leaves no folder behind; a good one keeps its own.</summary>
public sealed class EncodeQueueServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima_encode_queue_{Guid.NewGuid():N}");
    private readonly DatabaseConnection _database;
    private readonly ConfigurationDirectoryLoader _configuration;
    private readonly PlaybackStateRepository _state;
    private readonly Guid _assetId;

    public EncodeQueueServiceTests()
    {
        Directory.CreateDirectory(_root);
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(Path.Combine(_root, "library.db"));
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _configuration = new ConfigurationDirectoryLoader(Path.Combine(_root, "config"));
        _configuration.SaveCore(new CoreConfiguration { LibraryRoot = _root });
        _configuration.SaveTranscoding(new TranscodingSettings { VariantCachePath = "variants", VariantRetentionDays = 30 });
        _state = new PlaybackStateRepository(_database);
        _assetId = SeedAsset();
    }

    [Fact]
    public async Task AFailedEncode_RemovesItsOwnFolder_AndNothingElse()
    {
        var neighbour = Path.Combine(_root, "variants", _assetId.ToString("N"), "mobile", "keep-me");
        Directory.CreateDirectory(neighbour);
        var ffmpeg = new FakeFfmpeg((output, _) =>
        {
            File.WriteAllText(output, "half written");
            return (1, "", "boom");
        });
        await _state.QueueEncodeJobAsync(_assetId, "mobile", "source-hash", null);

        await CreateService(ffmpeg).ProcessNextJobAsync(default);

        var job = Assert.Single(await _state.ListEncodeJobsAsync());
        Assert.Equal(EncodeJobStatuses.Failed, job.Status);
        Assert.NotNull(ffmpeg.LastOutput);
        Assert.False(Directory.Exists(Path.GetDirectoryName(ffmpeg.LastOutput)));
        Assert.True(Directory.Exists(neighbour));
        Assert.True(Directory.Exists(Path.Combine(_root, "variants")));
    }

    [Fact]
    public async Task AnInterruptedEncode_RemovesItsOwnFolder_AndTheInterruptionStillPropagates()
    {
        var ffmpeg = new FakeFfmpeg((output, _) =>
        {
            File.WriteAllText(output, "half written");
            throw new OperationCanceledException();
        });
        await _state.QueueEncodeJobAsync(_assetId, "mobile", "source-hash", null);

        await Assert.ThrowsAsync<OperationCanceledException>(() => CreateService(ffmpeg).ProcessNextJobAsync(default));

        Assert.False(Directory.Exists(Path.GetDirectoryName(ffmpeg.LastOutput)));
    }

    [Fact]
    public async Task ASuccessfulEncode_KeepsItsFolder_AndStampsTheVariantExpiry()
    {
        var ffmpeg = new FakeFfmpeg((output, _) =>
        {
            File.WriteAllText(output, "media");
            return (0, "", "");
        });
        await _state.QueueEncodeJobAsync(_assetId, "mobile", "source-hash", null);

        await CreateService(ffmpeg).ProcessNextJobAsync(default);

        Assert.True(File.Exists(ffmpeg.LastOutput));
        using var connection = _database.CreateConnection();
        Assert.NotNull(connection.ExecuteScalar<string?>("SELECT expires_at FROM offline_variants;"));
    }

    [Fact]
    public async Task AConversionClaimedBeforeARestart_IsOfferedAgainByTheNextEngine_AndItsPartialOutputIsRemoved()
    {
        await _state.QueueEncodeJobAsync(_assetId, "mobile", "source-hash", null);
        var abandoned = Assert.IsType<LeasedEncodeJob>(await _state.LeaseNextEncodeJobAsync());
        var staleFolder = Path.Combine(_root, "variants", _assetId.ToString("N"), "mobile", abandoned.Id.ToString("N"));
        Directory.CreateDirectory(staleFolder);
        File.WriteAllText(Path.Combine(staleFolder, "source.mobile.mp4"), "half written by the engine that died");
        var leftover = Path.Combine(staleFolder, "segment0.ts");
        File.WriteAllText(leftover, "stale segment");

        // The restart: a new service instance (a new process) finds the job still marked running.
        var ffmpeg = new FakeFfmpeg((output, _) =>
        {
            Assert.False(File.Exists(leftover));
            File.WriteAllText(output, "media");
            return (0, "", "");
        });
        await CreateService(ffmpeg).ProcessNextJobAsync(default);

        Assert.NotNull(ffmpeg.LastOutput);
        var job = Assert.Single(await _state.ListEncodeJobsAsync());
        Assert.Equal(EncodeJobStatuses.Complete, job.Status);
        Assert.False(File.Exists(leftover));
    }

    [Fact]
    public async Task AConversionAbandonedTooOften_IsFailedAtRestart_AndItsPartialOutputIsRemoved()
    {
        await _state.QueueEncodeJobAsync(_assetId, "mobile", "source-hash", null);
        var abandoned = Assert.IsType<LeasedEncodeJob>(await _state.LeaseNextEncodeJobAsync());
        using (var connection = _database.CreateConnection())
        {
            connection.Execute("UPDATE encode_jobs SET retry_count = @tries WHERE id = @id;", new { tries = EncodeJobLease.MaxAttempts - 1, id = abandoned.Id });
        }

        var staleFolder = Path.Combine(_root, "variants", _assetId.ToString("N"), "mobile", abandoned.Id.ToString("N"));
        Directory.CreateDirectory(staleFolder);
        File.WriteAllText(Path.Combine(staleFolder, "partial.mp4"), "half written");
        var ffmpeg = new FakeFfmpeg((_, _) => (0, "", ""));

        await CreateService(ffmpeg).ProcessNextJobAsync(default);

        Assert.Null(ffmpeg.LastOutput);
        Assert.Equal(EncodeJobStatuses.Failed, Assert.Single(await _state.ListEncodeJobsAsync()).Status);
        Assert.False(Directory.Exists(staleFolder));
    }

    [Fact]
    public async Task AConversionBeingWorkedOn_KeepsRenewingItsClaim_SoItIsNeitherPutBackNorOfferedTwice()
    {
        await _state.QueueEncodeJobAsync(_assetId, "mobile", "source-hash", null);
        EncodeQueueService? service = null;
        var claimRenewed = false;
        IReadOnlyList<RecoveredEncodeJob>? recoveredWhileRunning = null;
        LeasedEncodeJob? offeredWhileRunning = null;
        var ffmpeg = new FakeFfmpeg((output, _) =>
        {
            // No clock is trusted: wait (up to 10 s) until the claim's expiry has moved later, which only a renewal can do.
            var first = ReadLeaseExpiry();
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline && !(claimRenewed = ReadLeaseExpiry() > first))
            {
                Thread.Sleep(10);
            }

            recoveredWhileRunning = _state.RecoverAbandonedEncodeJobsAsync(service!.LeaseOwner).GetAwaiter().GetResult();
            offeredWhileRunning = _state.LeaseNextEncodeJobAsync("another-worker").GetAwaiter().GetResult();
            File.WriteAllText(output, "media");
            return (0, "", "");
        });
        service = new EncodeQueueService(_state, new MediaAssetRepository(_database), ffmpeg, _configuration, NullLogger<EncodeQueueService>.Instance, new NoLanguages())
        {
            LeaseDuration = TimeSpan.FromMinutes(5),
            LeaseRenewInterval = TimeSpan.FromMilliseconds(20),
        };

        await service.ProcessNextJobAsync(default);

        Assert.True(claimRenewed);
        Assert.Empty(recoveredWhileRunning!);
        Assert.Null(offeredWhileRunning);
        Assert.Equal(EncodeJobStatuses.Complete, Assert.Single(await _state.ListEncodeJobsAsync()).Status);
    }

    [Fact]
    public async Task AConversionHandedToAnotherWorkerWhileItRuns_IsStopped_AndTheNewOwnersJobIsLeftAlone()
    {
        await _state.QueueEncodeJobAsync(_assetId, "mobile", "source-hash", null);
        var ffmpeg = new BlockingFfmpeg();
        var service = new EncodeQueueService(_state, new MediaAssetRepository(_database), ffmpeg, _configuration, NullLogger<EncodeQueueService>.Instance, new NoLanguages())
        {
            LeaseRenewInterval = TimeSpan.FromMilliseconds(20),
        };

        var running = service.ProcessNextJobAsync(default);
        await ffmpeg.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // Another Engine takes the job over (it recovers and claims it) while this one is still converting.
        Assert.Single(await _state.RecoverAbandonedEncodeJobsAsync("another-engine"));
        var takenOver = Assert.IsType<LeasedEncodeJob>(await _state.LeaseNextEncodeJobAsync("another-engine"));

        await running.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(ffmpeg.WasCancelled);
        var job = Assert.Single(await _state.ListEncodeJobsAsync());
        Assert.Equal(takenOver.Id, job.Id);
        Assert.Equal(EncodeJobStatuses.Running, job.Status);
        using var connection = _database.CreateConnection();
        Assert.Equal("another-engine", connection.ExecuteScalar<string>("SELECT lease_owner FROM encode_jobs;"));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM offline_variants;"));
    }

    private DateTimeOffset ReadLeaseExpiry()
    {
        using var connection = _database.CreateConnection();
        return DateTimeOffset.Parse(connection.ExecuteScalar<string>("SELECT lease_expires_at FROM encode_jobs;")!);
    }

    private EncodeQueueService CreateService(FakeFfmpeg ffmpeg) =>
        new(_state, new MediaAssetRepository(_database), ffmpeg, _configuration, NullLogger<EncodeQueueService>.Instance, new NoLanguages());

    private Guid SeedAsset()
    {
        var workId = Guid.NewGuid();
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var source = Path.Combine(_root, "source.mp4");
        File.WriteAllText(source, "source");
        using var connection = _database.CreateConnection();
        connection.Execute("INSERT INTO works (id, media_type) VALUES (@workId, 'Movies');", new { workId });
        connection.Execute("INSERT INTO editions (id, work_id) VALUES (@editionId, @workId);", new { editionId, workId });
        connection.Execute("""
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, status)
            VALUES (@assetId, @editionId, 'source-hash', @source, 'Normal');
            """, new { assetId, editionId, source });
        return assetId;
    }

    public void Dispose()
    {
        _configuration.Dispose();
        _database.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { /* the temp folder is disposable */ }
    }

    /// <summary>A stand-in for ffmpeg that runs until it is cancelled.</summary>
    private sealed class BlockingFfmpeg : IFFmpegService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool WasCancelled { get; private set; }
        public string? FfmpegPath => "ffmpeg";
        public string? FfprobePath => "ffprobe";
        public bool IsAvailable => true;
        public HardwareCapabilities HardwareCapabilities { get; } = new();
        public Task<MediaProbeResult?> ProbeAsync(string filePath, CancellationToken ct = default) =>
            Task.FromResult<MediaProbeResult?>(null);

        public async Task<(int ExitCode, string Output, string Error)> RunAsync(string arguments, CancellationToken ct = default)
        {
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                WasCancelled = true;
                throw;
            }

            return (0, "", "");
        }
    }

    /// <summary>No language is known for any film, so every copy keeps its first ordinary audio track.</summary>
    private sealed class NoLanguages : IEncodeLanguageSource
    {
        public Task<EncodeLanguages> ForAsync(Guid assetId, Guid? ownerProfileId, CancellationToken ct = default) =>
            Task.FromResult(new EncodeLanguages(null, null));
    }

    /// <summary>A stand-in for ffmpeg: it is handed the output path (the last quoted argument) and decides what happens.</summary>
    private sealed class FakeFfmpeg(Func<string, string, (int ExitCode, string Output, string Error)> run) : IFFmpegService
    {
        public string? LastOutput { get; private set; }
        public string? FfmpegPath => "ffmpeg";
        public string? FfprobePath => "ffprobe";
        public bool IsAvailable => true;
        public HardwareCapabilities HardwareCapabilities { get; } = new();
        public Task<MediaProbeResult?> ProbeAsync(string filePath, CancellationToken ct = default) =>
            Task.FromResult<MediaProbeResult?>(null);

        public Task<(int ExitCode, string Output, string Error)> RunAsync(string arguments, CancellationToken ct = default)
        {
            var end = arguments.LastIndexOf('"');
            var start = arguments.LastIndexOf('"', end - 1);
            LastOutput = arguments[(start + 1)..end];
            return Task.FromResult(run(LastOutput, arguments));
        }
    }
}
