using System.Diagnostics;
using Dapper;
using MediaEngine.Application.LocalAssets;
using Xunit.Abstractions;
using static MediaEngine.Application.LocalAssets.ViewLibraryService;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Use an isolated test host per size, layout and mode so peak RSS belongs to one experiment.
/// The grouping comparison synthesizes names only. The catalogue run creates actual temporary files.
/// </summary>
[Trait("Category", "Measurement")]
public sealed class ViewScanMeasurementTests(ITestOutputHelper output)
{
    private sealed class ScanMeasurementAttribute : FactAttribute
    {
        public ScanMeasurementAttribute()
        {
            if (Environment.GetEnvironmentVariable("TUVIMA_MEASURE_VIEW_SCAN") != "1")
            {
                Skip = "Set TUVIMA_MEASURE_VIEW_SCAN=1 to measure the View scanner.";
            }
        }
    }

    [ScanMeasurement]
    public async Task MeasureScan()
    {
        var mode = Environment.GetEnvironmentVariable("TUVIMA_SCAN_MODE") ?? "stream";
        var count = int.Parse(Environment.GetEnvironmentVariable("TUVIMA_SCAN_COUNT") ?? "100000");
        Assert.InRange(count, 100, 1000000);
        Assert.Contains(mode, new[] { "baseline", "stream", "catalogue" });
        var deep = Environment.GetEnvironmentVariable("TUVIMA_SCAN_LAYOUT") == "deep";
        var mount = Environment.GetEnvironmentVariable("TUVIMA_SCAN_MOUNT");
        if (mount is not null)
        {
            Assert.True(Path.IsPathFullyQualified(mount) && Directory.Exists(mount));
        }
        using var fixture = new ViewLibraryServiceTests.ViewFixture(personalRootParent: mount);
        var root = fixture.PersonalRoot;
        var folders = new Dictionary<string, int>();
        var depth = deep ? 32 : 1;
        var directory = root;
        for (var i = 0; i < depth; i++)
        {
            folders.Add(directory, i);
            if (i + 1 < depth)
            {
                directory = Directory.CreateDirectory(Path.Combine(directory, "d")).FullName;
            }
        }

        IEnumerable<(string Path, FileAttributes Attributes)> Entries(string path)
        {
            var level = folders[path];
            if (level + 1 < depth)
            {
                yield return (Path.Combine(path, "d"), FileAttributes.Directory);
            }
            for (var index = level; index < count; index += depth)
            {
                yield return (Path.Combine(path, $"IMG_{count - index:D8}.jpg"), FileAttributes.Normal);
            }
        }

        if (mode == "catalogue")
        {
            await CatalogueAsync(fixture, count, folders.Keys.SelectMany(Entries)
                .Where(entry => entry.Attributes == FileAttributes.Normal).Select(entry => entry.Path));
            return;
        }

        for (var run = 0; run < 4; run++)
        {
            var timer = Stopwatch.StartNew();
            var first = -1L;
            var observed = 0;
            IEnumerable<AssetGroup> groups;
            if (mode == "baseline")
            {
                var paths = folders.Keys.SelectMany(Entries)
                    .Where(entry => entry.Attributes == FileAttributes.Normal).Select(entry => entry.Path).ToArray();
                groups = BuildGroups(paths.Where(path => !ViewStorageService.IsInsideStagingFolder(path))
                    .Select(TryCreateCandidate).OfType<FileCandidate>().ToList());
            }
            else
            {
                groups = new ViewScanWalk(true, error => throw error, enumerate: Entries).Read(root, default);
            }
            foreach (var group in groups)
            {
                if (observed == 0)
                {
                    first = timer.ElapsedMilliseconds;
                }
                observed += group.Files.Count;
            }
            Assert.Equal(count, observed);
            Report(mode, run, count, timer, first);
        }
    }

    private async Task CatalogueAsync(ViewLibraryServiceTests.ViewFixture fixture, int count, IEnumerable<string> paths)
    {
        var jpeg = ViewWriteHarness.Jpeg(123);
        // A four-byte JPEG comment keeps every image valid and every hash distinct.
        byte[] photo = [0xff, 0xd8, 0xff, 0xfe, 0, 6, 0, 0, 0, 0, .. jpeg.AsSpan(2)];
        void Seed(bool changed)
        {
            var index = 0;
            foreach (var path in paths)
            {
                if (!changed || index % 100 == 0)
                {
                    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(photo.AsSpan(6), changed ? index + count : index);
                    File.WriteAllBytes(path, photo);
                }
                index++;
            }
        }

        Seed(false);
        for (var run = 0; run < 5; run++)
        {
            if (run == 4)
            {
                Seed(true);
            }
            var start = DateTimeOffset.UtcNow;
            var timer = Stopwatch.StartNew();
            var result = await fixture.Service.ScanAsync(fixture.PersonalLibraryId);
            timer.Stop();
            Assert.Equal(count, result!.FilesSeen);
            Assert.Equal(0, result.Errors);
            Assert.Equal(run == 0 ? count : 0, result.ItemsAdded);
            using var db = fixture.Database.CreateConnection();
            var writes = db.ExecuteScalar<int>("SELECT COUNT(*) FROM local_file_sources WHERE indexed_at >= @start;", new { start });
            var first = db.ExecuteScalar<string?>("SELECT MIN(indexed_at) FROM local_file_sources WHERE indexed_at >= @start;", new { start });
            Report("catalogue", run, count, timer, first is null ? -1 : (long)(DateTimeOffset.Parse(first) - start).TotalMilliseconds, writes, (long)count * photo.Length);
        }

        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(25));
        var cancelled = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Service.ScanAsync(fixture.PersonalLibraryId, stop.Token));
        output.WriteLine($"cancellation elapsed_ms={cancelled.ElapsedMilliseconds}");
        Assert.Equal(count, fixture.ItemCount());
    }

    private void Report(string mode, int run, int count, Stopwatch timer, long first, int? writes = null, long hashedBytes = 0)
    {
        timer.Stop();
        using var process = Process.GetCurrentProcess();
        output.WriteLine($"mode={mode} run={run} count={count} elapsed_ms={timer.ElapsedMilliseconds} first_ms={first} " +
            $"peak_rss_bytes={process.PeakWorkingSet64} observation_writes={writes} hashed_bytes={hashedBytes}");
    }
}
