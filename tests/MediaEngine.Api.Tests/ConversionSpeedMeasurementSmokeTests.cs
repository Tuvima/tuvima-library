using MediaEngine.Application.Playback.MobileVersions;
using MediaEngine.Domain.Configuration;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using MediaEngine.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>The speed measurement against a real FFmpeg (skipped where it is not installed): both test conversions finish and give a believable speed.</summary>
public sealed class ConversionSpeedMeasurementSmokeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima_speed_smoke_{Guid.NewGuid():N}");

    [RealFfmpegFact]
    public async Task WithARealVideoTool_BothQualitiesAreMeasuredOnTheProcessor()
    {
        Directory.CreateDirectory(Path.Combine(_root, "config"));
        DapperConfiguration.Configure();
        using var database = new DatabaseConnection(Path.Combine(_root, "library.db"));
        database.InitializeSchema();
        database.RunStartupChecks();
        using var configuration = new ConfigurationDirectoryLoader(Path.Combine(_root, "config"));
        configuration.SaveTranscoding(new TranscodingSettings { HardwareAcceleration = "none" });
        var repository = new ConversionSpeedMeasurementRepository(database);
        using var runner = new ConversionSpeedMeasurementRunner(
            RealFfmpeg.Find()!, configuration, repository, TimeProvider.System, NullLogger<ConversionSpeedMeasurementRunner>.Instance);

        var outcome = await runner.MeasureAsync(CancellationToken.None);

        Assert.True(outcome.Measured, outcome.Reason);
        var stored = await repository.ListAsync();
        Assert.Equal(2, stored.Count);
        Assert.All(stored, row =>
        {
            Assert.Equal("libx264", row.Encoder);
            Assert.True(row.TimesRealTime > 0);
        });
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
            // A temp folder that cannot be removed is cleaned up by the operating system later.
        }
    }
}
