using System.Security.Cryptography;
using Dapper;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Ingestion.Pipeline;
using MediaEngine.Ingestion.Tests.Helpers;
using MediaEngine.Processors.Models;
using MediaEngine.Providers.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Backup;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Ingestion.Tests;

/// <summary>
/// The kept fixes through the real ingestion engine (spec backup-and-restore D23, WP8): a fix a restore brought in is applied when the
/// file's identity job is created, before the retail match is asked (which still runs), and a file with a different fingerprint is simply identified as usual.
/// </summary>
public sealed class KeptFixIngestionTests : IDisposable
{
    private readonly List<IDisposable> _disposables = [];

    [Fact]
    public async Task ARestoredLockedMatch_IsInPlaceBeforeTheRetailMatchRuns_AndTheRetailMatchStillRuns()
    {
        var h = NewHarness();
        var path = h.WriteImportFile(Path.Combine("Movies", "Dune.2021.mkv"), "the exact file");
        RestoreLockedMatchFor(h, Fingerprint(path), qid: "Q111");

        await Ingest(h, path);

        using var connection = h.Db.Connection.CreateConnection();
        var job = connection.QuerySingle("SELECT state AS State FROM identity_jobs");
        // The retail match still runs: it supplies the cover art and display text that Quick Hydration reads from the retail claims.
        Assert.Equal("Queued", (string)job.State);
        var work = connection.QuerySingle(
            "SELECT w.wikidata_qid AS Qid, w.wikidata_match_locked AS Locked FROM works w JOIN editions e ON e.work_id = w.id JOIN media_assets ma ON ma.edition_id = e.id WHERE ma.content_hash = @hash",
            new { hash = Fingerprint(path) });
        Assert.Equal("Q111", (string)work.Qid);
        Assert.Equal(1L, (long)work.Locked);
    }

    [Fact]
    public async Task AFileWhoseBytesChanged_IsQueuedForTheRetailMatchLikeAnyOtherFile_AndItsOldFixKeepsWaiting()
    {
        var h = NewHarness();
        var path = h.WriteImportFile(Path.Combine("Movies", "Dune.2021.mkv"), "the re-encoded file");
        RestoreLockedMatchFor(h, new string('a', 64), qid: "Q111"); // the fingerprint of the original file

        await Ingest(h, path);

        using var connection = h.Db.Connection.CreateConnection();
        Assert.Equal("Queued", connection.ExecuteScalar<string>("SELECT state FROM identity_jobs"));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM works WHERE wikidata_match_locked = 1"));
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM kept_fixes"));
    }

    // ---------------------------------------------------------------------------------------------------------

    private static string Fingerprint(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    /// <summary>A backup taken from another library that held one locked match, restored onto the harness's empty library.</summary>
    private void RestoreLockedMatchFor(ImportFolderHarness h, string fingerprint, string qid)
    {
        var source = new TestDatabaseFactory();
        _disposables.Add(source);
        var work = GuidSql.ToBlob(Guid.NewGuid());
        var edition = GuidSql.ToBlob(Guid.NewGuid());
        var asset = GuidSql.ToBlob(Guid.NewGuid());
        using (var connection = source.Connection.CreateConnection())
        {
            connection.Execute(
                "INSERT INTO works (id, media_type, wikidata_qid, work_kind, wikidata_match_locked, wikidata_match_source) VALUES (@work, 'Movies', @qid, 'standalone', 1, 'user')",
                new { work, qid });
            connection.Execute("INSERT INTO editions (id, work_id) VALUES (@edition, @work)", new { edition, work });
            connection.Execute(
                "INSERT INTO media_assets (id, edition_id, content_hash, file_path_root) VALUES (@asset, @edition, @fingerprint, '/media/original.mkv')",
                new { asset, edition, fingerprint });
        }

        var export = new PersonalStateBackupRepository(source.Connection).Export(BackupScope.WholeLibrary);
        new BackupRestoreRepository(h.Db.Connection).Import(export, "backup.zip", null, null, DateTimeOffset.UtcNow);
    }

    private static async Task Ingest(ImportFolderHarness h, string path)
    {
        var processors = new TestProcessorLibraryItem();
        processors.SetResultForPath(path, new ProcessorResult
        {
            FilePath = path,
            DetectedType = MediaType.Movies,
            Claims = [new ExtractedClaim { Key = "title", Value = "Dune", Confidence = 0.9 }],
        });
        var applier = new KeptFixApplier(
            new KeptFixRepository(h.Db.Connection),
            new CollectionRepository(h.Db.Connection),
            new SeriesPlacementRepository(h.Db.Connection),
            new MediaAssetCoverageRepository(h.Db.Connection),
            new WorkRepository(h.Db.Connection),
            new ReviewQueueRepository(h.Db.Connection),
            NullLogger<IngestionEngine>.Instance,
            new IdentityJobRepository(h.Db.Connection));

        await ImportFolderPipelineTests.RunEngineAsync(
            h,
            processors,
            async () =>
            {
                using var connection = h.Db.Connection.CreateConnection();
                return await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM identity_jobs;") > 0;
            },
            identityStage: new IdentityJobStageDependencies(new IdentityPipelineSignal(), applier));
    }

    private ImportFolderHarness NewHarness()
    {
        var harness = new ImportFolderHarness();
        _disposables.Add(harness);
        return harness;
    }

    public void Dispose()
    {
        foreach (var disposable in _disposables)
        {
            disposable.Dispose();
        }
    }
}
