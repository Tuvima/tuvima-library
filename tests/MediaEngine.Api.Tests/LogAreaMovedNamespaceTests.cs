using MediaEngine.Api.Services.EngineLogs;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Health pass WP28 part A: a logger that moved from <c>MediaEngine.Api.Services.*</c> into one of the Application module's new
/// areas must group on the Logs page exactly as before, so the new area folder name is not read as a word of the logger name.
/// Areas that already existed as shell folders (Playback and the rest) keep their segment, because it was part of the old name.
/// </summary>
public sealed class LogAreaMovedNamespaceTests
{
    [Theory]
    [InlineData("MediaEngine.Application.LibraryActivity.ActivityPruningService", "Other")]
    [InlineData("MediaEngine.Application.LibraryActivity.ActivityRunSweeper", "Ingestion")]
    [InlineData("MediaEngine.Application.Pipeline.WorkReadinessService", "Other")]
    [InlineData("MediaEngine.Application.Pipeline.RejectedFileCleanupService", "Other")]
    [InlineData("MediaEngine.Application.Enrichment.CollectionBackfillService", "Other")]
    [InlineData("MediaEngine.Application.Enrichment.TextTrackExportService", "Other")]
    [InlineData("MediaEngine.Application.Enrichment.MissingUniverseSweepService", "Ingestion")]
    [InlineData("MediaEngine.Application.Enrichment.MusicBrainzEnrichmentHostedService", "Providers")]
    [InlineData("MediaEngine.Application.ProviderStatus.IntegrationHealthService", "Other")]
    [InlineData("MediaEngine.Application.Upkeep.StorageMaintenanceService", "Other")]
    [InlineData("MediaEngine.Application.Setup.StartupReadinessService", "Other")]
    [InlineData("MediaEngine.Application.Diagnostics.InteractiveRequestTracker", "Other")]
    public void ANewAreaFolderName_IsNotReadAsAWordOfTheLoggerName(string loggerName, string expectedArea)
    {
        Assert.Equal(expectedArea, LogAreas.Classify(loggerName));
    }

    [Theory]
    [InlineData("MediaEngine.Application.Playback.BookmarkFrameService", "Playback")]
    [InlineData("MediaEngine.Application.Playback.MobileVersions.MobileVersionQueueingService", "Playback")]
    public void AnAreaThatWasAShellFolder_KeepsItsSegment(string loggerName, string expectedArea)
    {
        Assert.Equal(expectedArea, LogAreas.Classify(loggerName));
    }

    [Fact]
    public void ASegmentOfTheSameNameLowerDown_IsStillRead()
    {
        Assert.Equal("Ingestion", LogAreas.Classify("MediaEngine.Application.Libraries.Pipeline.Something"));
    }
}
