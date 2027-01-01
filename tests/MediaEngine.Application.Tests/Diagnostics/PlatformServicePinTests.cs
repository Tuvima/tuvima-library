using System.IO.Compression;
using System.Text.Json;
using MediaEngine.Application.Backups;
using MediaEngine.Application.Diagnostics;
using MediaEngine.Application.Enrichment;
using MediaEngine.Application.Setup;
using MediaEngine.Storage.Backup;

namespace MediaEngine.Application.Tests;

/// <summary>
/// Health pass WP28 part A, first test first (D8): small loose service helpers that had no test that names them,
/// pinned on the code before it moves into the Application module.
/// </summary>
public sealed class PlatformServicePinTests
{
    [Fact]
    public void AiFeatureFingerprint_IgnoresBlankValuesAndTrimsTheRest()
    {
        var a = AiFeatureFingerprint.Compute("one", "  two ", null, " ");
        var b = AiFeatureFingerprint.Compute("one", "two");

        Assert.Equal(b, a);
        Assert.Equal(64, a.Length);
    }

    [Fact]
    public void AiFeatureFingerprint_KeepsSegmentBoundaries()
    {
        var split = AiFeatureFingerprint.Compute(new[] { "a" }, new[] { "b" });
        var joined = AiFeatureFingerprint.Compute(new[] { "a", "b" });

        Assert.NotEqual(joined, split);
    }

    [Fact]
    public void AiFeatureFingerprint_IsStableForTheSameInput()
    {
        Assert.Equal(
            AiFeatureFingerprint.Compute(new[] { "a", "b" }, new[] { "c" }),
            AiFeatureFingerprint.Compute(new[] { "a", "b" }, new[] { "c" }));
    }

    [Fact]
    public void EnvironmentContainerProbe_AnswersLikeTheContainerEnvironment()
    {
        Assert.Equal(ContainerEnvironment.IsContainer(), new EnvironmentContainerProbe().IsContainer());
    }

    [Fact]
    public void ZipArchiveJson_ParsesAnEntryAsJson()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("a.json");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("{\"name\":\"x\"}");
        }

        buffer.Position = 0;
        using var read = new ZipArchive(buffer, ZipArchiveMode.Read);
        using var doc = ZipArchiveJson.Parse(read.GetEntry("a.json")!);

        Assert.Equal("x", doc.RootElement.GetProperty("name").GetString());
    }

    [Fact]
    public void BackupManifestWriter_WritesTheContentsCountsAndTheKeyFlag()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var contents = new BackupExportContents(new BackupScope(null), 2, 5, 6, 7, 8, 9, 10, 0, 3);
            BackupManifestWriter.Write(zip.CreateEntry("manifest.json"), contents, includesKeys: true);
        }

        buffer.Position = 0;
        using var read = new ZipArchive(buffer, ZipArchiveMode.Read);
        using var doc = ZipArchiveJson.Parse(read.GetEntry("manifest.json")!);
        var root = doc.RootElement;

        Assert.Equal("3.0", root.GetProperty("schema_version").GetString());
        Assert.Equal(BackupArchiveFormat.ContentsKind, root.GetProperty("kind").GetString());
        Assert.Equal(BackupManifestWriter.DatabaseEpoch, root.GetProperty("database_epoch").GetString());
        Assert.True(root.GetProperty("includes_keys").GetBoolean());
        Assert.False(root.GetProperty("includes_secrets").GetBoolean());
        Assert.Equal(5, root.GetProperty("configuration_rows").GetInt32());
        Assert.Equal(6, root.GetProperty("personal_rows").GetInt32());
        Assert.Equal(3, root.GetProperty("correction_rows").GetInt32());
        Assert.Equal(7, root.GetProperty("choice_rows").GetInt32());
        Assert.Equal(8, root.GetProperty("titles").GetInt32());
        Assert.Equal(9, root.GetProperty("titles_recognised_by_file_only").GetInt32());
        Assert.Equal(10, root.GetProperty("profiles").GetInt32());
    }

    [Fact]
    public async Task StatusPollYieldsWhileOpenButDoesNotRestartTheNarrationQuietPeriod()
    {
        var tracker = new InteractiveRequestTracker();
        var quiet = TimeSpan.FromMilliseconds(100);
        using (tracker.Begin(statusPoll: true))
        {
            await Task.Delay(quiet + TimeSpan.FromMilliseconds(25));
            Assert.True(tracker.HasForegroundPressure(quiet));
        }

        Assert.False(tracker.HasForegroundPressure(quiet));
        Assert.True(tracker.HasPressure(TimeSpan.FromSeconds(10)));
        tracker.Begin().Dispose();
        Assert.True(tracker.HasForegroundPressure(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void InteractiveRequestTracker_ReportsPressureWhileARequestIsOpenAndAfterItEnds()
    {
        var tracker = new InteractiveRequestTracker();
        var started = 0;
        tracker.RequestStarted += () => started++;

        using (tracker.Begin())
        {
            Assert.Equal(1, tracker.ActiveRequests);
            Assert.True(tracker.HasPressure(TimeSpan.Zero));
        }

        Assert.Equal(0, tracker.ActiveRequests);
        Assert.Equal(1, started);
        Assert.True(tracker.HasPressure(TimeSpan.FromMinutes(5)));
        Assert.False(tracker.HasPressure(TimeSpan.Zero));
    }

    [Fact]
    public void InteractiveRequestTracker_DisposingTwiceCountsTheRequestOnce()
    {
        var tracker = new InteractiveRequestTracker();
        var first = tracker.Begin();
        var second = tracker.Begin();

        first.Dispose();
        first.Dispose();

        Assert.Equal(1, tracker.ActiveRequests);
        second.Dispose();
        Assert.Equal(0, tracker.ActiveRequests);
    }
}
