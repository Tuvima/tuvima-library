using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Ingestion;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors;
using MediaEngine.Processors.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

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
