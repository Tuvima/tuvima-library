using System.Text.Json;
using Dapper;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>The picture range and sound format facts survive the data store (hdr-and-surround spec WP1: stored facts gain these fields, and a scan fills them).</summary>
public sealed class HdrAndSurroundFactsStorageTests
{
    [Fact]
    public async Task Ingestion_StoresThePictureRangeAndSoundFormatAndReadsThemBack()
    {
        using var db = new DatabaseConnection(Path.Combine(Path.GetTempPath(), $"hdr-facts-{Guid.NewGuid():N}.db"));
        db.InitializeSchema();
        db.RunStartupChecks();
        var asset = new MediaAsset { Id = Guid.NewGuid(), EditionId = Guid.NewGuid(), ContentHash = "hash", FilePathRoot = "film.mkv" };
        using (var connection = db.CreateConnection())
        {
            connection.Execute("""
                INSERT INTO works(id,media_type) VALUES(@work,'Movies');
                INSERT INTO editions(id,work_id) VALUES(@edition,@work);
                INSERT INTO media_assets(id,edition_id,content_hash,file_path_root,status) VALUES(@id,@edition,@hash,@path,'Normal');
                """, new { work = Guid.NewGuid(), edition = asset.EditionId, id = asset.Id, hash = asset.ContentHash, path = asset.FilePathRoot });
        }

        var repository = new PlaybackStateRepository(db);
        var writer = new PlaybackInspectionWriter(new Probe(), repository, new MediaInspectionHoldRepository(db), NullLogger<PlaybackInspectionWriter>.Instance);
        Assert.Equal(PlaybackInspectionOutcome.Inspected, await writer.InspectAsync(asset, default));

        var facts = JsonSerializer.Deserialize<MediaProbeResult>((await repository.GetInspectionMetadataAsync(asset.Id, "hash"))!)!;
        Assert.Equal("Dolby Vision", facts.HdrFormat);
        Assert.Equal(8, facts.DolbyVisionProfile);
        Assert.Equal(1, facts.DolbyVisionBaseCompatibility);
        Assert.Equal("Dolby Atmos", facts.AudioFormat);
        Assert.Equal("7.1.4", facts.AudioChannelLayout);
        Assert.Equal(8, Assert.Single(facts.AudioStreams).Channels);
    }

    [Fact]
    public void FactsStoredBeforeTheseFieldsExisted_ReadWithEmptyValuesUntilTheFileIsScannedAgain()
    {
        var facts = JsonSerializer.Deserialize<MediaProbeResult>("""{"ColorTransfer":"smpte2084","AudioCodec":"truehd","AudioStreams":[{"Index":0,"Codec":"truehd","Language":"en","IsDefault":true}]}""")!;

        Assert.Null(facts.HdrFormat);
        Assert.Null(facts.AudioFormat);
        Assert.Null(Assert.Single(facts.AudioStreams).Channels);
        Assert.Equal("HDR10", MediaFormatDetection.HdrFormatOf(facts));
    }

    private sealed class Probe : IFFmpegService
    {
        public string? FfmpegPath => "fake";
        public string? FfprobePath => "fake";
        public bool IsAvailable => true;
        public HardwareCapabilities HardwareCapabilities => new();
        public Task<MediaProbeResult?> ProbeAsync(string path, CancellationToken ct = default) =>
            Task.FromResult<MediaProbeResult?>(new()
            {
                Duration = TimeSpan.FromSeconds(120),
                FileSizeBytes = 2000,
                HdrFormat = "Dolby Vision",
                DolbyVisionProfile = 8,
                DolbyVisionBaseCompatibility = 1,
                AudioFormat = "Dolby Atmos",
                AudioChannelLayout = "7.1.4",
                AudioStreams = [new(0, "truehd", "en", true, 8)],
            });
        public Task<(int ExitCode, string Output, string Error)> RunAsync(string arguments, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
