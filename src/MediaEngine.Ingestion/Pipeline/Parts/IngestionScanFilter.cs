using MediaEngine.Ingestion.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>What the folder scans and the watcher leave alone: deleted-and-excluded files, files held for a source, and ignored kinds of file.</summary>
public sealed class IngestionScanFilter
{
    private readonly IExcludedSourceFileFilter _excludedFileFilter;
    private readonly IIdentificationSourceGate _identificationGate;
    private readonly IImportFolderService _importFolders;
    private readonly ILogger<IngestionEngine> _logger;

    public IngestionScanFilter(
        IExcludedSourceFileFilter excludedFileFilter,
        IIdentificationSourceGate identificationGate,
        IImportFolderService importFolders,
        ILogger<IngestionEngine> logger)
    {
        _excludedFileFilter = excludedFileFilter;
        _identificationGate = identificationGate;
        _importFolders = importFolders;
        _logger = logger;
    }

    /// <summary>
    /// <see cref="IsIgnoredScanFile"/>, and also anything in the import folder's Photos or Personal videos section: those belong to the
    /// personal photo and video filer and never enter the catalogue pipeline.
    /// </summary>
    internal bool ShouldIgnoreScanFile(string filePath) =>
        ScanFileRules.IsIgnoredScanFile(filePath) || _importFolders.IsViewSectionPath(filePath);

    /// <summary>True when the file stayed on disk when its title was deleted from the library, so it must not be ingested again.</summary>
    internal Task<bool> IsExcludedAsync(string filePath, CancellationToken ct) =>
        ScanFileRules.IsExcludedScanFileAsync(_excludedFileFilter, _logger, filePath, ct);

    /// <summary>True when a source that could identify the file is not working yet, so the file waits.</summary>
    internal bool IsHeld(string filePath) => _identificationGate.IsHeld(filePath);
}
