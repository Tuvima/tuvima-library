using MediaEngine.Ingestion.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>What the folder scans and the watcher leave alone: deleted-and-excluded files, files held for a source, and ignored kinds of file.</summary>
public sealed class IngestionScanFilter
{
    /// <summary>Apply the same filename rules during non-mutating move discovery.</summary>
    public static bool IgnoresPath(string path) => ScanFileRules.IsIgnoredScanFile(path);

    private readonly IExcludedSourceFileFilter _excludedFileFilter;
    private readonly IIdentificationSourceGate _identificationGate;
    private readonly IImportFolderService _importFolders;
    private readonly ILogger<IngestionEngine> _logger;
    private readonly IVideoVersionFileObserver _versionObserver;

    public IngestionScanFilter(
        IExcludedSourceFileFilter excludedFileFilter,
        IIdentificationSourceGate identificationGate,
        IImportFolderService importFolders,
        ILogger<IngestionEngine> logger,
        IVideoVersionFileObserver versionObserver)
    {
        _excludedFileFilter = excludedFileFilter;
        _identificationGate = identificationGate;
        _importFolders = importFolders;
        _logger = logger;
        _versionObserver = versionObserver;
    }

    /// <summary>
    /// <see cref="ScanFileRules.IsIgnoredScanFile(string)"/>, and also anything in the import folder's Photos or Personal videos section: those belong to the
    /// personal photo and video filer and never enter the catalogue pipeline. A version copy of a film (<c>Dune (2021) - Mobile.mp4</c>
    /// beside the film) is left out of identification here, at the one place every scan, sweep and watcher event passes, and is
    /// handed to the <see cref="IVideoVersionFileObserver"/>.
    /// </summary>
    internal bool ShouldIgnoreScanFile(string filePath)
    {
        if (ScanFileRules.IgnoresScanFile(filePath, out var version))
        {
            if (version is not null)
            {
                _versionObserver.VideoVersionFileSeen(version);
            }

            return true;
        }

        return _importFolders.IsViewSectionPath(filePath);
    }

    /// <summary>True when the file stayed on disk when its title was deleted from the library, so it must not be ingested again.</summary>
    internal Task<bool> IsExcludedAsync(string filePath, CancellationToken ct) =>
        ScanFileRules.IsExcludedScanFileAsync(_excludedFileFilter, _logger, filePath, ct);

    /// <summary>True when a source that could identify the file is not working yet, so the file waits.</summary>
    internal bool UsesLocalFallback(string filePath) => _identificationGate.UsesLocalFallback(filePath);

    internal bool IsHeld(string filePath) => _identificationGate.IsHeld(filePath);
}
